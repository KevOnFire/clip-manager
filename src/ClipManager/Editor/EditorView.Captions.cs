using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ClipManager.Core;
using ClipManager.Core.Editing;
using ClipManager.Core.Media.Speech;

namespace ClipManager.Editor;

/// <summary>
/// Untertitel per Spracherkennung (Kev, 15.12.2026): Objekt in der Objekt-Spur, so lang wie der Teil, der erkannt
/// wird. Linksklick auf den lila Balken öffnet die Karte oben rechts (Erkennen / Text / Sprecher / Aussehen),
/// Rechtsklick = Bearbeiten / Löschen. Erkannt wird lokal mit Whisper, Stimmen trennt ein kleines Modell.
/// Vorschau: https://claude.ai/artifact/EvPoSpXUEWPvcX5MjebA35
/// </summary>
public partial class EditorView
{
    private static readonly (string Code, string Name)[] CaptionLanguages =
    {
        ("auto", "Automatisch"), ("de", "Deutsch"), ("en", "Englisch"), ("fr", "Französisch"), ("es", "Spanisch"),
        ("it", "Italienisch"), ("nl", "Niederländisch"), ("pl", "Polnisch"), ("tr", "Türkisch"), ("ru", "Russisch"),
        ("pt", "Portugiesisch"), ("uk", "Ukrainisch"),
    };

    private static readonly string[] CaptionTextColors = { "#FFFFFF", "#FFD54A", "#4FC3F7", "#A5E36B", "#FF8A65", "#F48FB1", "#C3A6FF", "#111111" };

    private static readonly Brush CardMuted = Freeze(new SolidColorBrush(Color.FromRgb(0xA5, 0xA5, 0xAD)));
    private static readonly Brush CardLine = Freeze(new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x42)));
    private static readonly Brush CardChip = Freeze(new SolidColorBrush(Color.FromRgb(0x2F, 0x2F, 0x35)));
    private static readonly Brush Lilac = Freeze(new SolidColorBrush(TimelineControl.SubtitleColor));

    private string? _subtitleCardFor;
    private string _subtitleTab = "erkennen";
    private string _fontCategory = "Alle";
    private bool _subtitleCardQueued;

    // Laufende Erkennung (eine auf einmal)
    private CancellationTokenSource? _captionRun;
    private string? _captionRunFor;
    private CaptionProgress _captionProgress;
    private ProgressBar? _captionBar;
    private TextBlock? _captionBarText;

    private static Brush Freeze(SolidColorBrush b)
    {
        b.Freeze();
        return b;
    }

    private void InitCaptions()
    {
        ZoomCardLayer.SizeChanged += (_, _) => QueuePositionSubtitleCard();
        SubtitleCard.SizeChanged += (_, _) => QueuePositionSubtitleCard();
        VideoBorder.SizeChanged += (_, _) => QueuePositionSubtitleCard();
        CaptionLayer.SizeChanged += (_, _) => UpdateCaptionLayer(Position, force: true);

        // Klick woanders (nicht in die Karte, nicht in die Zeitleiste, nicht auf den Untertitel) = Karte zu
        PreviewMouseDown += (_, _) =>
        {
            if (SubtitleCard.Visibility == Visibility.Visible && !SubtitleCard.IsMouseOver && !TimelineView.IsMouseOver && !CaptionLayer.IsMouseOver)
            {
                CloseSubtitleCard();
            }
        };

        CaptionLayer.Pressed += (_, id) =>
        {
            SetPlaying(false);
            SelectOverlay(id);
            OpenSubtitleCard(id);
        };
        CaptionLayer.DragStarted += (_, _) => _timeline?.BeginChange();
        CaptionLayer.Dragged += (_, e) => _timeline?.UpdateOverlay(e.Id, o =>
        {
            if (o.Caption != null)
            {
                o.Caption.PosY = e.PosY;
            }
        }, recordUndo: false);
    }

    private void AddSubtitle_Click(object sender, RoutedEventArgs e) => AddSubtitle(null, null);

    /// <summary>Untertitel einfügen: ab dem Abspielkopf 10 s (oder der markierte Bereich), dann gleich die Karte.</summary>
    private void AddSubtitle(TimeSpan? from, TimeSpan? to)
    {
        CloseTools();
        if (_timeline == null)
        {
            return;
        }

        EndPenMode();
        SetPlaying(false);
        var duration = _timeline.Duration.TotalSeconds;
        var start = (from ?? Position).TotalSeconds;
        var end = to?.TotalSeconds ?? Math.Min(duration, start + 10);
        if (end - start < 1)
        {
            start = Math.Max(0, end - 10);
        }

        var item = new OverlayItem
        {
            Kind = OverlayKind.Subtitle,
            Start = start,
            End = end,
            W = 0.8,
            H = 0.15,
            Color = "#8F7CFF",
            Caption = CaptionRecognition.NewData(CaptionTrackNames(), App.Settings.CaptionStyle),
        };
        var added = _timeline.AddOverlay(item);
        SetShowObjects(true, persist: true);
        SelectOverlay(added.Id);
        _subtitleTab = "erkennen";
        OpenSubtitleCard(added.Id);
    }

    private List<string> CaptionTrackNames() =>
        _trackRows?.Select(r => r.Name).ToList() ?? new List<string>();

    // ---------- Vorschau im Video ----------

    /// <summary>Untertitel zur Zeit pos zeigen. Gewählt = Rahmen zum Anfassen, auch wenn gerade niemand redet.</summary>
    private void UpdateCaptionLayer(TimeSpan pos, bool force = false)
    {
        if (!Features.Overlays || _timeline == null)
        {
            CaptionLayer.Show(null, 0);
            return;
        }

        var t = pos.TotalSeconds;
        var subtitles = _timeline.Overlays.Where(o => o.IsSubtitle && o.Caption != null).ToList();
        var selected = subtitles.FirstOrDefault(o => o.Id == _selectedOverlay);
        var item = (selected != null && t >= selected.Start && t < selected.End ? selected : null)
            ?? subtitles.LastOrDefault(o => t >= o.Start && t < o.End && CaptionTiming.At(o, t).Count > 0)
            ?? selected;
        CaptionLayer.Selected = item != null && item.Id == _selectedOverlay;
        CaptionLayer.Show(item, t, force);
    }

    // ---------- Karte ----------

    private void OpenSubtitleCard(string id)
    {
        if (_timeline?.FindOverlay(id) is not { IsSubtitle: true })
        {
            return;
        }

        if (_subtitleCardFor != id)
        {
            _subtitleTab = _timeline.FindOverlay(id)?.Caption is { IsRecognized: true } ? "text" : "erkennen";
        }

        _subtitleCardFor = id;
        BuildSubtitleCard();
        SubtitleCard.Visibility = Visibility.Visible;
        PositionSubtitleCard();
        UpdateCaptionLayer(Position, force: true);
    }

    private void CloseSubtitleCard()
    {
        if (_subtitleCardFor == null && SubtitleCard.Visibility != Visibility.Visible)
        {
            return;
        }

        // Offenes Textfeld übernehmen, bevor die Karte verschwindet
        if (Keyboard.FocusedElement is TextBox box && SubtitleCard.IsAncestorOf(box))
        {
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            Keyboard.ClearFocus();
        }

        _subtitleCardFor = null;
        _captionBar = null;
        _captionBarText = null;
        SubtitleCard.Visibility = Visibility.Collapsed;
    }

    /// <summary>Nach jeder Änderung: Karte zu, wenn ein anderes Objekt gewählt ist, sonst nur die Infozeile neu.</summary>
    private void SyncSubtitleCard()
    {
        if (_subtitleCardFor != null && (_selectedOverlay != _subtitleCardFor || _timeline?.FindOverlay(_subtitleCardFor) == null))
        {
            CloseSubtitleCard();
        }
        else if (_subtitleCardFor != null && _timeline?.FindOverlay(_subtitleCardFor) is { } item)
        {
            SubtitleCardInfo.Text = SubtitleInfo(item);
        }
    }

    private void SubtitleClose_Click(object sender, RoutedEventArgs e)
    {
        SelectOverlay(null);
        CloseSubtitleCard();
    }

    private void SubtitleDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_subtitleCardFor is { } id)
        {
            DeleteSubtitle(id);
        }
    }

    private void DeleteSubtitle(string id)
    {
        if (_captionRunFor == id)
        {
            _captionRun?.Cancel();
        }

        _timeline?.RemoveOverlay(id);
        SelectOverlay(null);
        CloseSubtitleCard();
    }

    private static string SubtitleInfo(OverlayItem item)
    {
        var range = $"{TimeText.Format(TimeSpan.FromSeconds(item.Start))} – {TimeText.Format(TimeSpan.FromSeconds(item.End))}";
        if (item.Caption is not { IsRecognized: true } data)
        {
            return range + " · noch nicht erkannt";
        }

        var lines = data.LinesIn(item.Start, item.End).Count();
        var people = data.LinesIn(item.Start, item.End).Select(l => l.Speaker).Distinct().Count();
        return $"{range} · {lines} Zeile{(lines == 1 ? "" : "n")} · {people} Person{(people == 1 ? "" : "en")}";
    }

    private OverlayItem? SubtitleItem => _subtitleCardFor is { } id ? _timeline?.FindOverlay(id) : null;

    /// <summary>Einstellungen des Untertitels ändern (mit Rückgängig, außer beim Ziehen von Reglern).</summary>
    private void ChangeCaption(Action<CaptionData> change, bool recordUndo = true, bool rememberStyle = true)
    {
        if (_subtitleCardFor is not { } id)
        {
            return;
        }

        _timeline?.UpdateOverlay(id, o =>
        {
            if (o.Caption != null)
            {
                change(o.Caption);
            }
        }, recordUndo);
        if (rememberStyle && SubtitleItem?.Caption is { } data)
        {
            RememberCaptionStyle(data);
        }

        UpdateCaptionLayer(Position, force: true);
    }

    /// <summary>Aussehen/Einstellungen als Vorlage für den nächsten Untertitel merken (ohne Text).</summary>
    private static void RememberCaptionStyle(CaptionData data)
    {
        var style = data.Clone();
        style.Lines.Clear();
        style.Speakers.Clear();
        style.RecognizedStart = null;
        style.RecognizedEnd = null;
        App.Settings.CaptionStyle = style;
        App.SaveSettings();
    }

    private void BuildSubtitleCard()
    {
        SubtitleCardPanel.Children.Clear();
        SubtitleTabs.Children.Clear();
        _captionBar = null;
        _captionBarText = null;
        if (SubtitleItem is not { Caption: { } data } item)
        {
            return;
        }

        SubtitleCardInfo.Text = SubtitleInfo(item);
        foreach (var (key, label) in new[] { ("erkennen", "Erkennen"), ("text", "Text"), ("sprecher", "Sprecher"), ("aussehen", "Aussehen") })
        {
            var tab = new ToggleButton
            {
                Content = label,
                IsChecked = _subtitleTab == key,
                Margin = new Thickness(2, 0, 2, 0),
                Padding = new Thickness(4, 5, 4, 5),
                Focusable = false,
            };
            tab.Click += (_, _) =>
            {
                _subtitleTab = key;
                BuildSubtitleCard();
            };
            SubtitleTabs.Children.Add(tab);
        }

        switch (_subtitleTab)
        {
            case "text":
                BuildCaptionTextTab(item, data);
                break;
            case "sprecher":
                BuildCaptionSpeakerTab(item, data);
                break;
            case "aussehen":
                BuildCaptionStyleTab(data);
                break;
            default:
                BuildCaptionRecognizeTab(item, data);
                break;
        }

        QueuePositionSubtitleCard();
    }

    // ----- Reiter „Erkennen“ -----

    private void BuildCaptionRecognizeTab(OverlayItem item, CaptionData data)
    {
        var panel = SubtitleCardPanel;
        var names = CaptionTrackNames();
        panel.Children.Add(Heading("Welche Tonspuren abhören?"));
        if (names.Count == 0)
        {
            panel.Children.Add(Hint("Dieser Clip hat keinen Ton."));
            return;
        }

        var chips = new WrapPanel();
        for (var i = 0; i < names.Count; i++)
        {
            var track = i;
            var chip = Chip(names[i], data.Tracks.Contains(i));
            chip.Click += (_, _) =>
            {
                ChangeCaption(d =>
                {
                    if (chip.IsChecked == true)
                    {
                        d.Tracks.Add(track);
                    }
                    else
                    {
                        d.Tracks.Remove(track);
                    }
                });
                BuildSubtitleCard();
            };
            chips.Children.Add(chip);
        }

        panel.Children.Add(chips);
        if (data.Tracks.Contains(0) && data.Tracks.Count > 1 && names.Count > 2)
        {
            panel.Children.Add(Hint("Spur 1 ist meist alles gemischt. Zusammen mit den Einzelspuren steht dann alles doppelt da."));
        }

        // Spuren mit nur einer Person (Mikro) brauchen keine Stimmen-Trennung
        if (data.Diarize && data.Tracks.Count > 0)
        {
            var singles = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            singles.Children.Add(new TextBlock { Text = "Nur eine Person auf:", Foreground = CardMuted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            foreach (var track in data.Tracks.Where(t => t < names.Count))
            {
                var t = track;
                var box = new CheckBox { Content = names[t], IsChecked = data.SingleSpeakerTracks.Contains(t), Focusable = false, Margin = new Thickness(0, 0, 10, 0), MinWidth = 0 };
                box.Click += (_, _) => ChangeCaption(d =>
                {
                    d.SingleSpeakerTracks.Remove(t);
                    if (box.IsChecked == true)
                    {
                        d.SingleSpeakerTracks.Add(t);
                    }
                });
                singles.Children.Add(box);
            }

            panel.Children.Add(singles);
        }

        // Sprache
        var language = new ComboBox { Focusable = false, MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var (code, name) in CaptionLanguages)
        {
            language.Items.Add(new ComboBoxItem { Content = name, Tag = code, IsSelected = code == data.Language });
        }

        language.SelectionChanged += (_, _) =>
        {
            if (language.SelectedItem is ComboBoxItem { Tag: string code })
            {
                ChangeCaption(d => d.Language = code);
            }
        };
        panel.Children.Add(Row("Sprache", language));

        var diarize = new CheckBox
        {
            Content = "Stimmen unterscheiden (wer redet gerade?)",
            IsChecked = data.Diarize,
            Focusable = false,
            Margin = new Thickness(0, 6, 0, 0),
            ToolTip = "Erkennt auf Spuren mit mehreren Leuten (z. B. Discord), wer was sagt. Lädt einmalig ~27 MB",
        };
        diarize.Click += (_, _) =>
        {
            ChangeCaption(d => d.Diarize = diarize.IsChecked == true);
            BuildSubtitleCard();
        };
        panel.Children.Add(diarize);

        // Qualität
        panel.Children.Add(Heading("Erkennung"));
        var quality = new UniformGrid { Columns = 2 };
        foreach (var (key, title, file) in new[] { ("fast", "Schnell", SpeechModels.Fast), ("accurate", "Genau", SpeechModels.Accurate) })
        {
            var installed = SpeechModels.IsInstalled(App.SpeechFolder, file);
            var tile = new ToggleButton
            {
                IsChecked = data.Quality == key,
                Margin = new Thickness(0, 0, key == "fast" ? 6 : 0, 0),
                Padding = new Thickness(8, 6, 8, 6),
                Focusable = false,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = title, FontWeight = FontWeights.SemiBold },
                        new TextBlock
                        {
                            Text = (key == "fast" ? "Gut genug, flott" : "Versteht am meisten") + " · " + (installed ? "geladen" : SpeechModels.SizeText(file.Size)),
                            FontSize = 11.5,
                            Foreground = CardMuted,
                        },
                    },
                },
            };
            tile.Click += (_, _) =>
            {
                ChangeCaption(d => d.Quality = key);
                BuildSubtitleCard();
            };
            quality.Children.Add(tile);
        }

        panel.Children.Add(quality);

        var missing = SpeechModels.Missing(App.SpeechFolder, data.Quality, NeedsDiarizer(data, names.Count));
        var running = _captionRun != null;
        if (running && _captionRunFor == item.Id)
        {
            var box = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            _captionBarText = new TextBlock { Text = _captionProgress.Text, Margin = new Thickness(0, 0, 0, 4) };
            _captionBar = new ProgressBar { Height = 6, Maximum = 1, Value = _captionProgress.Fraction };
            var cancel = new Wpf.Ui.Controls.Button { Content = "Abbrechen", Margin = new Thickness(0, 8, 0, 0), Focusable = false };
            cancel.Click += (_, _) => _captionRun?.Cancel();
            box.Children.Add(_captionBarText);
            box.Children.Add(_captionBar);
            box.Children.Add(cancel);
            panel.Children.Add(box);
            return;
        }

        if (missing.Count > 0)
        {
            panel.Children.Add(Hint($"Einmalig herunterladen: {SpeechModels.SizeText(missing.Sum(m => m.Size))}. Danach läuft alles offline auf deinem PC."));
        }

        var start = new Wpf.Ui.Controls.Button
        {
            Content = missing.Count > 0 ? "Herunterladen und Text erkennen" : data.IsRecognized ? "Neu erkennen" : "Text erkennen",
            Appearance = Wpf.Ui.Controls.ControlAppearance.Primary,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 12, 0, 0),
            Padding = new Thickness(11, 7, 11, 7),
            Focusable = false,
            IsEnabled = !running && data.Tracks.Count > 0,
            ToolTip = running ? "Es läuft schon eine Erkennung" : data.Tracks.Count == 0 ? "Erst eine Tonspur wählen" : null,
        };
        start.Click += (_, _) => _ = RecognizeCaptionAsync(item.Id);
        panel.Children.Add(start);

        if (data.IsRecognized)
        {
            var outside = item.Start < data.RecognizedStart!.Value - 0.3 || item.End > data.RecognizedEnd!.Value + 0.3;
            panel.Children.Add(Hint(outside
                ? "Der Balken ist länger als der erkannte Teil. „Neu erkennen“ holt den Rest (deine Änderungen am Text gehen dabei verloren)."
                : $"Erkannt mit {SpeechRecognizer.LastDevice}. Neu erkennen ersetzt den Text (Aussehen und Namen bleiben)."));
        }
    }

    private static bool NeedsDiarizer(CaptionData data, int trackCount) =>
        data.Diarize && data.Tracks.Any(t => t < trackCount && !data.SingleSpeakerTracks.Contains(t));

    private void ShowCaptionProgress(CaptionProgress p)
    {
        _captionProgress = p;
        if (_captionBar != null)
        {
            _captionBar.Value = Math.Clamp(p.Fraction, 0, 1);
        }

        if (_captionBarText != null)
        {
            _captionBarText.Text = p.Text;
        }
    }

    /// <summary>Modelle laden (falls nötig), Tonspuren holen, erkennen, Ergebnis ins Objekt (Aussehen bleibt).</summary>
    private async Task RecognizeCaptionAsync(string id)
    {
        if (_captionRun != null || _timeline?.FindOverlay(id) is not { Caption: { } data } item || App.LocateFfmpeg() is not { } ffmpeg)
        {
            return;
        }

        if (data.IsRecognized && data.Lines.Count > 0
            && !await Dialogs.ConfirmAsync("Neu erkennen?", "Der Text wird neu erkannt. Was du am Text geändert hast, geht dabei verloren. Aussehen und Namen bleiben.", "Neu erkennen"))
        {
            return;
        }

        var timeline = _timeline;
        var names = CaptionTrackNames();
        var cts = new CancellationTokenSource();
        _captionRun = cts;
        _captionRunFor = id;
        _captionProgress = new CaptionProgress(0, "Tonspuren werden vorbereitet …");
        SetPlaying(false);
        BuildSubtitleCard();
        var progress = new Progress<CaptionProgress>(ShowCaptionProgress);
        try
        {
            // 1. Modelle
            var diarize = NeedsDiarizer(data, names.Count);
            var missing = SpeechModels.Missing(App.SpeechFolder, data.Quality, diarize);
            if (missing.Count > 0)
            {
                var total = missing.Sum(m => m.Size) / 1048576.0;
                var download = new Progress<double>(p => ShowCaptionProgress(new CaptionProgress(p * 0.3, $"Sprachmodell wird geladen … {p * total:0} von {total:0} MB")));
                await Task.Run(() => SpeechModels.DownloadAsync(App.SpeechFolder, missing, AppUpdater.Http, download, cts.Token));
                Log.Info("Sprachmodelle geladen nach " + App.SpeechFolder);
            }

            // 2. Tonspuren als WAV (sind meist schon da)
            var wavs = await App.AudioTracks.GetOrCreateAsync(ffmpeg.Ffmpeg, _clip, timeline.Tracks.Count, cts.Token);
            if (wavs == null)
            {
                throw new InvalidOperationException("Die Tonspuren konnten nicht gelesen werden.");
            }

            var tracks = Enumerable.Range(0, Math.Min(wavs.Count, names.Count)).Select(i => new CaptionTrackAudio(i, wavs[i], names[i])).ToList();

            // 3. Erkennen (+ Stimmen)
            var whisper = SpeechModels.PathOf(App.SpeechFolder, SpeechModels.Whisper(data.Quality));
            var offset = missing.Count > 0 ? 0.3 : 0;
            var inner = new Progress<CaptionProgress>(p => ShowCaptionProgress(new CaptionProgress(offset + p.Fraction * (1 - offset), p.Text)));
            var myName = App.Settings.CaptionMyName;
            var settings = data.Clone();
            var (from, to) = (item.Start, item.End);
            var result = await Task.Run(async () =>
            {
                SpeakerDiarizer? diarizer = null;
                try
                {
                    CaptionRecognition.Diarizer? diarize2 = null;
                    if (diarize)
                    {
                        diarize2 = (samples, pieces, ct) =>
                        {
                            diarizer ??= new SpeakerDiarizer(SpeechModels.PathOf(App.SpeechFolder, SpeechModels.Speakers));
                            return diarizer.Assign(samples, pieces, ct);
                        };
                    }

                    return await CaptionRecognition.RunAsync(
                        settings,
                        from,
                        to,
                        tracks,
                        (samples, language, p, ct) => SpeechRecognizer.RecognizeAsync(whisper, samples, language, p, ct),
                        diarize2,
                        myName,
                        inner,
                        cts.Token);
                }
                finally
                {
                    diarizer?.Dispose();
                }
            });

            if (!ReferenceEquals(timeline, _timeline))
            {
                return; // Inzwischen anderer Clip
            }

            // Ergebnis übernehmen: Text, Personen und erkannter Bereich neu, Aussehen so wie es jetzt ist
            timeline.UpdateOverlay(id, o =>
            {
                if (o.Caption == null)
                {
                    return;
                }

                o.Caption.Lines = result.Lines;
                o.Caption.Speakers = result.Speakers;
                o.Caption.RecognizedStart = result.RecognizedStart;
                o.Caption.RecognizedEnd = result.RecognizedEnd;
            });
            Log.Info($"Untertitel erkannt: {result.Lines.Count} Zeilen, {result.Speakers.Count} Personen, {SpeechRecognizer.LastDevice}");
            if (_subtitleCardFor == id)
            {
                _subtitleTab = "text";
            }
        }
        catch (OperationCanceledException)
        {
            // abgebrochen
        }
        catch (Exception ex)
        {
            Log.Error("Untertitel erkennen fehlgeschlagen", ex);
            await Dialogs.ErrorAsync("Die Untertitel konnten nicht erkannt werden: " + ex.Message);
        }
        finally
        {
            cts.Dispose();
            _captionRun = null;
            _captionRunFor = null;
            if (_subtitleCardFor != null)
            {
                BuildSubtitleCard();
            }

            UpdateCaptionLayer(Position, force: true);
        }
    }

    // ----- Reiter „Text“ -----

    private void BuildCaptionTextTab(OverlayItem item, CaptionData data)
    {
        var panel = SubtitleCardPanel;
        var lines = data.Lines.Select((l, i) => (Line: l, Index: i)).Where(x => x.Line.Start < item.End - 0.01 && x.Line.End > item.Start + 0.01).ToList();
        if (lines.Count == 0)
        {
            panel.Children.Add(Hint(data.IsRecognized ? "In diesem Bereich wurde nichts gesagt." : "Noch kein Text. Erst unter „Erkennen“ starten."));
            return;
        }

        panel.Children.Add(Hint("Klick auf die Zeit = hinspringen. Klick auf den Namen = andere Person. Text einfach ändern."));
        foreach (var (line, index) in lines)
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var time = new Button
            {
                Content = TimeText.Format(TimeSpan.FromSeconds(line.Start)),
                Width = 52,
                Padding = new Thickness(0, 3, 0, 3),
                Margin = new Thickness(0, 0, 6, 0),
                Focusable = false,
                Foreground = CardMuted,
                ToolTip = "Hierhin springen",
            };
            var start = line.Start;
            time.Click += (_, _) => Seek(TimeSpan.FromSeconds(start));
            DockPanel.SetDock(time, Dock.Left);

            var speaker = data.FindSpeaker(line.Speaker);
            var who = new Button
            {
                Content = speaker?.Name ?? "?",
                MinWidth = 64,
                MaxWidth = 96,
                Padding = new Thickness(6, 3, 6, 3),
                Margin = new Thickness(0, 0, 6, 0),
                Focusable = false,
                Foreground = new SolidColorBrush(CaptionVisuals.ColorOf(speaker?.Color)),
                ToolTip = "Klick = andere Person",
            };
            var lineIndex = index;
            who.Click += (_, _) =>
            {
                ChangeCaption(d => d.Lines[lineIndex].Speaker = CaptionRecognition.NextSpeaker(d, d.Lines[lineIndex].Speaker), rememberStyle: false);
                BuildSubtitleCard();
            };
            DockPanel.SetDock(who, Dock.Left);

            var remove = new Button { Content = "✕", Width = 26, Padding = new Thickness(0, 3, 0, 3), Margin = new Thickness(6, 0, 0, 0), Focusable = false, Foreground = CardMuted, ToolTip = "Zeile löschen" };
            remove.Click += (_, _) =>
            {
                ChangeCaption(d => d.Lines.RemoveAt(lineIndex), rememberStyle: false);
                BuildSubtitleCard();
            };
            DockPanel.SetDock(remove, Dock.Right);

            var text = new TextBox { Text = line.Text, TextWrapping = TextWrapping.Wrap, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 3, 6, 3) };
            var original = line.Text;
            void Commit()
            {
                var value = text.Text.Trim();
                if (value == original)
                {
                    return;
                }

                original = value;
                if (value.Length == 0)
                {
                    ChangeCaption(d => d.Lines.RemoveAt(lineIndex), rememberStyle: false);
                    BuildSubtitleCard();
                }
                else
                {
                    ChangeCaption(d => d.Lines[lineIndex].SetText(value), rememberStyle: false);
                }
            }

            text.LostKeyboardFocus += (_, _) => Commit();
            text.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    Commit();
                    Keyboard.ClearFocus();
                    e.Handled = true;
                }
                else if (e.Key == Key.Escape)
                {
                    text.Text = original;
                    Keyboard.ClearFocus();
                    e.Handled = true;
                }
            };
            text.GotKeyboardFocus += (_, _) => Seek(TimeSpan.FromSeconds(start));

            row.Children.Add(time);
            row.Children.Add(who);
            row.Children.Add(remove);
            row.Children.Add(text);
            panel.Children.Add(row);
        }
    }

    // ----- Reiter „Sprecher“ -----

    private void BuildCaptionSpeakerTab(OverlayItem item, CaptionData data)
    {
        var panel = SubtitleCardPanel;
        if (data.Speakers.Count == 0)
        {
            panel.Children.Add(Hint("Noch niemand erkannt. Erst unter „Erkennen“ starten."));
            return;
        }

        var names = CaptionTrackNames();
        panel.Children.Add(Hint("Name und Farbe für jede Person. Die Farbe leuchtet beim gerade gesprochenen Wort."));
        foreach (var speaker in data.Speakers)
        {
            var id = speaker.Id;
            var count = data.LinesIn(item.Start, item.End).Count(l => l.Speaker == id);
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };

            var swatch = new Button
            {
                Width = 28,
                Height = 28,
                Margin = new Thickness(0, 0, 8, 0),
                Focusable = false,
                Background = new SolidColorBrush(CaptionVisuals.ColorOf(speaker.Color)),
                BorderBrush = CardLine,
                ToolTip = "Farbe wechseln",
            };
            swatch.Click += (_, _) =>
            {
                var palette = CaptionRecognition.Palette;
                ChangeCaption(d =>
                {
                    if (d.FindSpeaker(id) is { } s)
                    {
                        var at = palette.ToList().FindIndex(c => string.Equals(c, s.Color, StringComparison.OrdinalIgnoreCase));
                        s.Color = palette[(at + 1) % palette.Count];
                    }
                }, rememberStyle: false);
                BuildSubtitleCard();
            };
            DockPanel.SetDock(swatch, Dock.Left);

            var info = new TextBlock
            {
                Text = $"{(speaker.Track < names.Count ? names[speaker.Track] : $"Spur {speaker.Track + 1}")} · {count} Zeile{(count == 1 ? "" : "n")}",
                Foreground = CardMuted,
                FontSize = 12,
                Width = 130,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            DockPanel.SetDock(info, Dock.Right);

            var name = new TextBox { Text = speaker.Name, Padding = new Thickness(6, 3, 6, 3), VerticalContentAlignment = VerticalAlignment.Center };
            var original = speaker.Name;
            var track = speaker.Track;
            void Commit()
            {
                var value = name.Text.Trim();
                if (value.Length == 0 || value == original)
                {
                    name.Text = original;
                    return;
                }

                original = value;
                ChangeCaption(d =>
                {
                    if (d.FindSpeaker(id) is { } s)
                    {
                        s.Name = value;
                    }
                }, rememberStyle: false);

                // Eigener Name fürs Mikro: gemerkt für die nächsten Clips
                if (track < names.Count && CaptionRecognition.IsMicName(names[track]) && !id.Contains('s'))
                {
                    App.Settings.CaptionMyName = value;
                    App.SaveSettings();
                }
            }

            name.LostKeyboardFocus += (_, _) => Commit();
            name.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    Commit();
                    Keyboard.ClearFocus();
                    e.Handled = true;
                }
            };

            row.Children.Add(swatch);
            row.Children.Add(info);
            row.Children.Add(name);
            panel.Children.Add(row);
        }
    }

    // ----- Reiter „Aussehen“ -----

    private void BuildCaptionStyleTab(CaptionData data)
    {
        var panel = SubtitleCardPanel;

        // Anzeige
        panel.Children.Add(Heading("Anzeige"));
        var modes = new UniformGrid { Columns = 3 };
        foreach (var (mode, label, tip) in new[]
        {
            (CaptionMode.Word, "Wort für Wort", "Wörter kommen nacheinander, das aktuelle leuchtet"),
            (CaptionMode.Line, "Ganze Zeile", "Ganze Zeile auf einmal, ohne Leuchten"),
            (CaptionMode.Color, "Nur Farbe", "Ganze Zeile, das aktuelle Wort leuchtet"),
        })
        {
            var m = mode;
            var button = new ToggleButton { Content = label, IsChecked = data.Mode == m, Margin = new Thickness(0, 0, 4, 0), Padding = new Thickness(4, 5, 4, 5), Focusable = false, ToolTip = tip };
            button.Click += (_, _) =>
            {
                ChangeCaption(d => d.Mode = m);
                BuildSubtitleCard();
            };
            modes.Children.Add(button);
        }

        panel.Children.Add(modes);

        // Schrift
        panel.Children.Add(Heading("Schrift"));
        var categories = new WrapPanel();
        var customIds = App.Settings.CaptionCustomFonts.Where(f => CaptionFonts.IsCustom(f)).ToList();
        foreach (var category in CaptionFonts.Categories.Concat(customIds.Count > 0 ? new[] { "Eigene" } : Array.Empty<string>()))
        {
            var c = category;
            var chip = Chip(category, _fontCategory == category);
            chip.Click += (_, _) =>
            {
                _fontCategory = c;
                BuildSubtitleCard();
            };
            categories.Children.Add(chip);
        }

        panel.Children.Add(categories);

        var fonts = new UniformGrid { Columns = 3, Margin = new Thickness(0, 6, 0, 0) };
        IEnumerable<(string Id, string Name)> list = _fontCategory == "Eigene"
            ? customIds.Select(id => (id, CaptionVisuals.NameOf(id)))
            : CaptionFonts.InCategory(_fontCategory).Select(f => (f.Id, f.Name)).Concat(_fontCategory == "Alle" ? customIds.Select(id => (id, CaptionVisuals.NameOf(id))) : Enumerable.Empty<(string, string)>());
        foreach (var (fontId, fontName) in list)
        {
            var f = fontId;
            var tile = new ToggleButton
            {
                IsChecked = data.Font == fontId,
                Margin = new Thickness(0, 0, 4, 4),
                Padding = new Thickness(4, 4, 4, 3),
                Height = 52,
                Focusable = false,
                ToolTip = fontName,
                Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock
                        {
                            Text = "Clutch!",
                            FontFamily = CaptionVisuals.FamilyOf(fontId),
                            FontSize = Math.Clamp(20 * CaptionVisuals.ScaleOf(fontId), 11, 26),
                            HorizontalAlignment = HorizontalAlignment.Center,
                        },
                        new TextBlock { Text = fontName, FontSize = 10.5, Foreground = CardMuted, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                    },
                },
            };
            tile.Click += (_, _) =>
            {
                ChangeCaption(d => d.Font = f);
                BuildSubtitleCard();
            };
            fonts.Children.Add(tile);
        }

        panel.Children.Add(fonts);
        var addFont = new Wpf.Ui.Controls.Button
        {
            Content = "+ Eigene Schrift-Datei (.ttf/.otf)",
            Margin = new Thickness(0, 2, 0, 0),
            Padding = new Thickness(10, 4, 10, 4),
            Focusable = false,
        };
        addFont.Click += (_, _) => ImportCaptionFont();
        panel.Children.Add(addFont);

        // Größe, Umriss
        panel.Children.Add(Heading("Größe"));
        AddCaptionSlider("Schrift", CaptionData.MinSize, CaptionData.MaxSize, data.Size, v => $"{v:0}", (d, v) => d.Size = Math.Round(v));
        AddCaptionSlider("Umriss", 0, CaptionData.MaxOutline, data.Outline, v => $"{v:0.0}", (d, v) => d.Outline = Math.Round(v, 1));

        // Farbe
        panel.Children.Add(Heading("Textfarbe"));
        var colors = new WrapPanel();
        foreach (var hex in CaptionTextColors)
        {
            var h = hex;
            var swatch = new Button
            {
                Width = 26,
                Height = 26,
                Margin = new Thickness(0, 0, 6, 0),
                Focusable = false,
                Background = new SolidColorBrush(CaptionVisuals.ColorOf(hex)),
                BorderBrush = string.Equals(data.Color, hex, StringComparison.OrdinalIgnoreCase) ? Lilac : CardLine,
                BorderThickness = new Thickness(string.Equals(data.Color, hex, StringComparison.OrdinalIgnoreCase) ? 3 : 1),
            };
            swatch.Click += (_, _) =>
            {
                ChangeCaption(d => d.Color = h);
                BuildSubtitleCard();
            };
            colors.Children.Add(swatch);
        }

        panel.Children.Add(colors);
        panel.Children.Add(Hint("Das gerade gesprochene Wort hat die Farbe der Person (Reiter „Sprecher“)."));

        // Position
        panel.Children.Add(Heading("Position"));
        var positions = new UniformGrid { Columns = 3 };
        foreach (var (label, y) in new[] { ("Oben", 0.12), ("Mitte", 0.5), ("Unten", 0.84) })
        {
            var py = y;
            var button = new ToggleButton { Content = label, IsChecked = Math.Abs(data.PosY - y) < 0.02, Margin = new Thickness(0, 0, 4, 0), Padding = new Thickness(4, 5, 4, 5), Focusable = false };
            button.Click += (_, _) =>
            {
                ChangeCaption(d => d.PosY = py);
                BuildSubtitleCard();
            };
            positions.Children.Add(button);
        }

        panel.Children.Add(positions);
        panel.Children.Add(Hint("Oder die Untertitel im Video nach oben/unten ziehen."));

        foreach (var (label, value, apply, tip) in new (string, bool, Action<CaptionData, bool>, string)[]
        {
            ("Kasten dahinter", data.Box, (d, v) => d.Box = v, "Dunkler Kasten hinter dem Text, besser lesbar"),
            ("Namen davor", data.Names, (d, v) => d.Names = v, "„Kev: …“ vor jeder Zeile"),
            ("GROSSBUCHSTABEN", data.Caps, (d, v) => d.Caps = v, "Alles groß schreiben"),
        })
        {
            var box = new CheckBox { Content = label, IsChecked = value, Focusable = false, Margin = new Thickness(0, 4, 0, 0), ToolTip = tip };
            box.Click += (_, _) => ChangeCaption(d => apply(d, box.IsChecked == true));
            panel.Children.Add(box);
        }
    }

    private void ImportCaptionFont()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Schrift wählen", Filter = "Schriften (*.ttf;*.otf)|*.ttf;*.otf" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        string? id;
        try
        {
            id = CaptionVisuals.ImportFont(dialog.FileName);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            Log.Error($"Schrift \"{dialog.FileName}\" konnte nicht übernommen werden", ex);
            _ = Dialogs.ErrorAsync("Die Schrift konnte nicht übernommen werden: " + ex.Message);
            return;
        }

        if (id == null)
        {
            _ = Dialogs.ErrorAsync("Mit dieser Datei kann Windows nichts anfangen. Bitte eine .ttf- oder .otf-Schrift nehmen.");
            return;
        }

        if (!App.Settings.CaptionCustomFonts.Contains(id))
        {
            App.Settings.CaptionCustomFonts.Add(id);
            App.SaveSettings();
        }

        _fontCategory = "Eigene";
        ChangeCaption(d => d.Font = id);
        BuildSubtitleCard();
    }

    private void AddCaptionSlider(string label, double min, double max, double value, Func<double, string> format, Action<CaptionData, double> apply)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        var name = new TextBlock { Text = label, Width = 70, VerticalAlignment = VerticalAlignment.Center };
        var shown = new TextBlock { Text = format(value), Width = 40, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Foreground = CardMuted };
        DockPanel.SetDock(name, Dock.Left);
        DockPanel.SetDock(shown, Dock.Right);
        var slider = new Slider { Minimum = min, Maximum = max, Value = value, VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true, Focusable = false, Margin = new Thickness(0, 0, 8, 0) };
        slider.PreviewMouseLeftButtonDown += (_, _) => _timeline?.BeginChange();
        slider.ValueChanged += (_, e) =>
        {
            shown.Text = format(e.NewValue);
            ChangeCaption(d => apply(d, e.NewValue), recordUndo: false);
        };
        row.Children.Add(name);
        row.Children.Add(shown);
        row.Children.Add(slider);
        SubtitleCardPanel.Children.Add(row);
    }

    // ----- Bausteine -----

    private static TextBlock Heading(string text) => new()
    {
        Text = text,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(0, 10, 0, 5),
    };

    private static TextBlock Hint(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = CardMuted,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 6, 0, 0),
    };

    private static FrameworkElement Row(string label, FrameworkElement content)
    {
        var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var name = new TextBlock { Text = label, Width = 70, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(name, Dock.Left);
        row.Children.Add(name);
        row.Children.Add(content);
        return row;
    }

    private static ToggleButton Chip(string text, bool on) => new()
    {
        Content = text,
        IsChecked = on,
        Margin = new Thickness(0, 0, 6, 6),
        Padding = new Thickness(10, 3, 10, 3),
        Focusable = false,
    };

    // ----- Position -----

    private void QueuePositionSubtitleCard()
    {
        if (_subtitleCardQueued || SubtitleCard.Visibility != Visibility.Visible)
        {
            return;
        }

        _subtitleCardQueued = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _subtitleCardQueued = false;
            PositionSubtitleCard();
        }), System.Windows.Threading.DispatcherPriority.Render);
    }

    /// <summary>Karte oben rechts ins Video legen, höchstens so hoch wie das Video (Inhalt scrollt).</summary>
    private void PositionSubtitleCard()
    {
        if (SubtitleCard.Visibility != Visibility.Visible)
        {
            return;
        }

        Point topRight;
        double videoHeight;
        try
        {
            var toLayer = VideoBorder.TransformToVisual(ZoomCardLayer);
            topRight = toLayer.Transform(new Point(VideoBorder.ActualWidth, 0));
            videoHeight = VideoBorder.ActualHeight;
        }
        catch (InvalidOperationException)
        {
            return; // gerade umgehängt (Vollbild)
        }

        var layerHeight = ZoomCardLayer.ActualHeight;
        var maxHeight = Math.Max(220, Math.Min(Math.Max(videoHeight, 420) - 16, layerHeight - topRight.Y - 16));
        if (Math.Abs(SubtitleCard.MaxHeight - maxHeight) > 1)
        {
            SubtitleCard.MaxHeight = maxHeight;
        }

        var w = SubtitleCard.ActualWidth > 0 ? SubtitleCard.ActualWidth : SubtitleCard.Width;
        var left = Math.Clamp(topRight.X - w - 10, 8, Math.Max(8, ZoomCardLayer.ActualWidth - w - 8));
        var top = Math.Clamp(topRight.Y + 10, 8, Math.Max(8, layerHeight - 120));
        Canvas.SetLeft(SubtitleCard, Math.Round(left));
        Canvas.SetTop(SubtitleCard, Math.Round(top));
    }
}
