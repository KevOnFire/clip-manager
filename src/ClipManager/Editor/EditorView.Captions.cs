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
        PreviewMouseDown += (_, e) =>
        {
            // Klick in einer Ausklapp-Liste oder Farb-Palette der Karte (eigenes Fenster) zählt nicht als „woanders“
            if (e.OriginalSource is Visual v && PresentationSource.FromVisual(v) is { } source && !ReferenceEquals(source, PresentationSource.FromVisual(this)))
            {
                return;
            }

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
            UpdateSubtitleHeader(item);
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
        var scroll = SubtitleScroll.VerticalOffset;
        var sameTab = _builtTab == _subtitleTab && _builtFor == _subtitleCardFor;
        SubtitleCardPanel.Children.Clear();
        SubtitleFooterPanel.Children.Clear();
        SubtitleTabs.Children.Clear();
        SubtitleFooter.Visibility = Visibility.Collapsed;
        _captionBar = null;
        _captionBarText = null;
        _captionBarPercent = null;
        if (SubtitleItem is not { Caption: { } data } item)
        {
            return;
        }

        UpdateSubtitleHeader(item);
        foreach (var (key, label) in new[] { ("erkennen", "Erkennen"), ("text", "Text"), ("sprecher", "Sprecher"), ("aussehen", "Aussehen") })
        {
            var tab = Segment(label, _subtitleTab == key);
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

        // Gleicher Reiter neu aufgebaut (z. B. nach einem Klick): Bildlauf bleibt, wo er war
        _builtTab = _subtitleTab;
        _builtFor = _subtitleCardFor;
        if (sameTab && scroll > 0)
        {
            SubtitleScroll.UpdateLayout();
            SubtitleScroll.ScrollToVerticalOffset(scroll);
        }
        else
        {
            SubtitleScroll.ScrollToTop();
        }

        QueuePositionSubtitleCard();
    }

    private string? _builtTab;
    private string? _builtFor;
    private TextBlock? _captionBarPercent;

    /// <summary>Kopf: Stand als Abzeichen, darunter der Zeitbereich.</summary>
    private void UpdateSubtitleHeader(OverlayItem item)
    {
        SubtitleCardInfo.Text = $"{TimeText.Format(TimeSpan.FromSeconds(item.Start))} – {TimeText.Format(TimeSpan.FromSeconds(item.End))} · {(item.End - item.Start).ToString("0.0", System.Globalization.CultureInfo.GetCultureInfo("de-DE"))} s";
        string badge;
        if (_captionRun != null && _captionRunFor == item.Id)
        {
            badge = "Wird erkannt …";
        }
        else if (item.Caption is not { IsRecognized: true } data)
        {
            badge = "Noch nicht erkannt";
        }
        else
        {
            var lines = data.LinesIn(item.Start, item.End).ToList();
            var people = lines.Select(l => l.Speaker).Distinct().Count();
            badge = lines.Count == 0 ? "Nichts gesagt" : $"{lines.Count} Zeile{(lines.Count == 1 ? "" : "n")} · {people} Person{(people == 1 ? "" : "en")}";
        }

        SubtitleBadgeText.Text = badge;
    }

    // ----- Reiter „Erkennen“ -----

    private void BuildCaptionRecognizeTab(OverlayItem item, CaptionData data)
    {
        var panel = SubtitleCardPanel;
        var names = CaptionTrackNames();
        var on = data.Tracks.Count(t => t < names.Count);
        panel.Children.Add(SectionLabel("Wer redet auf welcher Spur?", names.Count > 0 ? $"{on} von {names.Count} an" : null));
        if (names.Count == 0)
        {
            panel.Children.Add(Hint("Dieser Clip hat keinen Ton."));
            return;
        }

        var running = _captionRun != null;
        var list = new StackPanel();
        for (var i = 0; i < names.Count; i++)
        {
            var track = i;
            var enabled = data.Tracks.Contains(i);
            var row = new DockPanel { Margin = new Thickness(12, 7, 10, 7), MinHeight = 36 };
            var toggle = new Wpf.Ui.Controls.ToggleSwitch { IsChecked = enabled, Focusable = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0), IsEnabled = !running };
            toggle.Click += (_, _) =>
            {
                ChangeCaption(d =>
                {
                    d.Tracks.Remove(track);
                    if (toggle.IsChecked == true)
                    {
                        d.Tracks.Add(track);
                        d.Tracks.Sort();
                    }
                });
                BuildSubtitleCard();
            };
            DockPanel.SetDock(toggle, Dock.Left);
            row.Children.Add(toggle);

            var icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = TrackSymbol(names[i], i, names.Count), FontSize = 17, Foreground = enabled ? Brushes.White : CardMuted, Width = 22, Margin = new Thickness(2, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(icon, Dock.Left);
            row.Children.Add(icon);

            if (enabled)
            {
                // Wie viele reden auf dieser Spur? Mehrere = Stimmen per KI trennen
                var single = data.SingleSpeakerTracks.Contains(i);
                var seg = SegmentGroup(new[] { ("1 Person", single, "Hier redet nur eine Person (z. B. dein Mikro)"), ("Mehrere", !single, "Mehrere Leute: die KI erkennt, wer was sagt") }, small: true, (index) =>
                {
                    ChangeCaption(d =>
                    {
                        d.SingleSpeakerTracks.Remove(track);
                        if (index == 0)
                        {
                            d.SingleSpeakerTracks.Add(track);
                        }
                        else
                        {
                            d.Diarize = true;
                        }
                    });
                    BuildSubtitleCard();
                });
                seg.IsEnabled = !running;
                seg.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(seg, Dock.Right);
                row.Children.Add(seg);
            }

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = names[i], FontSize = 13.5, Foreground = enabled ? Brushes.White : CardSoft, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = TrackNote(names[i], i, names.Count), FontSize = 11.5, Foreground = CardMuted, TextTrimming = TextTrimming.CharacterEllipsis });
            row.Children.Add(text);

            if (i > 0)
            {
                list.Children.Add(new Border { Height = 1, Background = CardDivider });
            }

            list.Children.Add(row);
        }

        panel.Children.Add(Group(list));
        if (data.Tracks.Contains(0) && data.Tracks.Count > 1 && names.Count > 2)
        {
            panel.Children.Add(Warn($"„{names[0]}“ enthält schon alle Stimmen. Zusammen mit den anderen Spuren steht dann alles doppelt da."));
        }

        // Sprache + Genauigkeit nebeneinander
        var grid = new Grid { Margin = new Thickness(0, 16, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var left = new StackPanel();
        left.Children.Add(SectionLabel("Sprache", null, top: 0));
        var language = new ComboBox { Focusable = false, IsEnabled = !running };
        foreach (var (code, name) in CaptionLanguages)
        {
            language.Items.Add(new ComboBoxItem { Content = name, Tag = code, IsSelected = code == data.Language });
        }

        language.SelectionChanged += (_, _) =>
        {
            if (language.SelectedItem is ComboBoxItem { Tag: string code } && code != SubtitleItem?.Caption?.Language)
            {
                ChangeCaption(d => d.Language = code);
                BuildSubtitleCard();
            }
        };
        left.Children.Add(language);
        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        var right = new StackPanel();
        right.Children.Add(SectionLabel("Genauigkeit", null, top: 0));
        var quality = SegmentGroup(new[] { ("Schnell", data.Quality == "fast", "Kleineres Modell, flott"), ("Genau", data.Quality != "fast", "Versteht am meisten") }, small: false, index =>
        {
            ChangeCaption(d => d.Quality = index == 0 ? "fast" : "accurate");
            BuildSubtitleCard();
        });
        quality.IsEnabled = !running;
        right.Children.Add(quality);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        panel.Children.Add(grid);

        panel.Children.Add(Hint(data.Quality == "fast"
            ? "Schnell: kleines Modell, gut bei klarer Sprache."
            : data.Language == "de"
                ? "Genau + Deutsch: extra auf Deutsch trainiertes Modell, prüft mehrere Möglichkeiten pro Satz. Dauert länger, macht deutlich weniger Fehler."
                : "Genau: großes Modell, prüft mehrere Möglichkeiten pro Satz. Dauert länger, versteht am meisten."));

        // Namen und Spielbegriffe als Hinweis für Whisper (gilt für alle Clips)
        panel.Children.Add(SectionLabel("Namen & Wörter", "optional, für alle Clips"));
        var words = new Wpf.Ui.Controls.TextBox
        {
            PlaceholderText = "z. B. Kev, Jonas, Valorant, Spike, Clutch",
            Text = App.Settings.CaptionWords,
            IsEnabled = !running,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = false,
        };
        words.LostKeyboardFocus += (_, _) =>
        {
            if (words.Text != App.Settings.CaptionWords)
            {
                App.Settings.CaptionWords = words.Text.Trim();
                App.SaveSettings();
            }
        };
        panel.Children.Add(words);
        panel.Children.Add(Hint("Namen von Freunden und Begriffe aus dem Spiel, durch Komma getrennt. Die KI schreibt sie dann eher richtig."));

        BuildCaptionFooter(item, data, names);
    }

    /// <summary>Fuß der Karte: Start-Knopf (einziges farbiges Element) oder Fortschritt mit Abbrechen.</summary>
    private void BuildCaptionFooter(OverlayItem item, CaptionData data, List<string> names)
    {
        SubtitleFooter.Visibility = Visibility.Visible;
        var footer = SubtitleFooterPanel;
        var running = _captionRun != null;
        if (running && _captionRunFor == item.Id)
        {
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            _captionBarPercent = new TextBlock { Text = $"{_captionProgress.Fraction * 100:0} %", Foreground = CardMuted, FontSize = 12.5 };
            DockPanel.SetDock(_captionBarPercent, Dock.Right);
            _captionBarText = new TextBlock { Text = _captionProgress.Text, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
            top.Children.Add(_captionBarPercent);
            top.Children.Add(_captionBarText);
            footer.Children.Add(top);
            _captionBar = new ProgressBar { Height = 6, Maximum = 1, Value = _captionProgress.Fraction };
            footer.Children.Add(_captionBar);
            var cancel = new Button { Content = "Abbrechen", Style = CardStyle<Style>("CcGhost"), Margin = new Thickness(0, 10, 0, 0), Padding = new Thickness(14, 0, 14, 0), HorizontalAlignment = HorizontalAlignment.Center, BorderBrush = CardLine, BorderThickness = new Thickness(1) };
            cancel.Click += (_, _) => _captionRun?.Cancel();
            footer.Children.Add(cancel);
            return;
        }

        var missing = SpeechModels.Missing(App.SpeechFolder, data.Quality, data.Language, NeedsDiarizer(data, names.Count));
        var start = new Wpf.Ui.Controls.Button
        {
            Appearance = Wpf.Ui.Controls.ControlAppearance.Primary,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Height = 42,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Focusable = false,
            IsEnabled = !running && data.Tracks.Count > 0,
            ToolTip = running ? "Es läuft schon eine Erkennung" : data.Tracks.Count == 0 ? "Erst oben eine Spur einschalten" : null,
            Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Mic24 },
            Content = data.IsRecognized ? "Neu erkennen" : "Text erkennen",
        };
        start.Click += (_, _) => _ = RecognizeCaptionAsync(item.Id);
        footer.Children.Add(start);

        string note;
        if (missing.Count > 0)
        {
            note = $"Lädt beim ersten Mal {SpeechModels.SizeText(missing.Sum(m => m.Size)).Replace("ca. ", "")}, danach alles offline";
        }
        else if (data.IsRecognized && (item.Start < data.RecognizedStart!.Value - 0.3 || item.End > data.RecognizedEnd!.Value + 0.3))
        {
            note = "Der Balken ist länger als der erkannte Teil. Neu erkennen holt den Rest.";
        }
        else if (data.IsRecognized)
        {
            note = $"Erkannt mit {SpeechRecognizer.LastDevice}. Neu erkennen ersetzt den Text, Aussehen und Namen bleiben.";
        }
        else
        {
            note = "Läuft komplett offline auf deinem PC";
        }

        footer.Children.Add(new TextBlock { Text = note, FontSize = 12, Foreground = CardMuted, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 8, 0, 0) });
    }

    private static Wpf.Ui.Controls.SymbolRegular TrackSymbol(string name, int index, int count)
    {
        var n = name.ToLowerInvariant();
        if (CaptionRecognition.IsMicName(name))
        {
            return Wpf.Ui.Controls.SymbolRegular.Mic24;
        }

        if (n.Contains("discord") || n.Contains("chat") || n.Contains("team") || n.Contains("voice"))
        {
            return Wpf.Ui.Controls.SymbolRegular.Headphones24;
        }

        if (n.Contains("spotify") || n.Contains("musik") || n.Contains("music") || n.Contains("🎵") || n.Contains("browser"))
        {
            return Wpf.Ui.Controls.SymbolRegular.MusicNote224;
        }

        if (n.Contains("game") || n.Contains("spiel"))
        {
            return Wpf.Ui.Controls.SymbolRegular.Games24;
        }

        return index == 0 && count > 2 ? Wpf.Ui.Controls.SymbolRegular.Speaker224 : Wpf.Ui.Controls.SymbolRegular.Speaker224;
    }

    private static string TrackNote(string name, int index, int count)
    {
        var n = name.ToLowerInvariant();
        if (CaptionRecognition.IsMicName(name))
        {
            return $"Spur {index + 1} · dein Mikro";
        }

        if (n.Contains("discord") || n.Contains("chat") || n.Contains("team") || n.Contains("voice"))
        {
            return $"Spur {index + 1} · Sprachchat";
        }

        if (n.Contains("spotify") || n.Contains("musik") || n.Contains("music") || n.Contains("🎵") || n.Contains("browser"))
        {
            return $"Spur {index + 1} · Musik";
        }

        if (n.Contains("game") || n.Contains("spiel"))
        {
            return $"Spur {index + 1} · Spielton";
        }

        return index == 0 && count > 2 ? $"Spur 1 · alles gemischt" : $"Spur {index + 1}";
    }

    private static bool NeedsDiarizer(CaptionData data, int trackCount) =>
        data.Tracks.Any(t => t < trackCount && !data.SingleSpeakerTracks.Contains(t));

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

        if (_captionBarPercent != null)
        {
            _captionBarPercent.Text = $"{Math.Clamp(p.Fraction, 0, 1) * 100:0} %";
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
            var missing = SpeechModels.Missing(App.SpeechFolder, data.Quality, data.Language, diarize);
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
            var whisper = SpeechModels.PathOf(App.SpeechFolder, SpeechModels.Whisper(data.Quality, data.Language));
            var offset = missing.Count > 0 ? 0.3 : 0;
            var inner = new Progress<CaptionProgress>(p => ShowCaptionProgress(new CaptionProgress(offset + p.Fraction * (1 - offset), p.Text)));
            var myName = App.Settings.CaptionMyName;
            var options = SpeechOptions.For(whisper, App.Settings.CaptionWords);
            var settings = data.Clone();
            var (from, to) = (item.Start, item.End);
            var result = await Task.Run(async () =>
            {
                SpeakerDiarizer? diarizer = null;
                SpeakerSegmenter? segmenter = null;
                try
                {
                    // Segmentierung: findet, wo geredet wird (auch leise/unter Lärm), und hilft beim Stimmen-Trennen
                    CaptionRecognition.Segmenter? segment = null;
                    if (SpeechModels.IsInstalled(App.SpeechFolder, SpeechModels.Segmentation))
                    {
                        segment = (samples, ct) =>
                        {
                            segmenter ??= new SpeakerSegmenter(SpeechModels.PathOf(App.SpeechFolder, SpeechModels.Segmentation));
                            return segmenter.Run(samples, SpeakerSegmenter.StepFor(samples.Length), ct);
                        };
                    }

                    CaptionRecognition.Diarizer? diarize2 = null;
                    if (diarize)
                    {
                        // Stimmen nach Fingerabdruck (alle 0,25 s) trennen; wo geredet wird, sagt die Segmentierung
                        diarize2 = (samples, chunks, ct) =>
                        {
                            diarizer ??= new SpeakerDiarizer(SpeechModels.PathOf(App.SpeechFolder, SpeechModels.Speakers));
                            return chunks != null
                                ? diarizer.DiarizeWindows(samples, chunks, ct)
                                : diarizer.DiarizeWindows(samples, SpeechActivity.FromLevel(samples), ct);
                        };
                    }

                    return await CaptionRecognition.RunAsync(
                        settings,
                        from,
                        to,
                        tracks,
                        (samples, language, activity, p, ct) => SpeechRecognizer.RecognizeAsync(whisper, samples, language, p, ct, options, activity),
                        diarize2,
                        myName,
                        inner,
                        cts.Token,
                        segment);
                }
                finally
                {
                    diarizer?.Dispose();
                    segmenter?.Dispose();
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
        BuildCaptionTextTools(item, data);
        if (lines.Count == 0)
        {
            panel.Children.Add(Empty(data.IsRecognized
                ? "In diesem Bereich wurde nichts gesagt. Mit „Text hier“ kannst du selbst etwas einfügen."
                : "Noch kein Text. Unter „Erkennen“ starten oder mit „Text hier“ selbst schreiben."));
            return;
        }

        panel.Children.Add(new TextBlock { Text = "Text anklicken und ändern. Zeit = hinspringen, Name = Person wählen, ⋯ = teilen, verbinden, Zeiten, andere Vorschläge.", FontSize = 12, Foreground = CardMuted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        var unsureCount = lines.Sum(x => x.Line.Words.Count(w => w.IsUnsure));
        if (unsureCount > 0)
        {
            panel.Children.Add(BuildUnsureBar(item, data, lines.Select(x => x.Index).ToList(), unsureCount));
        }

        TextBox? focus = null;
        var focusWord = _focusCaptionWord;
        _focusCaptionWord = -1;
        foreach (var (line, index) in lines)
        {
            var speaker = data.FindSpeaker(line.Speaker);
            var hidden = speaker?.Hidden == true;
            var color = new SolidColorBrush(CaptionVisuals.ColorOf(speaker?.Color));
            var card = new Border { Background = CardGroup, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 0, 6), Opacity = hidden ? 0.5 : 1, ClipToBounds = true };
            var dock = new DockPanel();
            dock.Children.Add(Docked(new Border { Width = 3, Background = color }, Dock.Left));
            var body = new StackPanel { Margin = new Thickness(6, 6, 6, 6) };

            var head = new DockPanel { Margin = new Thickness(4, 0, 0, 0) };
            var lineIndex = index;
            var remove = new Button { Style = CardStyle<Style>("CcGhost"), Width = 26, MinHeight = 24, Height = 24, Padding = new Thickness(0), ToolTip = "Zeile löschen", Content = new TextBlock { Text = "✕", FontSize = 11 } };
            remove.Click += (_, _) =>
            {
                ChangeCaption(d => d.Lines.RemoveAt(lineIndex), rememberStyle: false);
                BuildSubtitleCard();
            };
            head.Children.Add(Docked(remove, Dock.Right));
            var more = new Button { Style = CardStyle<Style>("CcGhost"), Width = 26, MinHeight = 24, Height = 24, Padding = new Thickness(0), ToolTip = "Teilen, verbinden, Zeiten, andere Vorschläge", Content = new TextBlock { Text = "⋯", FontSize = 14, Margin = new Thickness(0, -3, 0, 0) } };
            more.Click += (_, _) => ShowCaptionLineMenu(more, item, lineIndex);
            head.Children.Add(Docked(more, Dock.Right));
            var listen = new Button { Style = CardStyle<Style>("CcGhost"), Width = 26, MinHeight = 24, Height = 24, Padding = new Thickness(0), ToolTip = "Anhören (nur diese Zeile)", Content = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Play24, Filled = true, FontSize = 12 } };
            var lineStart = line.Start;
            var lineEnd = line.End;
            listen.Click += (_, _) => PlayCaptionRange(lineStart, lineEnd);
            head.Children.Add(Docked(listen, Dock.Right));
            if (line.HasUnsure)
            {
                var ok = new Button { Style = CardStyle<Style>("CcGhost"), Foreground = UnsureBrush, Width = 26, MinHeight = 24, Height = 24, Padding = new Thickness(0), ToolTip = "Passt so (Markierung weg)", Content = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Checkmark24, FontSize = 13 } };
                ok.Click += (_, _) =>
                {
                    ChangeCaption(d => d.Lines[lineIndex].MarkChecked(), rememberStyle: false);
                    BuildSubtitleCard();
                };
                head.Children.Add(Docked(ok, Dock.Right));
            }

            var heading = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var who = new Button
            {
                Style = CardStyle<Style>("CcGhost"),
                Foreground = color,
                MinHeight = 24,
                Height = 24,
                Padding = new Thickness(4, 0, 4, 0),
                ToolTip = "Person wählen",
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new TextBlock { Text = speaker?.Name ?? "?", FontWeight = FontWeights.SemiBold, FontSize = 12.5 },
                        new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.ChevronDown24, FontSize = 11, Margin = new Thickness(3, 1, 0, 0) },
                    },
                },
            };
            who.Click += (_, _) => ShowSpeakerPicker(who, lineIndex);
            heading.Children.Add(who);
            var start = line.Start;
            var time = new Button { Style = CardStyle<Style>("CcGhost"), Foreground = CardMuted, MinHeight = 24, Height = 24, Padding = new Thickness(4, 0, 4, 0), ToolTip = "Hierhin springen", Content = new TextBlock { Text = $"{TimeText.Format(TimeSpan.FromSeconds(line.Start))} · {line.End - line.Start:0.0} s", FontSize = 12 } };
            time.Click += (_, _) => Seek(TimeSpan.FromSeconds(start));
            heading.Children.Add(time);
            if (hidden)
            {
                heading.Children.Add(new TextBlock { Text = "· ausgeblendet", FontSize = 12, Foreground = CardMuted, VerticalAlignment = VerticalAlignment.Center });
            }

            head.Children.Add(heading);
            body.Children.Add(head);

            var text = new TextBox { Text = line.Text, Style = CardStyle<Style>("CcInline") };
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
            var seekOnFocus = true;
            text.GotKeyboardFocus += (_, _) =>
            {
                if (seekOnFocus)
                {
                    Seek(TimeSpan.FromSeconds(start));
                }

                seekOnFocus = true;
            };

            if (line.HasUnsure)
            {
                // Unsichere Wörter orange; Klick auf ein Wort = gleich ändern (Wort ist markiert), Abspielkopf springt hin
                var view = UnsureView(line, out var wordAt);
                var viewBox = new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(9, 5, 9, 5), Background = Brushes.Transparent, Cursor = Cursors.IBeam, Child = view, ToolTip = "Orange = unsicher erkannt. Anklicken zum Ändern." };
                viewBox.MouseEnter += (_, _) => viewBox.Background = CardHover;
                viewBox.MouseLeave += (_, _) => viewBox.Background = Brushes.Transparent;
                void Edit(int word)
                {
                    viewBox.Visibility = Visibility.Collapsed;
                    text.Visibility = Visibility.Visible;
                    if (word >= 0 && word < wordAt.Count)
                    {
                        seekOnFocus = false;
                        Seek(TimeSpan.FromSeconds(Math.Max(0, line.Words[word].Start - 0.2)));
                    }

                    text.Focus();
                    if (word >= 0 && word < wordAt.Count)
                    {
                        text.Select(wordAt[word].At, wordAt[word].Length);
                    }
                    else
                    {
                        text.CaretIndex = text.Text.Length;
                    }
                }

                viewBox.MouseLeftButtonUp += (_, e) =>
                {
                    Edit(e.OriginalSource is System.Windows.Documents.Run { Tag: int w } ? w : -1);
                    e.Handled = true;
                };
                text.Visibility = Visibility.Collapsed;
                text.LostKeyboardFocus += (_, _) =>
                {
                    // nichts geändert: wieder mit Markierung zeigen
                    if (text.Text.Trim() == line.Text)
                    {
                        text.Visibility = Visibility.Collapsed;
                        viewBox.Visibility = Visibility.Visible;
                    }
                };
                var both = new Grid();
                both.Children.Add(viewBox);
                both.Children.Add(text);
                body.Children.Add(both);
                if (index == _focusCaptionLine && focusWord >= 0)
                {
                    var w = focusWord;
                    Dispatcher.BeginInvoke(() =>
                    {
                        card.BringIntoView();
                        Edit(w);
                    }, System.Windows.Threading.DispatcherPriority.Loaded);
                }
            }
            else
            {
                body.Children.Add(text);
            }

            dock.Children.Add(body);
            card.Child = dock;
            panel.Children.Add(card);
            if (index == _focusCaptionLine)
            {
                if (!line.HasUnsure || focusWord < 0)
                {
                    focus = text;
                }

                card.BorderBrush = AccentBrush;
                card.BorderThickness = new Thickness(1);
            }
        }

        // Neu eingefügte Zeile: hinscrollen und gleich zum Tippen bereit
        _focusCaptionLine = -1;
        if (focus is { } box)
        {
            Dispatcher.BeginInvoke(() =>
            {
                box.Visibility = Visibility.Visible;
                box.BringIntoView();
                box.Focus();
                box.SelectAll();
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    private static readonly Brush UnsureBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0x4C)));
    private static readonly Brush CardHover = Freeze(new SolidColorBrush(Color.FromRgb(0x24, 0x24, 0x2C)));

    /// <summary>Wort, das nach dem Neuaufbau gleich markiert wird (in <see cref="_focusCaptionLine"/>), −1 = keins.</summary>
    private int _focusCaptionWord = -1;

    /// <summary>Zeile als Text mit orange markierten unsicheren Wörtern; wordAt = Stelle jedes Worts im Text (zum Markieren beim Ändern).</summary>
    private static TextBlock UnsureView(CaptionLine line, out List<(int At, int Length)> wordAt)
    {
        var view = new TextBlock { FontSize = 13.5, Foreground = new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF4)), TextWrapping = TextWrapping.Wrap };
        var dotted = new TextDecoration(TextDecorationLocation.Underline, new Pen(UnsureBrush, 1.6) { DashStyle = DashStyles.Dot }, 2, TextDecorationUnit.FontRecommended, TextDecorationUnit.Pixel);
        wordAt = new List<(int, int)>();
        var offset = 0;
        for (var i = 0; i < line.Words.Count; i++)
        {
            if (i > 0)
            {
                view.Inlines.Add(new System.Windows.Documents.Run(" "));
                offset++;
            }

            var word = line.Words[i];
            var run = new System.Windows.Documents.Run(word.Text) { Tag = i };
            if (word.IsUnsure)
            {
                run.Foreground = UnsureBrush;
                run.TextDecorations = new TextDecorationCollection { dotted };
            }

            view.Inlines.Add(run);
            wordAt.Add((offset, word.Text.Length));
            offset += word.Text.Length;
        }

        return view;
    }

    /// <summary>Oben im Text-Reiter: wie viele Wörter unsicher sind + „Nächstes“ springt zum nächsten (hört man gleich).</summary>
    private FrameworkElement BuildUnsureBar(OverlayItem item, CaptionData data, List<int> visible, int count)
    {
        var bar = new Border { Background = Freeze(new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xB0, 0x4C))), BorderBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xB0, 0x4C))), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9), Padding = new Thickness(10, 6, 6, 6), Margin = new Thickness(0, 0, 0, 10) };
        var dock = new DockPanel();
        var next = new Button { Style = CardStyle<Style>("CcGhost"), Foreground = UnsureBrush, MinHeight = 26, Padding = new Thickness(8, 0, 8, 0), Content = "Nächstes ›", ToolTip = "Zum nächsten unsicheren Wort springen und ändern" };
        next.Click += (_, _) =>
        {
            // ab dem Abspielkopf das nächste unsichere Wort (am Ende wieder von vorne)
            var now = Position.TotalSeconds + 0.05;
            var all = visible.SelectMany(i => data.Lines[i].Words.Select((w, k) => (Line: i, Word: k, w.Start, w.IsUnsure))).Where(x => x.IsUnsure).OrderBy(x => x.Start).ToList();
            if (all.Count == 0)
            {
                return;
            }

            var hit = all.FirstOrDefault(x => x.Start > now);
            if (hit == default)
            {
                hit = all[0];
            }

            _focusCaptionLine = hit.Line;
            _focusCaptionWord = hit.Word;
            BuildSubtitleCard();
        };
        dock.Children.Add(Docked(next, Dock.Right));
        dock.Children.Add(Docked(new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = UnsureBrush, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center }, Dock.Left));
        dock.Children.Add(new TextBlock
        {
            Text = count == 1 ? "1 Wort ist unsicher (orange). Anhören und verbessern oder ✓ = passt." : $"{count} Wörter sind unsicher (orange). Anhören und verbessern oder ✓ = passt.",
            FontSize = 12,
            Foreground = Brushes.White,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        });
        bar.Child = dock;
        return bar;
    }

    /// <summary>Nur diesen Teil abspielen (etwas Luft davor/danach), danach hält es an.</summary>
    private void PlayCaptionRange(double from, double to)
    {
        SetPlaying(false);
        Seek(TimeSpan.FromSeconds(Math.Max(0, from - 0.3)));
        SetPlaying(true);
        _playUntil = TimeSpan.FromSeconds(to + 0.3);
    }

    /// <summary>Zeile, die nach dem Neuaufbau den Fokus bekommt (gerade eingefügt), −1 = keine.</summary>
    private int _focusCaptionLine = -1;

    /// <summary>Gerade offen: Suchen und Ersetzen.</summary>
    private bool _captionReplaceOpen;
    private string _captionFind = "";
    private string _captionReplace = "";

    /// <summary>Oben im Text-Reiter: „+ Text hier“ und „Ersetzen“ (aufklappbar).</summary>
    private void BuildCaptionTextTools(OverlayItem item, CaptionData data)
    {
        var panel = SubtitleCardPanel;
        var at = Math.Clamp(Position.TotalSeconds, item.Start, Math.Max(item.Start, item.End - CaptionEditing.MinLineSeconds));
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var replaceToggle = new ToggleButton { Style = CardStyle<Style>("CcPill"), IsChecked = _captionReplaceOpen, Content = "Ersetzen …", ToolTip = "Ein Wort überall ändern, z. B. einen falsch erkannten Namen" };
        replaceToggle.Click += (_, _) =>
        {
            _captionReplaceOpen = replaceToggle.IsChecked == true;
            BuildSubtitleCard();
        };
        bar.Children.Add(Docked(replaceToggle, Dock.Right));
        var add = new Button
        {
            Style = CardStyle<Style>("CcGhost"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 0, 12, 0),
            MinHeight = 30,
            Background = CardGroup,
            ToolTip = "Neue Zeile am Abspielkopf (2 s lang)",
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Add24, FontSize = 14, Margin = new Thickness(0, 0, 6, 0) },
                    new TextBlock { Text = $"Text hier ({TimeText.Format(TimeSpan.FromSeconds(at))})", FontSize = 12.5 },
                },
            },
        };
        add.Click += (_, _) => AddCaptionLineAt(item, at);
        bar.Children.Add(add);
        panel.Children.Add(bar);

        if (!_captionReplaceOpen)
        {
            return;
        }

        var box = new StackPanel { Margin = new Thickness(12, 10, 12, 12) };
        var find = new Wpf.Ui.Controls.TextBox { PlaceholderText = "Suchen, z. B. Kevin", Text = _captionFind, Margin = new Thickness(0, 0, 0, 6) };
        var replace = new Wpf.Ui.Controls.TextBox { PlaceholderText = "Ersetzen durch, z. B. Kev (leer = löschen)", Text = _captionReplace };
        var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var go = new Button { Style = CardStyle<Style>("CcGhost"), Background = AccentBrush, Foreground = Brushes.White, Padding = new Thickness(12, 0, 12, 0), MinHeight = 28, Content = "Alle ersetzen" };
        var count = new TextBlock { FontSize = 12, Foreground = CardMuted, VerticalAlignment = VerticalAlignment.Center };
        void Update()
        {
            _captionFind = find.Text;
            _captionReplace = replace.Text;
            var n = string.IsNullOrWhiteSpace(find.Text) || SubtitleItem?.Caption is not { } d ? 0 : CaptionEditing.Count(d, find.Text);
            count.Text = string.IsNullOrWhiteSpace(find.Text) ? "" : n == 1 ? "1 Treffer" : $"{n} Treffer";
            go.IsEnabled = n > 0;
        }

        find.TextChanged += (_, _) => Update();
        replace.TextChanged += (_, _) => Update();
        go.Click += (_, _) =>
        {
            var findText = find.Text;
            var replaceText = replace.Text;
            ChangeCaption(d => CaptionEditing.ReplaceAll(d, findText, replaceText), rememberStyle: false);
            _captionFind = "";
            _captionReplace = "";
            BuildSubtitleCard();
        };
        row.Children.Add(Docked(go, Dock.Right));
        row.Children.Add(count);
        box.Children.Add(find);
        box.Children.Add(replace);
        box.Children.Add(row);
        Update();
        var group = Group(box);
        group.Margin = new Thickness(0, 0, 0, 12);
        panel.Children.Add(group);
    }

    /// <summary>Neue Zeile am Abspielkopf; Person = wer davor geredet hat (sonst du), danach sofort tippen.</summary>
    private void AddCaptionLineAt(OverlayItem item, double at)
    {
        if (item.Caption is not { } data)
        {
            return;
        }

        var before = data.Lines.LastOrDefault(l => l.Start <= at);
        var speaker = before?.Speaker ?? data.Speakers.FirstOrDefault()?.Id;
        var index = -1;
        ChangeCaption(d =>
        {
            speaker ??= CaptionEditing.AddSpeaker(d, App.Settings.CaptionMyName);
            index = CaptionEditing.AddLine(d, at, speaker, "Text", item.End);
        }, rememberStyle: false);
        _subtitleTab = "text";
        _focusCaptionLine = index;
        BuildSubtitleCard();
    }

    /// <summary>Menü „⋯“ einer Zeile: am Abspielkopf teilen, mit nächster verbinden, Anfang/Ende auf den Abspielkopf.</summary>
    private void ShowCaptionLineMenu(FrameworkElement target, OverlayItem item, int lineIndex)
    {
        if (item.Caption is not { } data || lineIndex >= data.Lines.Count)
        {
            return;
        }

        var line = data.Lines[lineIndex];
        var now = Position.TotalSeconds;
        var time = TimeText.Format(TimeSpan.FromSeconds(now));
        var inside = now > line.Start + 0.05 && now < line.End - 0.05 && line.Words.Count > 1;
        var hasNext = lineIndex + 1 < data.Lines.Count;
        var menu = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.Bottom };
        void Add(string text, Wpf.Ui.Controls.SymbolRegular icon, bool enabled, Action<CaptionData> change)
        {
            var entry = new MenuItem { Header = text, IsEnabled = enabled, Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = icon, FontSize = 16 } };
            entry.Click += (_, _) =>
            {
                ChangeCaption(change, rememberStyle: false);
                BuildSubtitleCard();
            };
            menu.Items.Add(entry);
        }

        Add(inside ? $"Hier teilen ({time})" : line.Words.Count > 1 ? "In der Mitte teilen" : "Teilen (nur ein Wort)", Wpf.Ui.Controls.SymbolRegular.SplitVertical24, line.Words.Count > 1,
            d => CaptionEditing.Split(d, lineIndex, inside ? now : double.MaxValue));
        Add("Mit nächster Zeile verbinden", Wpf.Ui.Controls.SymbolRegular.ArrowJoin20, hasNext, d => CaptionEditing.MergeWithNext(d, lineIndex));
        menu.Items.Add(new Separator());
        Add($"Anfang auf {time} setzen", Wpf.Ui.Controls.SymbolRegular.ArrowStepInLeft24, line.End - now >= CaptionEditing.MinLineSeconds,
            d => CaptionEditing.SetTimes(d, lineIndex, now, d.Lines[lineIndex].End));
        Add($"Ende auf {time} setzen", Wpf.Ui.Controls.SymbolRegular.ArrowStepInRight24, now - line.Start >= CaptionEditing.MinLineSeconds,
            d => CaptionEditing.SetTimes(d, lineIndex, d.Lines[lineIndex].Start, now));
        Add("0,5 s länger", Wpf.Ui.Controls.SymbolRegular.Add24, true, d => CaptionEditing.SetTimes(d, lineIndex, d.Lines[lineIndex].Start, d.Lines[lineIndex].End + 0.5));
        Add("0,5 s kürzer", Wpf.Ui.Controls.SymbolRegular.Subtract24, line.End - line.Start - 0.5 >= CaptionEditing.MinLineSeconds,
            d => CaptionEditing.SetTimes(d, lineIndex, d.Lines[lineIndex].Start, d.Lines[lineIndex].End - 0.5));
        menu.Items.Add(new Separator());
        Add("Neue Zeile danach", Wpf.Ui.Controls.SymbolRegular.TextAdd20, true, d => _focusCaptionLine = CaptionEditing.AddLine(d, d.Lines[lineIndex].End, d.Lines[lineIndex].Speaker, "Text", item.End));
        var alternatives = new MenuItem { Header = "Andere Vorschläge …", IsEnabled = _captionRun == null, Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Sparkle24, FontSize = 16 } };
        alternatives.Click += (_, _) => _ = ShowCaptionAlternativesAsync(target, item, lineIndex);
        menu.Items.Insert(0, alternatives);
        menu.Items.Insert(1, new Separator());
        menu.IsOpen = true;
    }

    /// <summary>
    /// „Andere Vorschläge“: die Zeile wird nochmal auf mehrere Arten erkannt (genauer, mit mehr Ton drumherum, mit etwas
    /// Zufall). Die anderen Ergebnisse stehen zur Auswahl, Klick übernimmt sie (mit Wort-Zeiten). Läuft nur für diese Zeile.
    /// </summary>
    private async Task ShowCaptionAlternativesAsync(FrameworkElement target, OverlayItem item, int lineIndex)
    {
        if (item.Caption is not { } data || lineIndex >= data.Lines.Count || _timeline is not { } timeline || App.LocateFfmpeg() is not { } ffmpeg)
        {
            return;
        }

        var line = data.Lines[lineIndex].Clone();
        var whisper = SpeechModels.PathOf(App.SpeechFolder, SpeechModels.Whisper(data.Quality, data.Language));
        var popup = new Popup { PlacementTarget = target, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, VerticalOffset = 4, HorizontalOffset = -260 };
        var list = new StackPanel { Width = 300, Margin = new Thickness(6) };
        popup.Child = new Border { Background = CardPopup, BorderBrush = CardLine, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(4), Child = list };
        list.Children.Add(new TextBlock { Text = "Andere Vorschläge", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(6, 2, 6, 2) });
        var status = new TextBlock { Text = "Hört nochmal genauer hin …", FontSize = 12, Foreground = CardMuted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 2, 6, 6) };
        list.Children.Add(status);
        var bar = new ProgressBar { Height = 4, Minimum = 0, Maximum = 1, Margin = new Thickness(6, 0, 6, 6) };
        list.Children.Add(bar);
        popup.IsOpen = true;
        if (!System.IO.File.Exists(whisper))
        {
            status.Text = "Erst einmal unter „Erkennen“ starten, dann ist das Sprachmodell da.";
            list.Children.Remove(bar);
            return;
        }

        using var cts = new CancellationTokenSource();
        popup.Closed += (_, _) => cts.Cancel();
        try
        {
            var wavs = await App.AudioTracks.GetOrCreateAsync(ffmpeg.Ffmpeg, _clip, timeline.Tracks.Count, cts.Token);
            var track = data.FindSpeaker(line.Speaker)?.Track is >= 0 and var t ? t : data.Tracks.FirstOrDefault();
            if (wavs == null || track >= wavs.Count)
            {
                throw new InvalidOperationException("Die Tonspur konnte nicht gelesen werden.");
            }

            var from = Math.Max(0, line.Start - 2.5);
            var to = line.End + 2.5;
            var samples = await Task.Run(() => SpeechAudio.Read(wavs[track], from, to), cts.Token);
            var options = SpeechOptions.For(whisper, App.Settings.CaptionWords);
            var progress = new Progress<double>(p => bar.Value = p);
            var found = await Task.Run(() => SpeechRecognizer.AlternativesAsync(whisper, samples, line.Start - from, line.End - from, data.Language, options, line.Text, progress, cts.Token), cts.Token);
            list.Children.Remove(bar);
            if (found.Count == 0)
            {
                status.Text = "Keine anderen Möglichkeiten gefunden. Du kannst den Text auch direkt anklicken und ändern.";
                return;
            }

            status.Text = "Anklicken zum Übernehmen:";
            foreach (var alt in found)
            {
                var words = alt.Words.Select(w => new CaptionWord { Text = w.Text, Start = w.Start + from, End = w.End + from }).ToList();
                var choice = new Button
                {
                    Style = CardStyle<Style>("CcGhost"),
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(10, 6, 10, 6),
                    Margin = new Thickness(0, 0, 0, 2),
                    Content = new TextBlock { Text = alt.Text, FontSize = 13, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap },
                };
                choice.Click += (_, _) =>
                {
                    popup.IsOpen = false;
                    ChangeCaption(d =>
                    {
                        // Zeile suchen (falls inzwischen Zeilen dazukamen), Wörter tauschen, Zeit der Zeile bleibt
                        var i = d.Lines.FindIndex(l => Math.Abs(l.Start - line.Start) < 0.001 && l.Speaker == line.Speaker);
                        if (i < 0)
                        {
                            return;
                        }

                        var target = d.Lines[i];
                        foreach (var w in words)
                        {
                            w.Start = Math.Clamp(w.Start, target.Start, target.End);
                            w.End = Math.Clamp(w.End, w.Start, target.End);
                        }

                        target.Words = words;
                    }, rememberStyle: false);
                    BuildSubtitleCard();
                };
                list.Children.Add(choice);
            }
        }
        catch (OperationCanceledException)
        {
            // zugemacht
        }
        catch (Exception ex)
        {
            Log.Error("Andere Vorschläge fehlgeschlagen", ex);
            list.Children.Remove(bar);
            status.Text = "Ging leider nicht: " + ex.Message;
        }
    }

    /// <summary>Klick auf den Namen einer Zeile: Liste aller Personen zum Auswählen (+ neue Person).</summary>
    private void ShowSpeakerPicker(FrameworkElement target, int lineIndex)
    {
        if (SubtitleItem?.Caption is not { } data || lineIndex >= data.Lines.Count)
        {
            return;
        }

        var current = data.Lines[lineIndex].Speaker;
        var popup = new Popup { PlacementTarget = target, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, VerticalOffset = 4 };
        var list = new StackPanel { MinWidth = 190 };
        void Pick(Func<CaptionData, string> speaker)
        {
            popup.IsOpen = false;
            ChangeCaption(d => d.Lines[lineIndex].Speaker = speaker(d), rememberStyle: false);
            BuildSubtitleCard();
        }

        foreach (var s in data.Speakers)
        {
            var id = s.Id;
            var row = new DockPanel();
            if (id == current)
            {
                row.Children.Add(Docked(new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Checkmark24, FontSize = 14, Foreground = Brushes.White, Margin = new Thickness(10, 0, 0, 0) }, Dock.Right));
            }

            row.Children.Add(Docked(new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(CaptionVisuals.ColorOf(s.Color)), Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center }, Dock.Left));
            row.Children.Add(new TextBlock { Text = s.Name + (s.Hidden ? " (ausgeblendet)" : ""), FontSize = 13, Foreground = s.Hidden ? CardMuted : Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            var button = new Button { Style = CardStyle<Style>("CcGhost"), HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 0, 10, 0), MinHeight = 32, Content = row };
            button.Click += (_, _) => Pick(_ => id);
            list.Children.Add(button);
        }

        list.Children.Add(new Border { Height = 1, Background = CardDivider, Margin = new Thickness(4, 4, 4, 4) });
        var add = new Button
        {
            Style = CardStyle<Style>("CcGhost"),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 0, 10, 0),
            MinHeight = 32,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.PersonAdd24, FontSize = 14, Margin = new Thickness(0, 0, 8, 0) },
                    new TextBlock { Text = "Neue Person", FontSize = 13 },
                },
            },
            ToolTip = "Name änderst du unter „Sprecher“",
        };
        add.Click += (_, _) => Pick(d => CaptionEditing.AddSpeaker(d, null, d.FindSpeaker(current)?.Track ?? -1));
        list.Children.Add(add);
        popup.Child = new Border { Background = CardPopup, BorderBrush = CardLine, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(4), Child = list };
        popup.IsOpen = true;
    }

    // ----- Reiter „Sprecher“ -----

    private void BuildCaptionSpeakerTab(OverlayItem item, CaptionData data)
    {
        var panel = SubtitleCardPanel;
        if (data.Speakers.Count == 0)
        {
            panel.Children.Add(Empty("Noch niemand erkannt. Erst unter „Erkennen“ starten."));
            return;
        }

        var names = CaptionTrackNames();
        var mine = data.Speakers.Where(sp => IsMySpeaker(sp, names)).Select(sp => sp.Id).ToList();

        // Oben: Erklärung + „Nur mich zeigen“
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        if (mine.Count > 0 && data.Speakers.Count > mine.Count)
        {
            var onlyMine = data.Speakers.All(sp => sp.Hidden != mine.Contains(sp.Id));
            var only = new Button
            {
                Style = CardStyle<Style>("CcGhost"),
                Content = onlyMine ? "Alle zeigen" : "Nur mich zeigen",
                FontSize = 12.5,
                Height = 30,
                Padding = new Thickness(10, 0, 10, 0),
                BorderBrush = CardLine,
                BorderThickness = new Thickness(1),
                ToolTip = onlyMine ? "Alle Stimmen wieder anzeigen" : "Nur deine Stimme im Video, alle anderen ausblenden",
            };
            only.Click += (_, _) =>
            {
                ChangeCaption(d =>
                {
                    foreach (var sp in d.Speakers)
                    {
                        sp.Hidden = !onlyMine && !mine.Contains(sp.Id);
                    }
                }, rememberStyle: false);
                BuildSubtitleCard();
            };
            top.Children.Add(Docked(only, Dock.Right));
        }

        top.Children.Add(new TextBlock { Text = "Auge aus = diese Stimme erscheint nicht im Video (Text bleibt gespeichert). ▶ = reinhören, wer das ist. Eine Person doppelt erkannt? Mit dem Verbinden-Knopf zusammenlegen.", FontSize = 12, Foreground = CardMuted, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        panel.Children.Add(top);

        foreach (var speaker in data.Speakers)
        {
            var id = speaker.Id;
            var count = data.LinesIn(item.Start, item.End).Count(l => l.Speaker == id);
            var hidden = speaker.Hidden;
            var card = new Border { Background = CardGroup, CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 8, 6, 8), Margin = new Thickness(0, 0, 0, 6) };
            var row = new DockPanel();

            // Farbe: Klick öffnet eine kleine Palette
            var dot = new Button { Style = CardStyle<Style>("CcGhost"), Width = 34, Height = 34, Padding = new Thickness(0), ToolTip = "Farbe ändern", Margin = new Thickness(0, 0, 8, 0) };
            dot.Content = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = new SolidColorBrush(CaptionVisuals.ColorOf(speaker.Color)), BorderBrush = Brushes.White, BorderThickness = new Thickness(0) };
            dot.Click += (_, _) => ShowSpeakerColors(dot, id);
            row.Children.Add(Docked(dot, Dock.Left));

            var eye = new Button
            {
                Style = CardStyle<Style>("CcGhost"),
                Width = 36,
                Height = 34,
                Padding = new Thickness(0),
                Foreground = hidden ? CardMuted : Brushes.White,
                ToolTip = hidden ? "Ausgeblendet: Klick = wieder im Video zeigen" : "Im Video zu sehen: Klick = ausblenden",
                Content = new Wpf.Ui.Controls.SymbolIcon { Symbol = hidden ? Wpf.Ui.Controls.SymbolRegular.EyeOff24 : Wpf.Ui.Controls.SymbolRegular.Eye24, FontSize = 18 },
            };
            eye.Click += (_, _) =>
            {
                ChangeCaption(d =>
                {
                    if (d.FindSpeaker(id) is { } s)
                    {
                        s.Hidden = !s.Hidden;
                    }
                }, rememberStyle: false);
                BuildSubtitleCard();
            };
            row.Children.Add(Docked(eye, Dock.Right));

            // ▶ = längste Zeile anhören (wer ist das überhaupt?)
            if (CaptionEditing.LongestLine(data, id, item.Start, item.End) is { } sample)
            {
                var (from, to) = (sample.Start, sample.End);
                var play = new Button
                {
                    Style = CardStyle<Style>("CcGhost"),
                    Width = 34,
                    Height = 34,
                    Padding = new Thickness(0),
                    ToolTip = "Anhören: die längste Zeile dieser Person",
                    Content = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Play24, FontSize = 16 },
                };
                play.Click += (_, _) => PlayCaptionRange(from, to);
                row.Children.Add(Docked(play, Dock.Right));
            }

            // Zusammenlegen: die KI hat dieselbe Stimme als zwei Personen erkannt
            if (data.Speakers.Count > 1)
            {
                var merge = new Button
                {
                    Style = CardStyle<Style>("CcGhost"),
                    Width = 34,
                    Height = 34,
                    Padding = new Thickness(0),
                    ToolTip = "Mit einer anderen Person zusammenlegen (gleiche Stimme doppelt erkannt)",
                    Content = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.ArrowJoin20, FontSize = 16 },
                };
                merge.Click += (_, _) => ShowMergeSpeakers(merge, id);
                row.Children.Add(Docked(merge, Dock.Right));
            }

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Opacity = hidden ? 0.55 : 1 };
            var name = new TextBox { Text = speaker.Name, Style = CardStyle<Style>("CcInline"), FontWeight = FontWeights.SemiBold, FontSize = 14, Padding = new Thickness(4, 2, 4, 2), TextWrapping = TextWrapping.NoWrap, ToolTip = "Name ändern" };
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
                if (IsMySpeaker(speaker, names))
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
            text.Children.Add(name);
            var trackName = track < names.Count ? names[track] : $"Spur {track + 1}";
            var how = IsMySpeaker(speaker, names) ? "dein Mikro" : id.Contains('s') ? "von der KI erkannt" : "eine Person";
            text.Children.Add(new TextBlock
            {
                Text = $"{trackName} · {how} · {count} Zeile{(count == 1 ? "" : "n")}" + (hidden ? " · ausgeblendet" : ""),
                FontSize = 11.5,
                Foreground = CardMuted,
                Margin = new Thickness(5, 0, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            row.Children.Add(text);
            card.Child = row;
            panel.Children.Add(card);
        }
    }

    /// <summary>Liste „Zusammenlegen mit …“: alle Zeilen der Person gehen an die gewählte, die Person verschwindet.</summary>
    private void ShowMergeSpeakers(FrameworkElement target, string id)
    {
        if (SubtitleItem?.Caption is not { } data)
        {
            return;
        }

        var popup = new Popup { PlacementTarget = target, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, VerticalOffset = 4 };
        var list = new StackPanel { MinWidth = 210 };
        var name = data.FindSpeaker(id)?.Name ?? "Person";
        list.Children.Add(new TextBlock { Text = $"„{name}“ zusammenlegen mit …", FontSize = 12, Foreground = CardMuted, Margin = new Thickness(10, 6, 10, 6), TextTrimming = TextTrimming.CharacterEllipsis });
        foreach (var s in data.Speakers.Where(s => s.Id != id))
        {
            var other = s.Id;
            var row = new DockPanel();
            row.Children.Add(Docked(new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(CaptionVisuals.ColorOf(s.Color)), Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center }, Dock.Left));
            row.Children.Add(new TextBlock { Text = s.Name, FontSize = 13, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            var button = new Button { Style = CardStyle<Style>("CcGhost"), HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 0, 10, 0), MinHeight = 32, Content = row };
            button.Click += (_, _) =>
            {
                popup.IsOpen = false;
                ChangeCaption(d => CaptionEditing.MergeSpeakers(d, id, other), rememberStyle: false);
                BuildSubtitleCard();
            };
            list.Children.Add(button);
        }

        popup.Child = new Border { Background = CardPopup, BorderBrush = CardLine, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(4), Child = list };
        popup.IsOpen = true;
    }

    /// <summary>Die Person auf einer Mikro-Spur (nicht per KI getrennt) = du.</summary>
    private static bool IsMySpeaker(CaptionSpeaker speaker, IReadOnlyList<string> names) =>
        speaker.Track < names.Count && CaptionRecognition.IsMicName(names[speaker.Track]) && !speaker.Id.Contains('s');

    /// <summary>Kleine Farb-Palette unter dem Punkt einer Person.</summary>
    private void ShowSpeakerColors(FrameworkElement target, string id)
    {
        var popup = new Popup { PlacementTarget = target, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, VerticalOffset = 4 };
        var wrap = new WrapPanel { Width = 6 * 30 };
        var current = SubtitleItem?.Caption?.FindSpeaker(id)?.Color;
        foreach (var hex in CaptionRecognition.Palette)
        {
            var h = hex;
            var selected = string.Equals(h, current, StringComparison.OrdinalIgnoreCase);
            var swatch = new Button
            {
                Style = CardStyle<Style>("CcGhost"),
                Width = 30,
                Height = 30,
                Padding = new Thickness(0),
                Content = new Border
                {
                    Width = 20,
                    Height = 20,
                    CornerRadius = new CornerRadius(10),
                    Background = new SolidColorBrush(CaptionVisuals.ColorOf(h)),
                    BorderBrush = Brushes.White,
                    BorderThickness = new Thickness(selected ? 2 : 0),
                },
            };
            swatch.Click += (_, _) =>
            {
                popup.IsOpen = false;
                ChangeCaption(d =>
                {
                    if (d.FindSpeaker(id) is { } s)
                    {
                        s.Color = h;
                    }
                }, rememberStyle: false);
                BuildSubtitleCard();
            };
            wrap.Children.Add(swatch);
        }

        popup.Child = new Border { Background = CardPopup, BorderBrush = CardLine, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(6), Child = wrap };
        popup.IsOpen = true;
    }

    // ----- Reiter „Aussehen“ -----

    private static readonly Dictionary<string, string> PresetHighlights = new()
    {
        ["tiktok"] = "#FFD54A",
        ["klassisch"] = "#FFFFFF",
        ["gaming"] = "#7DF9FF",
        ["comic"] = "#FFD54A",
        ["meme"] = "#FFFFFF",
        ["minimal"] = "#A5E36B",
    };

    private void BuildCaptionStyleTab(CaptionData data)
    {
        var panel = SubtitleCardPanel;

        // Vorlagen
        panel.Children.Add(SectionLabel("Vorlagen", null, top: 0));
        var presets = new UniformGrid { Columns = 3 };
        foreach (var preset in CaptionPresets.All)
        {
            var pr = preset;
            var sample = new TextBlock
            {
                FontFamily = CaptionVisuals.FamilyOf(pr.Font),
                FontSize = Math.Clamp(17 * CaptionVisuals.ScaleOf(pr.Font), 11, 22),
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                Effect = pr.Outline > 0 ? new System.Windows.Media.Effects.DropShadowEffect { ShadowDepth = 0, BlurRadius = 3, Color = Colors.Black, Opacity = 1 } : null,
            };
            sample.Inlines.Add(new System.Windows.Documents.Run(pr.Caps ? "LET'S " : "Let's "));
            sample.Inlines.Add(new System.Windows.Documents.Run(pr.Caps ? "GO" : "go") { Foreground = new SolidColorBrush(CaptionVisuals.ColorOf(PresetHighlights.GetValueOrDefault(pr.Id, "#FFFFFF"))) });
            FrameworkElement shown = pr.Box ? new Border { Background = new SolidColorBrush(Color.FromArgb(0xB4, 0, 0, 0)), CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 0, 4, 0), Child = sample, HorizontalAlignment = HorizontalAlignment.Center } : sample;
            var tile = new ToggleButton
            {
                Style = CardStyle<Style>("CcTile"),
                IsChecked = data.Preset == pr.Id,
                Height = 58,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(4),
                ToolTip = $"Vorlage „{pr.Name}“",
                Content = new StackPanel { Children = { shown, new TextBlock { Text = pr.Name, FontSize = 11, Foreground = CardMuted, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) } } },
            };
            tile.Click += (_, _) =>
            {
                ChangeCaption(d => pr.ApplyTo(d));
                BuildSubtitleCard();
            };
            presets.Children.Add(tile);
        }

        panel.Children.Add(presets);

        // Schrift: Kategorien als Chips (seitlich scrollbar), darunter Kacheln in einem eigenen Bereich
        panel.Children.Add(SectionLabel("Schrift", CaptionVisuals.NameOf(data.Font)));
        var categories = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var customIds = App.Settings.CaptionCustomFonts.Where(f => CaptionFonts.IsCustom(f)).ToList();
        foreach (var category in CaptionFonts.Categories.Concat(customIds.Count > 0 ? new[] { "Eigene" } : Array.Empty<string>()))
        {
            var c = category;
            var chip = new ToggleButton { Style = CardStyle<Style>("CcPill"), Content = category, IsChecked = _fontCategory == category };
            chip.Click += (_, _) =>
            {
                _fontCategory = c;
                BuildSubtitleCard();
            };
            categories.Children.Add(chip);
        }

        var chipScroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = categories, Focusable = false, Tag = "chips" };
        chipScroll.PreviewMouseWheel += (_, e) =>
        {
            chipScroll.ScrollToHorizontalOffset(chipScroll.HorizontalOffset - e.Delta / 2.0);
            e.Handled = true;
        };
        chipScroll.Loaded += (_, _) => chipScroll.ScrollToHorizontalOffset(_fontChipScroll);
        chipScroll.ScrollChanged += (_, _) => _fontChipScroll = chipScroll.HorizontalOffset;
        panel.Children.Add(chipScroll);

        var fonts = new UniformGrid { Columns = 3 };
        IEnumerable<(string Id, string Name)> list = _fontCategory == "Eigene"
            ? customIds.Select(id => (id, CaptionVisuals.NameOf(id)))
            : CaptionFonts.InCategory(_fontCategory).Select(f => (f.Id, f.Name)).Concat(_fontCategory == "Alle" ? customIds.Select(id => (id, CaptionVisuals.NameOf(id))) : Enumerable.Empty<(string, string)>());
        foreach (var (fontId, fontName) in list)
        {
            var f = fontId;
            var tile = new ToggleButton
            {
                Style = CardStyle<Style>("CcTile"),
                IsChecked = data.Font == fontId,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(4, 4, 4, 3),
                Height = 56,
                ToolTip = fontName,
                Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock
                        {
                            Text = data.Caps ? "CLUTCH!" : "Clutch!",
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
                ChangeCaption(d =>
                {
                    d.Font = f;
                    d.Preset = null;
                });
                BuildSubtitleCard();
            };
            fonts.Children.Add(tile);
        }

        var fontScroll = new ScrollViewer { MaxHeight = 3 * 62, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = fonts, Focusable = false };
        fontScroll.Loaded += (_, _) => fontScroll.ScrollToVerticalOffset(_fontGridScroll);
        fontScroll.ScrollChanged += (_, _) => _fontGridScroll = fontScroll.VerticalOffset;
        panel.Children.Add(fontScroll);
        var addFont = new Button { Style = CardStyle<Style>("CcGhost"), Content = "+ Eigene Schrift (.ttf/.otf)", FontSize = 12.5, Height = 30, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 2, 0, 0) };
        addFont.Click += (_, _) => ImportCaptionFont();
        panel.Children.Add(addFont);

        // Anzeige
        panel.Children.Add(SectionLabel("Anzeige", null));
        var modes = new[] { CaptionMode.Word, CaptionMode.Line, CaptionMode.Color };
        panel.Children.Add(SegmentGroup(new[]
        {
            ("Wort für Wort", data.Mode == CaptionMode.Word, "Wörter erscheinen nacheinander, das aktuelle leuchtet"),
            ("Ganze Zeile", data.Mode == CaptionMode.Line, "Ganze Zeile auf einmal"),
            ("Wort leuchtet", data.Mode == CaptionMode.Color, "Ganze Zeile, das gerade gesprochene Wort leuchtet"),
        }, small: false, index =>
        {
            ChangeCaption(d =>
            {
                d.Mode = modes[index];
                d.Preset = null;
            });
            BuildSubtitleCard();
        }));
        panel.Children.Add(Hint(data.Mode switch
        {
            CaptionMode.Line => "Die ganze Zeile erscheint auf einmal, ohne Leuchten.",
            CaptionMode.Color => "Die ganze Zeile steht da, das gesprochene Wort leuchtet in der Farbe der Person.",
            _ => "Die Wörter kommen nacheinander, das aktuelle leuchtet in der Farbe der Person.",
        }));

        // Animation
        panel.Children.Add(SectionLabel("Animation", null));
        var anims = new[] { CaptionAnim.Pop, CaptionAnim.Slide, CaptionAnim.None };
        panel.Children.Add(SegmentGroup(new[]
        {
            ("Pop", data.Anim == CaptionAnim.Pop, "Wörter ploppen weich rein"),
            ("Gleiten", data.Anim == CaptionAnim.Slide, "Wörter gleiten von unten rein"),
            ("Keine", data.Anim == CaptionAnim.None, "Sofort, ohne Bewegung"),
        }, small: false, index =>
        {
            ChangeCaption(d =>
            {
                d.Anim = anims[index];
                d.Preset = null;
            });
            BuildSubtitleCard();
        }));

        // Position
        panel.Children.Add(SectionLabel("Position", "oder im Video ziehen"));
        var positions = new[] { 0.12, 0.5, 0.84 };
        panel.Children.Add(SegmentGroup(new[]
        {
            ("Oben", Math.Abs(data.PosY - 0.12) < 0.02, (string?)null),
            ("Mitte", Math.Abs(data.PosY - 0.5) < 0.02, null),
            ("Unten", Math.Abs(data.PosY - 0.84) < 0.02, null),
        }, small: false, index =>
        {
            ChangeCaption(d => d.PosY = positions[index]);
            BuildSubtitleCard();
        }));

        // Größe, Umriss
        panel.Children.Add(SectionLabel("Größe", null));
        AddCaptionSlider("Schrift", CaptionData.MinSize, CaptionData.MaxSize, data.Size, v => $"{v:0}", (d, v) =>
        {
            d.Size = Math.Round(v);
            d.Preset = null;
        });
        AddCaptionSlider("Umriss", 0, CaptionData.MaxOutline, data.Outline, v => $"{v:0.0}".Replace('.', ','), (d, v) =>
        {
            d.Outline = Math.Round(v, 1);
            d.Preset = null;
        });

        // Farbe
        panel.Children.Add(SectionLabel("Textfarbe", null));
        var colors = new WrapPanel();
        foreach (var hex in CaptionTextColors)
        {
            var h = hex;
            var selected = string.Equals(data.Color, hex, StringComparison.OrdinalIgnoreCase);
            var swatch = new Button
            {
                Style = CardStyle<Style>("CcGhost"),
                Width = 34,
                Height = 34,
                Padding = new Thickness(0),
                Margin = new Thickness(0, 0, 4, 0),
                ToolTip = hex,
                Content = new Border
                {
                    Width = 24,
                    Height = 24,
                    CornerRadius = new CornerRadius(12),
                    Background = new SolidColorBrush(CaptionVisuals.ColorOf(hex)),
                    BorderBrush = selected ? AccentBrush : CardLine,
                    BorderThickness = new Thickness(selected ? 2.5 : 1),
                },
            };
            swatch.Click += (_, _) =>
            {
                ChangeCaption(d =>
                {
                    d.Color = h;
                    d.Preset = null;
                });
                BuildSubtitleCard();
            };
            colors.Children.Add(swatch);
        }

        panel.Children.Add(colors);

        // Extras als Liste mit Schaltern
        panel.Children.Add(SectionLabel("Extras", null));
        var extras = new StackPanel();
        var first = true;
        foreach (var (label, note, value, apply) in new (string, string, bool, Action<CaptionData, bool>)[]
        {
            ("Kasten dahinter", "Dunkler Kasten, besser lesbar", data.Box, (d, v) => d.Box = v),
            ("Namen davor", "„Kev: …“ vor jeder Zeile", data.Names, (d, v) => d.Names = v),
            ("GROSSBUCHSTABEN", "Alles groß schreiben", data.Caps, (d, v) => d.Caps = v),
        })
        {
            if (!first)
            {
                extras.Children.Add(new Border { Height = 1, Background = CardDivider });
            }

            first = false;
            var row = new DockPanel { Margin = new Thickness(12, 7, 10, 7) };
            var toggle = new Wpf.Ui.Controls.ToggleSwitch { IsChecked = value, Focusable = false, VerticalAlignment = VerticalAlignment.Center };
            toggle.Click += (_, _) =>
            {
                ChangeCaption(d =>
                {
                    apply(d, toggle.IsChecked == true);
                    if (label != "Namen davor")
                    {
                        d.Preset = null;
                    }
                });
                BuildSubtitleCard();
            };
            row.Children.Add(Docked(toggle, Dock.Right));
            row.Children.Add(new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = label, FontSize = 13.5 },
                    new TextBlock { Text = note, FontSize = 11.5, Foreground = CardMuted },
                },
            });
            extras.Children.Add(row);
        }

        panel.Children.Add(Group(extras));
    }

    private double _fontChipScroll;
    private double _fontGridScroll;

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
        ChangeCaption(d =>
        {
            d.Font = id;
            d.Preset = null;
        });
        BuildSubtitleCard();
    }

    private void AddCaptionSlider(string label, double min, double max, double value, Func<double, string> format, Action<CaptionData, double> apply)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var name = new TextBlock { Text = label, Width = 64, VerticalAlignment = VerticalAlignment.Center, Foreground = CardSoft };
        var shown = new TextBlock { Text = format(value), Width = 36, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Foreground = CardMuted };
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

    private static readonly Brush CardSoft = Freeze(new SolidColorBrush(Color.FromRgb(0xC9, 0xC7, 0xD6)));
    private static readonly Brush CardGroup = Freeze(new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1D)));
    private static readonly Brush CardGroupLine = Freeze(new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x32)));
    private static readonly Brush CardDivider = Freeze(new SolidColorBrush(Color.FromRgb(0x24, 0x24, 0x2B)));
    private static readonly Brush CardPopup = Freeze(new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x29)));
    private static readonly Brush CardLabel = Freeze(new SolidColorBrush(Color.FromRgb(0x8D, 0x8B, 0x9C)));

    private Brush AccentBrush => TryFindResource("AccentFillColorDefaultBrush") as Brush ?? Lilac;

    private T CardStyle<T>(string key) where T : class => (T)SubtitleCard.FindResource(key);

    /// <summary>Kleine Überschrift in Großbuchstaben, rechts optional ein Hinweis.</summary>
    private static FrameworkElement SectionLabel(string text, string? right, double top = 18)
    {
        var row = new DockPanel { Margin = new Thickness(0, top, 0, 8) };
        if (right != null)
        {
            row.Children.Add(Docked(new TextBlock { Text = right, FontSize = 12, Foreground = CardLabel, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 200 }, Dock.Right));
        }

        row.Children.Add(new TextBlock
        {
            Text = text.ToUpper(System.Globalization.CultureInfo.CurrentCulture),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = CardLabel,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return row;
    }

    private static TextBlock Hint(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = CardMuted,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 8, 0, 0),
    };

    private static FrameworkElement Warn(string text) => new Border
    {
        Background = Freeze(new SolidColorBrush(Color.FromArgb(0x16, 0xFF, 0xB4, 0x5A))),
        CornerRadius = new CornerRadius(9),
        Padding = new Thickness(10, 8, 10, 8),
        Margin = new Thickness(0, 8, 0, 0),
        Child = new TextBlock { Text = "⚠  " + text, FontSize = 12.5, Foreground = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xCF, 0x8A))), TextWrapping = TextWrapping.Wrap },
    };

    private static FrameworkElement Empty(string text) => new Border
    {
        Background = CardGroup,
        CornerRadius = new CornerRadius(12),
        Padding = new Thickness(16, 22, 16, 22),
        Child = new TextBlock { Text = text, Foreground = CardMuted, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center },
    };

    /// <summary>Liste in einem dunklen, abgerundeten Kasten.</summary>
    private static Border Group(UIElement content) => new()
    {
        Background = CardGroup,
        BorderBrush = CardGroupLine,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12),
        Child = content,
    };

    private static T Docked<T>(T element, Dock dock) where T : UIElement
    {
        DockPanel.SetDock(element, dock);
        return element;
    }

    private ToggleButton Segment(string text, bool on, string? tip = null) => new()
    {
        Style = CardStyle<Style>("CcSeg"),
        Content = text,
        IsChecked = on,
        ToolTip = tip,
    };

    /// <summary>Umschalter mit mehreren Teilen in einem dunklen Rahmen (genau einer gewählt).</summary>
    private Border SegmentGroup(IReadOnlyList<(string Text, bool On, string? Tip)> parts, bool small, Action<int> pick)
    {
        var grid = new UniformGrid { Columns = parts.Count, Rows = 1 };
        for (var i = 0; i < parts.Count; i++)
        {
            var index = i;
            var seg = Segment(parts[i].Text, parts[i].On, parts[i].Tip);
            if (small)
            {
                seg.MinHeight = 26;
                seg.FontSize = 12;
                seg.Padding = new Thickness(9, 0, 9, 0);
            }

            seg.Click += (_, _) =>
            {
                if (!parts[index].On)
                {
                    pick(index);
                }
                else
                {
                    seg.IsChecked = true;
                }
            };
            grid.Children.Add(seg);
        }

        return new Border { Background = CardGroup, BorderBrush = CardGroupLine, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(2), Child = grid };
    }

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
