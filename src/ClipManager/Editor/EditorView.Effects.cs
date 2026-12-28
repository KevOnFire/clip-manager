using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClipManager.Audio;
using ClipManager.Core;
using ClipManager.Core.Audio;
using ClipManager.Core.Editing;
using ClipManager.Core.Library;
using Microsoft.Win32;

namespace ClipManager.Editor;

/// <summary>
/// VST3-Plugins im Editor (Kev 13.12.2026, Vorschau Variante A): FX-Knopf an jeder Spur und bei „Alle Spuren“
/// öffnet eine Karte mit den Plugins (an/aus, Reihenfolge, Fenster, entfernen, + Plugin). Plugins laufen live in
/// der Vorschau (<see cref="EffectRack"/>), der Export rechnet den Ton vorher mit denselben Plugins (<see cref="EffectRender"/>).
/// </summary>
public partial class EditorView
{
    private EffectRack? _effects;
    private int _fxTrack;
    private string? _fxRange; // Effekt-Bereich, dessen Plugins die Karte zeigt (null = ganze Spur)
    private string? _fxNewRange; // gerade neu angelegter Bereich (verschwindet wieder, wenn kein Plugin reinkommt)

    /// <summary>Nach dem Laden der Zeitleiste: Plugins des Clips laden.</summary>
    private void InitEffects()
    {
        TimelineView.ShowEffectRanges = App.Settings.VstPlugins;
        if (_timeline == null || !App.Settings.VstPlugins)
        {
            UpdateMasterFx();
            return;
        }

        _effects = new EffectRack(_timeline);
        _effects.Sync();
        UpdateMasterFx();
        if (_timeline.Effects.Count > 0 && VstHost.Instance.CrashedPlugin is { } crashed)
        {
            _ = Dialogs.ErrorAsync(Tr($"Clippy ist beim letzten Mal mit diesem Plugin abgestürzt, es wird nicht mehr geladen:\n{crashed}",
                $"Clippy crashed with this plugin last time, it won't be loaded anymore:\n{crashed}"));
        }
    }

    /// <summary>Nach jeder Änderung der Zeitleiste (Plugin dazu/weg/an/aus, Rückgängig …).</summary>
    private void OnEffectsChanged()
    {
        _effects?.Sync();
        UpdateMasterFx();
        if (FxPopup.IsOpen && FxChainPanel.Visibility == Visibility.Visible)
        {
            BuildFxList();
        }
    }

    /// <summary>Plugins beenden (Clip wird geschlossen). Einstellungen vorher in die Zeitleiste übernehmen.</summary>
    /// <summary>Stand der offenen Plugin-Fenster in die Zeitleiste übernehmen (vor Export und Speichern).</summary>
    public void CaptureEffectStates() => _effects?.CaptureStates();

    private void DisposeEffects()
    {
        FxPopup.IsOpen = false;
        _effects?.Dispose();
        _effects = null;
    }

    private void UpdateMasterFx()
    {
        var count = _timeline?.EffectsFor(AudioEffect.AllTracks).Count ?? 0;
        MasterFxButton.Content = count > 0 ? $"FX {count}" : "FX";
        MasterFxButton.Tag = count > 0 ? "on" : null;
        MasterFxRow.Visibility = App.Settings.VstPlugins && !_showZoom && !_showObjects && (_timeline?.Tracks.Count ?? 0) > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    /// <summary>
    /// Für den Export: Ton mit Plugins fertig gemischt als WAV, ab <paramref name="from"/> bis <paramref name="to"/> im Original.
    /// Null, wenn FFmpeg fehlt oder die Spuren nicht geholt werden konnten.
    /// </summary>
    /// <summary>Plugins hörbar und eingeschaltet (aus = Export ohne Plugins, wie die Vorschau).</summary>
    private bool UsesEffects => App.Settings.VstPlugins && _timeline?.HasActiveEffects == true;

    public static async Task<string?> RenderEffectsMixAsync(ClipFile clip, EditTimeline timeline, TimeSpan from, TimeSpan to, IProgress<double>? progress, CancellationToken ct)
    {
        var ffmpeg = App.LocateFfmpeg();
        if (ffmpeg == null)
        {
            return null;
        }

        var wavs = await App.AudioTracks.GetOrCreateAsync(ffmpeg.Ffmpeg, clip, timeline.Tracks.Count);
        if (wavs == null)
        {
            return null;
        }

        Directory.CreateDirectory(App.ExportTempFolder);
        var path = Path.Combine(App.ExportTempFolder, "ton-plugins-" + Guid.NewGuid().ToString("N")[..8] + ".wav");
        await EffectRender.RenderAsync(timeline, wavs, from, to, path, progress, ct);
        return path;
    }

    private void TrackFx_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TrackRowViewModel row })
        {
            OpenFx(row.Index, (UIElement)sender);
        }
    }

    private void MasterFx_Click(object sender, RoutedEventArgs e) => OpenFx(AudioEffect.AllTracks, MasterFxButton);

    private void OpenFx(int track, UIElement anchor, string? rangeId = null)
    {
        if (_timeline == null)
        {
            return;
        }

        if (FxPopup.IsOpen && _fxTrack == track && _fxRange == rangeId && rangeId == null)
        {
            FxPopup.IsOpen = false;
            return;
        }

        FxPopup.IsOpen = false;
        _fxTrack = track;
        _fxRange = rangeId;
        FxPopup.PlacementTarget = anchor;
        FxPopup.Placement = rangeId != null
            ? System.Windows.Controls.Primitives.PlacementMode.MousePoint
            : System.Windows.Controls.Primitives.PlacementMode.Right;
        var all = track == AudioEffect.AllTracks;
        UpdateFxTitle();
        FxColor.Background = all ? (Brush)FindResource("AccentFillColorDefaultBrush") : new SolidColorBrush(TrackColorOf(track));
        FxCopyButton.Visibility = all || rangeId != null || _timeline.Tracks.Count < 2 ? Visibility.Collapsed : Visibility.Visible;
        FxRemoveRangeButton.Visibility = rangeId != null ? Visibility.Visible : Visibility.Collapsed;
        ShowFxChain();
        FxPopup.IsOpen = true;
    }

    private void UpdateFxTitle()
    {
        var all = _fxTrack == AudioEffect.AllTracks;
        FxTitle.Text = all
            ? Tr("Effekte · Alle Spuren", "Effects · All tracks")
            : _fxRange != null && _timeline?.FindEffectRange(_fxRange) is { } range
            ? Tr($"Effekte · {TrackNameOf(_fxTrack)} · {TimeText.Format(TimeSpan.FromSeconds(range.Start))}–{TimeText.Format(TimeSpan.FromSeconds(range.End))}",
                $"Effects · {TrackNameOf(_fxTrack)} · " +
                $"{TimeText.Format(TimeSpan.FromSeconds(range.Start))}–{TimeText.Format(TimeSpan.FromSeconds(range.End))}")
            : Tr($"Effekte · {TrackNameOf(_fxTrack)}", $"Effects · {TrackNameOf(_fxTrack)}");
    }

    /// <summary>Neuer Effekt-Bereich aus dem Menü der Spur-Auswahl: anlegen und gleich Plugin aussuchen.</summary>
    private void NewEffectRange(int track, TimeSpan start, TimeSpan end)
    {
        if (_timeline?.AddEffectRange(track, start, end) is not { } range)
        {
            return;
        }

        OpenFx(track, TimelineView, range.Id);
        _fxNewRange = range.Id;
        FxAdd_Click(this, new RoutedEventArgs());
    }

    /// <summary>Klick auf einen Effekt-Bereich in der Spur: Karte mit seinen Plugins.</summary>
    private void OpenEffectRange(string id)
    {
        if (_timeline?.FindEffectRange(id) is { } range)
        {
            OpenFx(range.Track, TimelineView, id);
        }
    }

    /// <summary>Rechtsklick auf einen Effekt-Bereich: Menü.</summary>
    private void ShowEffectRangeMenu(string id)
    {
        if (_timeline?.FindEffectRange(id) is not { } range)
        {
            return;
        }

        var chain = _timeline.EffectsFor(range.Track, id);
        var items = new List<(string, Wpf.Ui.Controls.SymbolRegular, Action)>
        {
            (Tr("Plugins bearbeiten …", "Edit plugins …"), Wpf.Ui.Controls.SymbolRegular.Settings24, () => OpenEffectRange(id)),
        };
        foreach (var effect in chain.Where(e => _effects?.IsLoaded(e.Id) == true))
        {
            items.Add((Tr($"Fenster von „{effect.Name}“ öffnen", $"Open window of “{effect.Name}”"), Wpf.Ui.Controls.SymbolRegular.WindowNew24, () => OpenFxWindow(effect.Id)));
        }

        items.Add((Tr("Plugin-Bereich löschen", "Delete plugin section"), Wpf.Ui.Controls.SymbolRegular.Delete24, () => _timeline?.RemoveEffectRange(id)));
        ShowMenu(items.ToArray());
    }

    private void FxRemoveRange_Click(object sender, RoutedEventArgs e)
    {
        if (_fxRange is { } id)
        {
            FxPopup.IsOpen = false;
            _timeline?.RemoveEffectRange(id);
        }
    }

    private string TrackNameOf(int track) =>
        _trackRows.FirstOrDefault(r => r.Index == track)?.Name ?? Tr($"Spur {track + 1}", $"Track {track + 1}");

    private void ShowFxChain()
    {
        FxPickPanel.Visibility = Visibility.Collapsed;
        FxChainPanel.Visibility = Visibility.Visible;
        BuildFxList();
    }

    private void BuildFxList()
    {
        FxList.Children.Clear();
        if (_timeline == null)
        {
            return;
        }

        if (_fxRange != null && _timeline.FindEffectRange(_fxRange) == null)
        {
            // Bereich ist weg (Rückgängig, gelöscht)
            FxPopup.IsOpen = false;
            return;
        }

        UpdateFxTitle();
        var chain = _timeline.EffectsFor(_fxTrack, _fxRange);
        FxEmpty.Visibility = chain.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        for (var i = 0; i < chain.Count; i++)
        {
            FxList.Children.Add(FxRow(chain[i], i, chain.Count));
        }

        FxHint.Text = _fxTrack == AudioEffect.AllTracks
            ? Tr("Wirkt auf den fertigen Mix aller Spuren. Reihenfolge: oben zuerst.", "Applies to the finished mix of all tracks. Order: top first.")
            : _fxRange != null
            ? Tr("Wirkt nur im markierten Bereich. Hall und Echo klingen danach noch aus. Ränder in der Spur ziehen = Bereich ändern.",
                "Applies only to the marked section. Reverb and echo still ring out afterwards. Drag the edges in the track to change the section.")
            : chain.Count > 1 ? Tr("Reihenfolge: oben zuerst, dann Lautstärke und stumme Stellen der Spur.",
                "Order: top first, then the track's volume and muted sections.") : string.Empty;
        FxHint.Visibility = FxHint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private UIElement FxRow(AudioEffect effect, int index, int count)
    {
        var error = _effects?.ErrorOf(effect.Id);
        var toggle = new Wpf.Ui.Controls.ToggleSwitch
        {
            IsChecked = effect.Enabled,
            Focusable = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            ToolTip = Tr("An/Aus (aus = Ton läuft unverändert durch)", "On/off (off = audio passes through unchanged)"),
            IsEnabled = error == null,
        };
        toggle.Click += (_, _) => _timeline?.SetEffectEnabled(effect.Id, toggle.IsChecked == true);
        DockPanel.SetDock(toggle, Dock.Left);

        var remove = SmallButton(Wpf.Ui.Controls.SymbolRegular.Dismiss16, Tr("Entfernen", "Remove"), () => _timeline?.RemoveEffect(effect.Id));
        var down = SmallButton(Wpf.Ui.Controls.SymbolRegular.ChevronDown16, Tr("Nach unten (später)", "Down (later)"), () => _timeline?.MoveEffect(effect.Id, 1));
        var up = SmallButton(Wpf.Ui.Controls.SymbolRegular.ChevronUp16, Tr("Nach oben (früher)", "Up (earlier)"), () => _timeline?.MoveEffect(effect.Id, -1));
        up.IsEnabled = index > 0;
        down.IsEnabled = index < count - 1;
        var window = new Wpf.Ui.Controls.Button
        {
            Content = Tr("Fenster", "Window"),
            Appearance = Wpf.Ui.Controls.ControlAppearance.Secondary,
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(6, 0, 0, 0),
            Focusable = false,
            IsEnabled = error == null,
            ToolTip = Tr("Plugin-Fenster öffnen", "Open plugin window"),
        };
        window.Click += (_, _) => OpenFxWindow(effect.Id);
        foreach (var b in new UIElement[] { remove, down, up, window })
        {
            DockPanel.SetDock(b, Dock.Right);
        }

        var name = new TextBlock { Text = effect.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var sub = new TextBlock
        {
            Text = error ?? effect.Vendor,
            FontSize = 12,
            Foreground = error != null ? new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B)) : new SolidColorBrush(Color.FromRgb(0xA5, 0xA5, 0xAD)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = error,
        };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Opacity = effect.Enabled ? 1 : 0.55 };
        text.Children.Add(name);
        text.Children.Add(sub);

        var dock = new DockPanel { LastChildFill = true };
        dock.Children.Add(toggle);
        dock.Children.Add(remove);
        dock.Children.Add(down);
        dock.Children.Add(up);
        dock.Children.Add(window);
        dock.Children.Add(text);
        return new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x1D, 0x1D, 0x22)),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 6, 6, 6),
            Margin = new Thickness(0, 6, 0, 0),
            Child = dock,
        };
    }

    private static Wpf.Ui.Controls.Button SmallButton(Wpf.Ui.Controls.SymbolRegular icon, string tip, Action click)
    {
        var button = new Wpf.Ui.Controls.Button
        {
            Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = icon },
            Appearance = Wpf.Ui.Controls.ControlAppearance.Transparent,
            Padding = new Thickness(5),
            Margin = new Thickness(2, 0, 0, 0),
            Focusable = false,
            ToolTip = tip,
        };
        button.Click += (_, _) => click();
        return button;
    }

    private void OpenFxWindow(string id)
    {
        if (_timeline?.FindEffect(id) is not { } effect || _effects == null)
        {
            return;
        }

        var where = effect.Track == AudioEffect.AllTracks ? Tr("Alle Spuren", "All tracks") : TrackNameOf(effect.Track);
        if (effect.RangeId != null && _timeline.FindEffectRange(effect.RangeId) is { } range)
        {
            where += $" ({TimeText.Format(TimeSpan.FromSeconds(range.Start))}–{TimeText.Format(TimeSpan.FromSeconds(range.End))})";
        }

        FxPopup.IsOpen = false;
        _effects.OpenWindow(id, $"{effect.Name} · {where}", Window.GetWindow(this));
    }

    private void FxClose_Click(object sender, RoutedEventArgs e) => FxPopup.IsOpen = false;

    private void FxPopup_Closed(object? sender, EventArgs e)
    {
        FxSearch.Text = string.Empty;

        // Bereich angelegt, aber kein Plugin ausgesucht: wieder weg (Anlegen war der letzte Schritt).
        var fresh = _fxNewRange;
        _fxNewRange = null;
        if (fresh != null && _timeline is { } timeline && timeline.FindEffectRange(fresh) is { } range
            && timeline.EffectsFor(range.Track, fresh).Count == 0)
        {
            timeline.Undo();
            if (timeline.FindEffectRange(fresh) != null)
            {
                timeline.RemoveEffectRange(fresh);
            }
        }
    }

    private void FxCopy_Click(object sender, RoutedEventArgs e)
    {
        _effects?.CaptureStates();
        _timeline?.CopyEffectsToAllTracks(_fxTrack);
    }

    // ---------- Plugin auswählen ----------

    private void FxAdd_Click(object sender, RoutedEventArgs e)
    {
        FxChainPanel.Visibility = Visibility.Collapsed;
        FxPickPanel.Visibility = Visibility.Visible;
        FxSearch.Text = string.Empty;
        BuildPickList();
        FxSearch.Focus();
        _ = ScanPluginsAsync();
    }

    private void FxBack_Click(object sender, RoutedEventArgs e) => ShowFxChain();

    private void FxSearch_TextChanged(object sender, TextChangedEventArgs e) => BuildPickList();

    private async void FxRescan_Click(object sender, RoutedEventArgs e)
    {
        var library = VstHost.Instance.Library;
        var blocked = library.State.Blocked.ToList();
        if (blocked.Count > 0)
        {
            FxPopup.StaysOpen = true;
            try
            {
                var names = string.Join("\n", blocked.Select(Path.GetFileNameWithoutExtension));
                if (await Dialogs.ConfirmAsync(
                    Tr("Gesperrte Plugins", "Blocked plugins"),
                    Tr($"Diese Plugins haben Clippy abstürzen lassen und sind gesperrt:\n{names}\n\nWieder freigeben und neu versuchen?",
                        $"These plugins crashed Clippy and are blocked:\n{names}\n\nUnblock them and try again?"),
                    Tr("Freigeben", "Unblock")))
                {
                    foreach (var path in blocked)
                    {
                        library.Unblock(path);
                    }
                }
            }
            finally
            {
                FxPopup.StaysOpen = false;
            }
        }

        await ScanPluginsAsync();
    }

    private async void FxFolder_Click(object sender, RoutedEventArgs e)
    {
        FxPopup.StaysOpen = true;
        try
        {
            var dialog = new OpenFolderDialog { Title = Tr("Ordner mit VST3-Plugins auswählen", "Choose a folder with VST3 plugins") };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true
                && !App.Settings.VstFolders.Contains(dialog.FolderName, StringComparer.OrdinalIgnoreCase))
            {
                App.Settings.VstFolders.Add(dialog.FolderName);
                App.SaveSettings();
                await ScanPluginsAsync();
            }
        }
        catch (Exception ex)
        {
            Log.Error("VST-Ordner konnte nicht hinzugefügt werden", ex);
        }
        finally
        {
            FxPopup.StaysOpen = false;
        }
    }

    private async Task ScanPluginsAsync()
    {
        var host = VstHost.Instance;
        FxPickStatus.Text = Tr("Suche Plugins …", "Searching for plugins …");
        var progress = new Progress<string>(text => FxPickStatus.Text = text);
        try
        {
            await host.ScanAsync(progress);
        }
        catch (Exception ex)
        {
            Log.Error("VST-Plugins konnten nicht gesucht werden", ex);
        }

        BuildPickList();
    }

    private void BuildPickList()
    {
        FxPickList.Children.Clear();
        var host = VstHost.Instance;
        var all = host.Library.Plugins;
        var found = VstLibrary.Search(all, FxSearch.Text);
        foreach (var group in found.GroupBy(p => string.IsNullOrWhiteSpace(p.Vendor) ? Tr("Andere", "Other") : p.Vendor))
        {
            FxPickList.Children.Add(new TextBlock
            {
                Text = group.Key,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("AccentFillColorDefaultBrush"),
                Margin = new Thickness(2, 8, 0, 2),
            });
            foreach (var plugin in group)
            {
                FxPickList.Children.Add(PickItem(plugin));
            }
        }

        if (host.IsScanning)
        {
            return;
        }

        var blocked = host.Library.State.Blocked.Count;
        FxPickStatus.Text = all.Count == 0
            ? Tr("Keine VST3-Plugins gefunden. Gesucht in: ", "No VST3 plugins found. Searched in: ") + string.Join(", ", VstHost.SearchFolders) + Tr(". Nur 64-Bit-VST3 geht (kein VST2).",
                ". Only 64-bit VST3 works (no VST2).")
            : found.Count == 0
            ? Tr("Nichts gefunden.", "Nothing found.")
            : $"{all.Count} Plugins" + (blocked > 0 ? Tr($" · {blocked} gesperrt (Absturz), „Neu suchen“ kann sie freigeben",
                $" · {blocked} blocked (crash), “Search again” can unblock them") : string.Empty);
    }

    private UIElement PickItem(VstPluginInfo plugin)
    {
        var dock = new DockPanel();
        var kind = new TextBlock
        {
            Text = plugin.Kind,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(0xA5, 0xA5, 0xAD)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        DockPanel.SetDock(kind, Dock.Right);
        dock.Children.Add(kind);
        dock.Children.Add(new TextBlock { Text = plugin.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        var item = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x1D, 0x1D, 0x22)),
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(9, 7, 9, 7),
            Margin = new Thickness(0, 3, 0, 0),
            Cursor = System.Windows.Input.Cursors.Hand,
            Child = dock,
            ToolTip = plugin.Path,
        };
        item.MouseEnter += (_, _) => item.BorderBrush = (Brush)FindResource("AccentFillColorDefaultBrush");
        item.MouseLeave += (_, _) => item.BorderBrush = Brushes.Transparent;
        item.MouseLeftButtonUp += (_, _) => AddPlugin(plugin);
        return item;
    }

    private void AddPlugin(VstPluginInfo plugin)
    {
        if (_timeline == null)
        {
            return;
        }

        var added = _timeline.AddEffect(new AudioEffect
        {
            Track = _fxTrack,
            RangeId = _fxRange,
            Path = plugin.Path,
            ClassId = plugin.ClassId,
            Name = plugin.Name,
            Vendor = plugin.Vendor,
        });
        ShowFxChain();

        // Wie in der Vorschau: neues Plugin öffnet gleich sein Fenster
        if (_effects?.IsLoaded(added.Id) == true)
        {
            OpenFxWindow(added.Id);
        }
    }
}
