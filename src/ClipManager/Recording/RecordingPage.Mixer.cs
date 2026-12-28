using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ClipManager.Core.Recording;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace ClipManager.Recording;

// Reiter „Ton“: Mixer mit Pegeln, Filter, Tonquellen, Spuren
public partial class RecordingPage
{
    private static readonly SolidColorBrush RedSoft = new(Color.FromArgb(0x4D, 0xFF, 0x6B, 0x6B)), Red = new(Color.FromRgb(0xFF, 0x6B, 0x6B));
    private readonly Dictionary<string, Strip> _strips = [];
    private RecordingSource? _source;
    private RecordingFilter? _filter;
    private const double AddWidth = 92;
    private volatile IReadOnlyDictionary<string, double[]>? _levels;
    private int _levelsPending;

    private sealed record Strip(Border Frame, MeterFader Fader, TextBlock Text);

    private void ShowMixer()
    {
        _strips.Clear();
        MixerPanel.Children.Clear();
        if (_source is null || !Config.Sources.Contains(_source))
        {
            _source = Config.Sources.FirstOrDefault();
            _filter = _source?.Filters.FirstOrDefault();
        }

        foreach (var source in Config.Sources)
        {
            MixerPanel.Children.Add(NewStrip(source));
        }

        MixerPanel.Children.Add(NewSourceButton());
        FitStrips();
        MarkSelected();
        ShowSource();
    }

    private void Mixer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
        {
            FitStrips();
        }
    }

    /// <summary>Am liebsten alles in einer Reihe. Passt das nicht, geht es darunter weiter, seitlich scrollen muss niemand.</summary>
    private void FitStrips()
    {
        var space = MixerPanel.ActualWidth;
        if (space <= 0 || _strips.Count == 0)
        {
            return;
        }

        const double Smallest = 118, Gap = 10;
        var width = Math.Floor((space - AddWidth - Gap) / _strips.Count) - Gap;
        if (width < Smallest)
        {
            width = Math.Floor(space / Math.Max(1, Math.Floor(space / (Smallest + Gap)))) - Gap;
        }

        foreach (var strip in _strips.Values)
        {
            strip.Frame.Width = Math.Min(width, 260);
        }
    }

    private Border NewStrip(RecordingSource source)
    {
        var panel = new StackPanel();
        var frame = new Border
        {
            Width = 150, Margin = new Thickness(0, 0, 10, 10), Padding = new Thickness(10, 8, 10, 9), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1.5),
            Background = new SolidColorBrush(Color.FromArgb(0x5C, 0, 0, 0)), Child = panel, Cursor = Cursors.Hand,
        };
        frame.MouseLeftButtonDown += (_, _) => Select(source, null);

        var name = new TextBlock { Text = source.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = Explain(source) };
        name.SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");
        var text = new TextBlock { FontSize = 13, Margin = new Thickness(0, 1, 0, 4) };
        text.SetResourceReference(ForegroundProperty, "TextFillColorSecondaryBrush");
        var fader = new MeterFader { Value = source.Decibel, Muted = source.Muted };
        System.Windows.Automation.AutomationProperties.SetName(fader, Tr("Lautstärke ", "Volume ") + source.Name);
        fader.PreviewMouseLeftButtonDown += (_, _) => Select(source, null);
        fader.Moved += db =>
        {
            source.Decibel = db;
            text.Text = Decibel(db);
            SendVolume(source);
            if (_source == source)
            {
                ShowSourceRows();
            }
        };
        text.Text = Decibel(source.Decibel);

        var tracks = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = Math.Max(6, Config.Audio.Tracks.Count), Margin = new Thickness(-1, 6, -1, 0) };
        for (var i = 0; i < Config.Audio.Tracks.Count; i++)
        {
            tracks.Children.Add(TrackButton(source, i));
        }

        var mute = new Button { Width = 38, Height = 32, Padding = new Thickness(0) };
        void ShowMute()
        {
            mute.Icon = new SymbolIcon(source.Muted ? SymbolRegular.SpeakerMute24 : SymbolRegular.Speaker224) { FontSize = 17 };
            mute.ToolTip = source.Muted ? Tr("Ist stumm. Klick = wieder einschalten", "Is muted. Click = turn back on") : Tr("Stumm schalten", "Mute");
            System.Windows.Automation.AutomationProperties.SetName(mute, Tr($"{source.Name} {(source.Muted ? "wieder einschalten" : "stumm schalten")}",
                $"{(source.Muted ? "Unmute" : "Mute")} {source.Name}"));
            if (source.Muted)
            {
                (mute.Background, mute.BorderBrush) = (RedSoft, Red);
            }
            else
            {
                mute.ClearValue(BackgroundProperty);
                mute.ClearValue(BorderBrushProperty);
            }

            fader.Muted = source.Muted;
        }

        mute.Click += (_, _) =>
        {
            source.Muted = !source.Muted;
            ShowMute();
            SendVolume(source);
        };
        ShowMute();

        var on = source.Filters.Count(f => f.Enabled);
        var filters = new Button
        {
            Content = source.Filters.Count > 0 ? Tr($"Filter {source.Filters.Count}", $"Filters {source.Filters.Count}") : "Filter", HorizontalAlignment = HorizontalAlignment.Stretch, Height = 32, Padding = new Thickness(2, 0, 2, 0), FontSize = 13,
            ToolTip = source.Filters.Count == 0 ? Tr("Filter dazunehmen, zum Beispiel gegen Rauschen oder als Limiter",
                "Add a filter, for example against noise or as a limiter") : string.Join("\n", source.Filters.Select(f => f.Name + (f.Enabled ? "" : Tr(" (aus)",
                " (off)")))),
        };
        if (on > 0)
        {
            filters.SetResourceReference(BackgroundProperty, "AccentSoftBrush");
            filters.SetResourceReference(BorderBrushProperty, "AccentFillColorDefaultBrush");
        }

        filters.Click += (_, _) => OpenFilters(source, filters);
        var buttons = new Grid { Margin = new Thickness(0, 7, 0, 0) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(filters, 2);
        buttons.Children.Add(mute);
        buttons.Children.Add(filters);

        foreach (var child in new UIElement[] { name, text, fader, tracks, buttons })
        {
            panel.Children.Add(child);
        }

        _strips[source.Key] = new Strip(frame, fader, text);
        return frame;
    }

    private System.Windows.Controls.Button TrackButton(RecordingSource source, int track)
    {
        var button = new System.Windows.Controls.Button
        {
            Content = (track + 1).ToString(), Height = 24, Margin = new Thickness(1), Padding = new Thickness(0), FontSize = 12, Cursor = Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, MinWidth = 0,
        };
        void Look()
        {
            var on = source.IsOn(track);
            button.SetResourceReference(BackgroundProperty, on ? "AccentButtonBackground" : "GlassBrush");
            button.SetResourceReference(ForegroundProperty, on ? "AccentButtonForeground" : "TextFillColorSecondaryBrush");
            button.FontWeight = on ? FontWeights.Bold : FontWeights.Normal;
            var name = Config.Audio.Tracks[track].Name;
            button.ToolTip = Tr($"Spur {track + 1}{(name.Length > 0 ? $" „{name}“" : "")}: {(on ? "ist drauf" : "ist nicht drauf")}",
                $"Track {track + 1}{(name.Length > 0 ? $" “{name}”" : "")}: {(on ? "included" : "not included")}");
            System.Windows.Automation.AutomationProperties.SetName(button, button.ToolTip.ToString());
        }

        button.Click += (_, _) =>
        {
            source.SetTrack(track, !source.IsOn(track));
            Look();
            OwnRecorder.Save();
            _tracks.Refresh();
        };
        Look();
        return button;
    }

    private Button NewSourceButton()
    {
        var button = new Button
        {
            Width = AddWidth, MinHeight = 90, Margin = new Thickness(0, 0, 10, 10), VerticalAlignment = VerticalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
            ToolTip = Tr("Mikro, PC-Ton oder ein Programm dazunehmen", "Add a mic, PC audio or a program"),
        };
        button.Content = new TextBlock { Text = Tr("+\nTonquelle", "+\nAudio source"), TextAlignment = TextAlignment.Center };
        button.Click += async (_, _) => await AddSourceMenuAsync(button);
        return button;
    }

    private static string Explain(RecordingSource source) => source.ObsId switch
    {
        RecordingSourceKind.Game => Tr("Der Ton von dem Spiel, das gerade aufgenommen wird", "The audio of the game being recorded"),
        RecordingSourceKind.Program => Tr($"Der Ton von {source.Program}", $"The audio of {source.Program}"),
        RecordingSourceKind.Speakers => Tr("Alles, was aus diesen Boxen oder Kopfhörern kommt",
            "Everything that comes out of these speakers or headphones"),
        _ => source.Name,
    };

    private static string Decibel(double db) => db <= -60 ? "−∞ dB" : string.Create(Translation.Culture, $"{db:0.0} dB").Replace("-", "−");

    private void SendVolume(RecordingSource source)
    {
        _ = OwnRecorder.Link?.SendAsync("volume", new JsonObject { ["key"] = source.Key, ["volume"] = source.Volume, ["muted"] = source.Muted });
        OwnRecorder.Save();
    }

    /// <summary>Kommt 30 mal pro Sekunde aus einem Hintergrund-Thread. Ist die Oberfläche beschäftigt, zählt nur das neueste.</summary>
    private void OnLevels(IReadOnlyDictionary<string, double[]> levels)
    {
        _levels = levels;
        if (Interlocked.Exchange(ref _levelsPending, 1) == 1)
        {
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            _levelsPending = 0;
            if (_levels is not { } now)
            {
                return;
            }

            foreach (var (key, strip) in _strips)
            {
                var v = now.GetValueOrDefault(key);
                strip.Fader.Show(v?[0] ?? -100, v?[1] ?? -100);
            }
        });
    }

    // ---------- Gewählte Quelle ----------

    private void Select(RecordingSource source, RecordingFilter? filter)
    {
        if (_source == source && filter is null)
        {
            return;
        }

        (_source, _filter) = (source, filter ?? source.Filters.FirstOrDefault());
        MarkSelected();
        ShowSource();
        _ = ShowFormsAsync();
    }

    /// <summary>
    /// „Filter“ im Mixer: Gibt es noch keinen, geht gleich die Auswahl auf. Sonst leuchtet rechts kurz die Stelle auf, an der sie stehen.
    /// </summary>
    private void OpenFilters(RecordingSource source, FrameworkElement button)
    {
        Select(source, source.Filters.FirstOrDefault());
        if (source.Filters.Count == 0 && _catalog is not null)
        {
            AddFilterMenu(button);
            return;
        }

        FilterFrame.BringIntoView();
        var accent = ((TryFindResource("AccentFillColorDefaultBrush") as SolidColorBrush) ?? Brushes.Orange).Color;
        var edge = new SolidColorBrush(accent);
        FilterFrame.BorderBrush = edge;
        edge.BeginAnimation(SolidColorBrush.ColorProperty, new System.Windows.Media.Animation.ColorAnimation(Color.FromArgb(0x17, 255, 255, 255), TimeSpan.FromSeconds(1.4)) { BeginTime = TimeSpan.FromSeconds(0.4) });
    }

    private void MarkSelected()
    {
        foreach (var (key, strip) in _strips)
        {
            strip.Frame.SetResourceReference(Border.BorderBrushProperty, key == _source?.Key ? "AccentFillColorDefaultBrush" : "GlassEdgeBrush");
        }
    }

    private void ShowSource()
    {
        SourceDetail.Visibility = _source is null ? Visibility.Collapsed : Visibility.Visible;
        if (_source is null)
        {
            return;
        }

        SourceTitle.Text = _source.Name;
        SourceHint.Text = _source.ObsId switch
        {
            RecordingSourceKind.Game => Tr("Der Ton von dem Spiel, das gerade läuft. Welches das ist, findet Clippy selbst heraus.",
                "The audio of the game that's currently running. Clippy finds out by itself which one that is."),
            RecordingSourceKind.Microphone => Tr("Mikro oder Eingang", "Mic or input"),
            RecordingSourceKind.Speakers => Tr("Alles, was aus den Boxen oder Kopfhörern kommt",
                "Everything that comes out of the speakers or headphones"),
            _ => Explain(_source),
        };
        ShowFilters();
        ShowSourceRows();
    }

    private void ShowFilters()
    {
        FilterPanel.Children.Clear();
        var source = _source!;
        foreach (var filter in source.Filters)
        {
            var row = new DockPanel { LastChildFill = true };
            var frame = new Border { Margin = new Thickness(0, 0, 0, 6), Padding = new Thickness(9, 4, 4, 4), CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1.5), Child = row, Cursor = Cursors.Hand };
            frame.SetResourceReference(Border.BackgroundProperty, filter == _filter ? "AccentSoftBrush" : "GlassDarkBrush");
            frame.SetResourceReference(Border.BorderBrushProperty, filter == _filter ? "AccentFillColorDefaultBrush" : "GlassEdgeBrush");
            frame.MouseLeftButtonDown += (_, _) => SelectFilter(filter);

            var on = new ToggleSwitch { IsChecked = filter.Enabled, VerticalAlignment = VerticalAlignment.Center, ToolTip = Tr("Filter an oder aus",
                "Filter on or off") };
            System.Windows.Automation.AutomationProperties.SetName(on, filter.Name);
            on.Click += (_, _) =>
            {
                filter.Enabled = on.IsChecked == true;
                OwnRecorder.Save();
                RefreshStrip(source);
            };
            var remove = Small(SymbolRegular.Dismiss24, Tr("Filter entfernen", "Remove filter"), () =>
            {
                source.Filters.Remove(filter);
                FiltersChanged(source.Filters.FirstOrDefault());
            });
            var up = Small(SymbolRegular.ChevronUp24, Tr("Weiter nach oben", "Move up"), () =>
            {
                var at = source.Filters.IndexOf(filter);
                source.Filters.RemoveAt(at);
                source.Filters.Insert(at - 1, filter);
                FiltersChanged(filter);
            });
            up.IsEnabled = source.Filters[0] != filter;
            var name = new TextBlock { Text = filter.Name, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = filter.Name };
            name.SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");
            DockPanel.SetDock(on, Dock.Left);
            DockPanel.SetDock(remove, Dock.Right);
            DockPanel.SetDock(up, Dock.Right);
            foreach (var child in new UIElement[] { on, remove, up, name })
            {
                row.Children.Add(child);
            }

            FilterPanel.Children.Add(frame);
        }

        if (source.Filters.Count == 0)
        {
            FilterPanel.Children.Add(Dim(Tr("Noch keiner. Filter machen den Ton besser, zum Beispiel Rauschen weg oder nie zu laut (Limiter).",
                "None yet. Filters improve the sound, for example removing noise or never getting too loud (limiter).")));
        }

        AddFilterButton.IsEnabled = _catalog is not null;
        FilterDetail.Visibility = _filter is null ? Visibility.Collapsed : Visibility.Visible;
        FilterName.Text = _filter?.Name ?? "";
        VstHint.Visibility = _filter?.Id == "vst_filter" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SelectFilter(RecordingFilter filter)
    {
        if (_filter != filter)
        {
            _filter = filter;
            ShowFilters();
            _ = ShowFormsAsync();
        }
    }

    private void FiltersChanged(RecordingFilter? selected)
    {
        _filter = selected;
        OwnRecorder.Save();
        ShowFilters();
        RefreshStrip(_source!);
        _ = ShowFormsAsync();
    }

    /// <summary>Streifen einer Quelle neu bauen (Name, Zahl der Filter).</summary>
    private void RefreshStrip(RecordingSource source)
    {
        var at = Config.Sources.IndexOf(source);
        if (at >= 0 && at < MixerPanel.Children.Count - 1)
        {
            MixerPanel.Children.RemoveAt(at);
            MixerPanel.Children.Insert(at, NewStrip(source));
            FitStrips();
            MarkSelected();
        }
    }

    private void AddFilter_Click(object sender, RoutedEventArgs e) => AddFilterMenu(AddFilterButton);

    private void AddFilterMenu(FrameworkElement at)
    {
        var menu = new ContextMenu { PlacementTarget = at, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var type in (_catalog?["filters"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            var (id, name) = (ObsValue.Text(type["id"]) ?? "", ObsValue.Text(type["name"]) ?? "");
            Item(menu, name, () =>
            {
                var free = name;
                for (var i = 2; _source!.Filters.Exists(f => f.Name == free); i++)
                {
                    free = $"{name} {i}";
                }

                var filter = new RecordingFilter { Name = free, Id = id };
                _source.Filters.Add(filter);
                FiltersChanged(filter);
            });
        }

        menu.IsOpen = true;
    }

    private RecordingSource? _rowsOf;

    private void ShowSourceRows()
    {
        var source = _source!;
        if ((SourceRows.IsKeyboardFocusWithin || MoreRows.IsKeyboardFocusWithin) && _rowsOf == source)
        {
            return; // Gerade hier getippt, die Felder stimmen schon
        }

        _rowsOf = source;
        SourceRows.Children.Clear();
        MoreRows.Children.Clear();
        var name = new Wpf.Ui.Controls.TextBox { Text = source.Name, MaxLength = 40, ClearButtonEnabled = false };
        name.LostKeyboardFocus += (_, _) => Rename(source, name);
        name.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Rename(source, name);
            }
        };
        SourceRows.Children.Add(ObsForm.Row("Name", name));
        MoreRows.Children.Add(ObsForm.Row(Tr("Lautstärke", "Volume"), Number(-60, 26, 1, "dB", Math.Max(-60, source.Decibel), v =>
        {
            source.Decibel = v <= -60 ? double.NegativeInfinity : v;
            var strip = _strips[source.Key];
            strip.Fader.Value = source.Decibel;
            strip.Text.Text = Decibel(source.Decibel);
            SendVolume(source);
        })));
        MoreRows.Children.Add(ObsForm.Row(Tr("Verzögerung", "Delay"), Number(-950, 20000, 0, "ms", source.Sync, v =>
        {
            source.Sync = (int)v;
            OwnRecorder.Save();
        })));

        var balance = new Slider { Minimum = 0, Maximum = 100, Value = source.Balance * 100, TickFrequency = 50, IsSnapToTickEnabled = false, ToolTip = Tr("Links und rechts, Doppelklick = Mitte",
            "Left and right, double-click = center") };
        System.Windows.Automation.AutomationProperties.SetName(balance, "Balance");
        balance.ValueChanged += (_, e) =>
        {
            source.Balance = Math.Abs(e.NewValue - 50) < 3 ? 0.5 : e.NewValue / 100;
            OwnRecorder.Save();
        };
        balance.MouseDoubleClick += (_, _) => balance.Value = 50;
        MoreRows.Children.Add(ObsForm.Row("Balance", balance));

        var mono = new ToggleSwitch { IsChecked = source.Mono, Content = Tr("Auf Mono mischen", "Mix down to mono"), Margin = new Thickness(0, 6, 0, 6) };
        mono.Click += (_, _) =>
        {
            source.Mono = mono.IsChecked == true;
            OwnRecorder.Save();
        };
        MoreRows.Children.Add(mono);
    }

    private void Rename(RecordingSource source, System.Windows.Controls.TextBox box)
    {
        var wanted = box.Text.Trim();
        if (wanted.Length == 0 || wanted == source.Name)
        {
            box.Text = source.Name;
            return;
        }

        source.Name = "";
        source.Name = box.Text = Config.FreeName(wanted);
        SourceTitle.Text = source.Name;
        OwnRecorder.Save();
        RefreshStrip(source);
        _tracks.Refresh();
    }

    private void More_Expanded(object sender, RoutedEventArgs e) => _ = ShowFormsAsync();

    private async Task ShowSourceFormsAsync()
    {
        if (_source is null)
        {
            return;
        }

        AddFilterButton.IsEnabled = _catalog is not null;
        if (_source.ObsId == RecordingSourceKind.Game)
        {
            SourceForm.Clear();
            MoreForm.Clear();
        }
        else
        {
            await SourceForm.ShowAsync("input", _source.ObsId, _source.Settings);
            if (MoreExpander.IsExpanded && _source is { } source)
            {
                await MoreForm.ShowAsync("input", source.ObsId, source.Settings);
            }
        }

        if (_filter is null)
        {
            FilterForm.Clear();
        }
        else
        {
            await FilterForm.ShowAsync("filter", _filter.Id, _filter.Settings);
        }
    }

    // ---------- Tonquelle dazu oder weg ----------

    private async Task AddSourceMenuAsync(Button button)
    {
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        if (Config.Sources.All(s => s.ObsId != RecordingSourceKind.Game))
        {
            Item(menu, Tr("Das Spiel", "The game"), () => AddSource(Tr("Spiel", "Game"), RecordingSourceKind.Game, []));
        }

        Item(menu, Tr("Mikro oder Eingang", "Mic or input"), () => AddSource(Tr("Mikro", "Mic"), RecordingSourceKind.Microphone, new JsonObject { ["device_id"] = "default" }));
        Item(menu, Tr("PC-Ton (Boxen oder Kopfhörer)", "PC audio (speakers or headphones)"), () => AddSource(Tr("PC-Ton", "PC audio"), RecordingSourceKind.Speakers, new JsonObject { ["device_id"] = "default" }));
        menu.Items.Add(new Separator());
        var programs = await ProgramsAsync();
        menu.Items.Add(new System.Windows.Controls.MenuItem { Header = programs.Count > 0 ? Tr("Ein Programm, das gerade läuft:",
            "A program that's currently running:") : Tr("Programme erscheinen hier, sobald die Aufnahme läuft",
            "Programs appear here as soon as the recording is running"), IsEnabled = false });
        foreach (var program in programs)
        {
            Item(menu, $"{program.Name} ({program.Exe})", () => AddSource(program.Name, RecordingSourceKind.Program, RecordingPresets.Program(new(program.Name, program.Exe, program.Class))));
        }

        menu.IsOpen = true;
    }

    private sealed record Program(string Name, string Exe, string Class);

    /// <summary>Programme mit Fenster, jedes einmal. Kommt von derselben Liste, die auch OBS zeigt.</summary>
    private async Task<List<Program>> ProgramsAsync()
    {
        var answer = OwnRecorder.Link is { } link
            ? await link.AskAsync("page", new JsonObject { ["kind"] = "input", ["id"] = RecordingSourceKind.Program, ["settings"] = new JsonObject() }) : null;
        var windows = (answer?["data"]?["properties"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(p => ObsValue.Text(p["name"]) == "window");
        return ((windows?["items"] as JsonArray)?.OfType<JsonObject>() ?? [])
            .Select(i => ObsWindow.Parse(ObsValue.Text(i["value"])))
            .Where(w => w.Exe.Length > 0 && !w.Exe.StartsWith("ClipManager", StringComparison.OrdinalIgnoreCase) && !w.Exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase))
            .DistinctBy(w => w.Exe.ToUpperInvariant()).Select(w => new Program(NiceName(w.Exe), w.Exe, w.Class)).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static string NiceName(string exe)
    {
        var known = Core.Obs.ObsSetupPlan.KnownBrowsers.FirstOrDefault(b => b.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase));
        var name = known?.Name ?? System.IO.Path.GetFileNameWithoutExtension(exe);
        return name.Length > 0 ? char.ToUpper(name[0]) + name[1..] : exe;
    }

    private void AddSource(string name, string obsId, JsonObject settings)
    {
        var source = new RecordingSource { Key = Config.NewKey(), Name = Config.FreeName(name), ObsId = obsId, Settings = settings, Mixers = 1 };
        Config.Sources.Add(source);
        OwnRecorder.Save();
        (_source, _filter) = (source, null);
        ShowMixer();
        _ = ShowFormsAsync();
    }

    private async void RemoveSource_Click(object sender, RoutedEventArgs e)
    {
        if (_source is not { } source || !await Dialogs.ConfirmAsync(Tr("Quelle entfernen?", "Remove source?"), Tr($"„{source.Name}“ ist dann in neuen Clips nicht mehr zu hören. Auch ihre Filter sind weg.",
            $"“{source.Name}” will no longer be heard in new clips. Its filters are gone too."), Tr("Entfernen",
            "Remove")))
        {
            return;
        }

        Config.Sources.Remove(source);
        OwnRecorder.Save();
        (_source, _filter) = (null, null);
        ShowMixer();
        _ = ShowFormsAsync();
    }

    // ---------- Spuren ----------

    private static readonly int[] Bitrates = [96, 128, 160, 192, 256, 320];

    private readonly TrackList _tracks = new(own: true);

    private void PrepareTracks()
    {
        Tracks.Content = _tracks;
        _tracks.Changed += () =>
        {
            ShowMixer();
            _ = ShowFormsAsync();
        };
    }

    private void ShowTracks()
    {
        _tracks.Refresh();

        // Eine Qualität für alle reicht. Wer in OBS für jede Spur eine eigene hatte, behält sie, bis er hier etwas auswählt
        TrackQuality.Children.Clear();
        var tracks = Config.Audio.Tracks;
        var used = tracks.Select(t => t.Bitrate).Distinct().ToList();
        var current = used.Count == 1 ? used[0] : 0;
        var choices = Bitrates.Append(current).Where(b => b > 0).Distinct().Order().Select(b => (Tr($"{b} kbit/s{(b == 160 ? " (Standard, reicht fast immer)" : "")}",
            $"{b} kbit/s{(b == 160 ? " (default, almost always enough)" : "")}"), b)).ToList();
        if (current == 0)
        {
            choices.Insert(0, (Tr("Je Spur anders, wie in OBS", "Different per track, like in OBS"), 0));
        }

        TrackQuality.Children.Add(ObsForm.Row(Tr("Tonqualität", "Audio quality"), Combo(choices, current, b =>
        {
            foreach (var track in tracks.Where(_ => b > 0))
            {
                track.Bitrate = b;
            }
        })));
    }

    // ---------- Bausteine ----------

    private static Button Small(SymbolRegular symbol, string text, Action click)
    {
        var button = new Button
        {
            Icon = new SymbolIcon(symbol) { FontSize = 14 }, Width = 30, Height = 30, Padding = new Thickness(0), Margin = new Thickness(2, 0, 0, 0), ToolTip = text,
            Appearance = ControlAppearance.Transparent, VerticalAlignment = VerticalAlignment.Center,
        };
        System.Windows.Automation.AutomationProperties.SetName(button, text);
        button.Click += (_, _) => click();
        return button;
    }

    private static TextBlock Dim(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13, Margin = new Thickness(0, 2, 0, 6) };
        block.SetResourceReference(ForegroundProperty, "TextFillColorSecondaryBrush");
        return block;
    }

    private static void Item(ContextMenu menu, string text, Action click)
    {
        var item = new System.Windows.Controls.MenuItem { Header = new TextBlock { Text = text } }; // als TextBlock, sonst wird aus „_“ eine Tastenhilfe
        item.Click += (_, _) => click();
        menu.Items.Add(item);
    }

    private static NumberBox Number(double min, double max, int digits, string unit, double value, Action<double> edited)
    {
        var box = new NumberBox(min, max, digits, unit) { Value = value, Width = 120, HorizontalAlignment = HorizontalAlignment.Left };
        box.Edited += edited;
        return box;
    }

    private sealed record Choice<T>(string Text, T Value)
    {
        public override string ToString() => Text;
    }

    /// <summary>Auswahl, die sich selbst speichert.</summary>
    private static ComboBox Combo<T>(IEnumerable<(string Text, T Value)> choices, T current, Action<T> changed)
    {
        var combo = new ComboBox { MaxDropDownHeight = 420 };
        foreach (var (text, value) in choices)
        {
            var item = new Choice<T>(text, value);
            combo.Items.Add(item);
            if (EqualityComparer<T>.Default.Equals(value, current))
            {
                combo.SelectedItem = item;
            }
        }

        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is Choice<T> choice)
            {
                changed(choice.Value);
                OwnRecorder.Save();
            }
        };
        return combo;
    }
}
