using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClipManager.Core.Obs;
using ClipManager.Core.Settings;
using ClipManager.Core.Splash;
using ClipManager.ObsSetup;
using ClipManager.Recording;
using ClipManager.Views;
using Microsoft.Win32;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace ClipManager.Welcome;

/// <summary>
/// Einrichtung beim ersten Start, füllt das ganze Hauptfenster. Aufgenommen wird erst, wenn man am Ende auf „Einschalten“ geht. Später
/// wieder zu öffnen über die Anleitung, dann mit den eigenen Werten.
/// </summary>
public partial class WelcomeView : UserControl
{
    private enum Way { Clippy, Obs, Folders }

    private enum Page { Hello, Way, Picture, Sound, Clip, Obs, Look, Share, Done }

    private readonly ImageSource _sample = new BitmapImage(new Uri("pack://application:,,,/Assets/beispiel.jpg"));
    private readonly HashSet<Page> _visited = [Page.Hello];
    private RecordingSetupPanel? _recording;
    private Way _way;
    private Page _page;
    private bool _filling = true;

    public WelcomeView()
    {
        InitializeComponent();
        _way = OwnRecorder.IsOn ? Way.Clippy
            : App.Settings.ObsSetup is not null ? Way.Obs
            : App.Settings.ClipFolders.Count > 0 ? App.Settings.RecordWithObs == true ? Way.Obs : Way.Folders
            : OwnRecorder.IsAvailable ? Way.Clippy : Way.Obs;
        HeroPicture.Background = new ImageBrush(_sample) { Stretch = Stretch.UniformToFill };
        LanguageCombo.SelectedIndex = Translation.English ? 1 : 0;
        AutostartSwitch.IsChecked = !OwnRecorder.IsOn || ToastMini.Load().Autostart;

        if (OwnRecorder.IsAvailable)
        {
            AddWay(Way.Clippy, Tr("Clippy nimmt auf", "Clippy records"), Tr("Du brauchst kein anderes Programm. Clippy läuft leise nebenher.",
                "You don't need any other program. Clippy runs quietly on the side."), Tr("Empfohlen", "Recommended"));
        }

        AddWay(Way.Obs, Tr("Ich benutze OBS", "I use OBS"), Tr("Clippy richtet OBS für dich ein oder übernimmt, was du schon hast.",
            "Clippy sets up OBS for you or takes over what you already have."), "");
        AddWay(Way.Folders, Tr("Ich habe schon Clips", "I already have clips"), Tr("Zum Beispiel von NVIDIA, SteelSeries oder Medal. Nur Ordner auswählen.",
            "From NVIDIA, SteelSeries or Medal, for example. Just choose the folder."), "");
        FillLook();
        foreach (var tier in new[] { DiscordTier.Free, DiscordTier.NitroBasic, DiscordTier.Nitro })
        {
            var name = tier switch { DiscordTier.Free => Tr("Ohne Nitro", "No Nitro"), DiscordTier.NitroBasic => "Nitro Basic", _ => "Nitro" };
            ChoiceTile.Add(TierTiles, "WillkommenNitro", name, Tr($"bis {App.Settings.LimitFor(tier)} MB", $"up to {App.Settings.LimitFor(tier)} MB"), "", App.Settings.Tier == tier, () =>
            {
                App.Settings.Tier = tier;
                App.SaveSettings();
            });
        }

        _filling = false;
        Show(Page.Hello);
    }

    /// <summary>Fertig oder übersprungen. True = gleich die Tour zeigen.</summary>
    public event Action<bool>? Finished;

    // ---------- Schritte ----------

    private List<Page> Pages() =>
    [
        Page.Hello, Page.Way,
        .. _way switch { Way.Clippy => new[] { Page.Picture, Page.Sound, Page.Clip }, Way.Obs => [Page.Obs], _ => [] },
        Page.Look, Page.Share, Page.Done,
    ];

    private static string NameOf(Page page) => page switch
    {
        Page.Hello => Tr("Willkommen", "Welcome"),
        Page.Way => Tr("Deine Clips", "Your clips"),
        Page.Picture => Tr("Bild", "Video"),
        Page.Sound => Tr("Ton", "Audio"),
        Page.Clip => Tr("Clip-Taste", "Clip hotkey"),
        Page.Obs => "OBS",
        Page.Look => Tr("Aussehen", "Look"),
        Page.Share => "Discord",
        _ => Tr("Fertig", "Done"),
    };

    private void Show(Page page)
    {
        _page = page;
        _visited.Add(page);
        if (page is Page.Picture or Page.Sound or Page.Clip or Page.Done && _way == Way.Clippy && _recording is null)
        {
            // Erst jetzt, das Suchen nach Monitoren und Mikros braucht einen Moment
            _recording = new RecordingSetupPanel { GamePicture = _sample };
            Steps.Children.Add(_recording);
        }

        foreach (var (panel, shown) in new[]
        {
            (HelloStep, Page.Hello), (WayStep, Page.Way), (ObsStep, Page.Obs), (LookStep, Page.Look), (ShareStep, Page.Share), (DoneStep, Page.Done),
        })
        {
            panel.Visibility = page == shown ? Visibility.Visible : Visibility.Collapsed;
        }

        _recording?.ShowStep(page switch { Page.Picture => 0, Page.Sound => 1, Page.Clip => 2, _ => -1 });
        ShowFolders();
        switch (page)
        {
            case Page.Obs:
                ShowObs();
                break;
            case Page.Share:
                ShowChannels();
                break;
            case Page.Done:
                ShowSummary();
                break;
        }

        FillRail();
        ShowButtons();
        Scroller.ScrollToTop();
        Motion.FadeIn(Steps, 8, 200);
    }

    private void FillRail()
    {
        _filling = true;
        Rail.Items.Clear();
        foreach (var page in Pages())
        {
            var seen = _visited.Contains(page);
            var icon = new SymbolIcon { Symbol = seen && page != _page ? SymbolRegular.CheckmarkCircle24 : SymbolRegular.Circle24, FontSize = 18, Margin = new Thickness(0, 0, 11, 0), Filled = seen && page != _page };
            icon.SetResourceReference(ForegroundProperty, seen ? "AccentFillColorDefaultBrush" : "TextFillColorTertiaryBrush");
            Rail.Items.Add(new ListBoxItem
            {
                Tag = page,
                Style = (Style)FindResource("GlassNavItem"),
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, new TextBlock { Text = NameOf(page), VerticalAlignment = VerticalAlignment.Center } } },
                IsEnabled = seen,
                IsSelected = page == _page,
                Opacity = seen ? 1 : 0.6,
            });
        }

        _filling = false;
    }

    private void Rail_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_filling && NextButton.IsEnabled && (Rail.SelectedItem as ListBoxItem)?.Tag is Page page)
        {
            // Nicht mitten im Klick die Liste neu bauen
            Dispatcher.BeginInvoke(() => Show(page));
        }
    }

    private void ShowButtons()
    {
        BackButton.Visibility = _page == Page.Hello ? Visibility.Collapsed : Visibility.Visible;
        var turnOn = _way == Way.Clippy && !OwnRecorder.IsOn;
        NotYetButton.Visibility = _page == Page.Done && turnOn ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Content = _page switch
        {
            Page.Hello => Tr("Los geht's", "Let's go"),
            Page.Done => turnOn ? Tr("Aufnahme einschalten und Tour starten", "Turn on recording and start the tour") : Tr("Zeig mir Clippy", "Show me Clippy"),
            _ => Tr("Weiter", "Next"),
        };
        QuietButton.Content = _page switch
        {
            Page.Hello => App.Settings.WelcomePending == true ? Tr("Später einrichten", "Set up later") : Tr("Schließen", "Close"),
            Page.Done => turnOn ? Tr("Einschalten ohne Tour", "Turn on without the tour") : Tr("Ohne Tour starten", "Start without the tour"),
            _ => Tr("Rest überspringen", "Skip the rest"),
        };
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        var pages = Pages();
        Show(pages[Math.Max(0, pages.IndexOf(_page) - 1)]);
    }

    private async void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_page == Page.Done)
        {
            await FinishAsync(tour: true);
            return;
        }

        var pages = Pages();
        Show(pages[pages.IndexOf(_page) + 1]);
    }

    private async void Quiet_Click(object sender, RoutedEventArgs e)
    {
        switch (_page)
        {
            case Page.Hello:
                Leave();
                break;
            case Page.Done:
                await FinishAsync(tour: false);
                break;
            default:
                Pages().ForEach(p => _visited.Add(p));
                Show(Page.Done);
                break;
        }
    }

    private void NotYet_Click(object sender, RoutedEventArgs e) => Leave();

    /// <summary>Raus, ohne an der Aufnahme etwas zu ändern.</summary>
    private void Leave()
    {
        if (OwnRecorder.IsOn && OwnRecorder.Config is not null)
        {
            // Zwischendurch etwas aus OBS übernommen? Es bleiben die Spuren der laufenden Aufnahme
            OwnRecorder.PassTrackNamesOn();
        }

        Finished?.Invoke(false);
    }

    private void Lock(bool on) => NextButton.IsEnabled = BackButton.IsEnabled = QuietButton.IsEnabled = NotYetButton.IsEnabled = !on;

    // ---------- Willkommen ----------

    private void HeroPicture_SizeChanged(object sender, SizeChangedEventArgs e) => HeroPicture.Height = Math.Round(HeroPicture.ActualWidth * 9 / 16);

    private async void Language_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || LanguageCombo.SelectedItem is not ComboBoxItem { Tag: string language } || Translation.English == (language == "en"))
        {
            return;
        }

        if (OwnRecorder.IsOn && !await Dialogs.ConfirmAsync(Tr("Clippy neu starten?", "Restart Clippy?"),
            Tr("Danach ist Clippy auf Englisch. Eine laufende Aufnahme von Clippy startet dabei auch neu, speichere vorher noch deinen Clip.",
                "After that, Clippy is in German. If Clippy is recording, that restarts too, so save your clip first."),
            Tr("Neu starten", "Restart")))
        {
            _filling = true;
            LanguageCombo.SelectedIndex = Translation.English ? 1 : 0;
            _filling = false;
            return;
        }

        // Die Texte stehen seit dem Start fest. Danach geht es wieder hier los
        App.Settings.Language = language;
        App.Settings.WelcomePending = true;
        App.SaveSettings();
        App.Restart();
    }

    // ---------- Deine Clips ----------

    private void AddWay(Way way, string title, string hint, string extra) => ChoiceTile.Add(WayTiles, "WillkommenWeg", title, hint, extra, _way == way, () =>
    {
        _way = way;
        ShowFolders();
        FillRail();
    });

    private void ShowFolders()
    {
        var (withWay, withObs) = (_page == Page.Way && _way == Way.Folders, _page == Page.Obs);
        FolderPart.Visibility = withWay || withObs ? Visibility.Visible : Visibility.Collapsed;
        if (!withWay && !withObs)
        {
            return;
        }

        // Sitzt unter dem Schritt, zu dem er gerade gehört
        if (FolderPart.Parent is Panel old)
        {
            old.Children.Remove(FolderPart);
        }

        (withWay ? WayStep : ObsStep).Children.Add(FolderPart);
        FolderList.Children.Clear();
        foreach (var folder in App.Settings.ClipFolders)
        {
            var row = new DockPanel();
            var remove = new Wpf.Ui.Controls.Button { Content = Tr("Entfernen", "Remove") };
            remove.Click += (_, _) =>
            {
                App.Settings.ClipFolders.Remove(folder);
                App.SaveSettings();
                ShowFolders();
            };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(new TextBlock { Text = folder, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = folder });
            FolderList.Children.Add(new Border { Style = (Style)FindResource("Row"), Child = row });
        }
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Tr("Wo liegen deine Clips?", "Where are your clips?"), Multiselect = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            foreach (var folder in dialog.FolderNames)
            {
                App.Settings.AddClipFolder(folder);
            }

            App.SaveSettings();
            ShowFolders();
        }
    }

    // ---------- OBS ----------

    private void ShowObs()
    {
        var found = ObsInstall.Find() is not null;
        ObsImportButton.IsEnabled = found;
        ObsHint.Text = App.Settings.ObsSetup is not null ? Tr("Erledigt, Clippy kennt deine OBS-Einstellungen.", "Done, Clippy knows your OBS settings.")
            : found ? Tr("OBS ist installiert. Such dir aus, wie du es haben willst.", "OBS is installed. Choose how you want it.")
            : Tr("Auf diesem PC ist OBS noch nicht installiert. „OBS einrichten“ hilft dir dabei.", "OBS isn't installed on this PC yet. “Set up OBS” helps you with that.");
    }

    private void ObsSetup_Click(object sender, RoutedEventArgs e)
    {
        new ObsSetupWindow { Owner = Window.GetWindow(this) }.ShowDialog();
        ShowObs();
        ShowFolders();
    }

    private async void ObsImport_Click(object sender, RoutedEventArgs e)
    {
        await ObsImportDialog.RunAsync();
        ShowObs();
        ShowFolders();
    }

    // ---------- Aussehen ----------

    private void FillLook()
    {
        ThemeTiles.Children.Clear();
        var theme = App.Settings.Theme;
        void Add(string name, Brush brush, bool selected, Action choose)
        {
            var panel = new StackPanel();
            panel.Children.Add(new Border { Height = 54, CornerRadius = new CornerRadius(8), Background = brush, Margin = new Thickness(0, 0, 0, 8) });
            var title = new TextBlock { Text = name };
            title.SetResourceReference(StyleProperty, "TileTitle");
            panel.Children.Add(title);
            var tile = new RadioButton { GroupName = "WillkommenFarben", Content = panel, IsChecked = selected, Padding = new Thickness(9, 9, 9, 8) };
            tile.SetResourceReference(StyleProperty, "ChoiceTile");
            System.Windows.Automation.AutomationProperties.SetName(tile, name);
            tile.Click += (_, _) =>
            {
                choose();
                ApplyLook();
            };
            ThemeTiles.Children.Add(tile);
        }

        Add(Tr("Ohne Verlauf", "No gradient"), new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x30)), !theme.Enabled, () => theme.Enabled = false);
        foreach (var preset in ThemeSettings.Presets)
        {
            Add(preset.Name, ThemeBrush.Create(preset.Colors, preset.Angle), theme.Enabled && theme.Colors.SequenceEqual(preset.Colors), () =>
                (theme.Enabled, theme.Colors, theme.Angle) = (true, preset.Colors.ToList(), preset.Angle));
        }

        FillAccents();
        SplashCombo.ItemsSource = SplashDesigns.All.Append(new SplashDesign(SplashDesigns.Random, Tr("Jedes Mal ein anderer", "A different one each time"), "", [])).ToList();
        SplashCombo.SelectedItem = SplashCombo.Items.OfType<SplashDesign>().FirstOrDefault(d => d.Id == (App.Settings.Splash.Design ?? SplashDesigns.Default));
    }

    private void FillAccents()
    {
        AccentPanel.Children.Clear();
        var chosen = App.Settings.AccentColor;
        var auto = new Button
        {
            Height = 36,
            Margin = new Thickness(0, 0, 12, 8),
            Content = Tr("Passend zum Hintergrund", "To match the background"),
            Style = (Style)FindResource(string.Equals(chosen, AccentColors.Auto, StringComparison.OrdinalIgnoreCase) ? "ChipButtonActive" : "ChipButton"),
        };
        auto.Click += (_, _) => SetAccent(AccentColors.Auto);
        AccentPanel.Children.Add(auto);
        foreach (var hex in AccentColors.Choices)
        {
            var dot = SettingsView.AccentDot(hex, string.Equals(chosen, hex, StringComparison.OrdinalIgnoreCase));
            dot.Click += (_, _) => SetAccent(hex);
            AccentPanel.Children.Add(dot);
        }
    }

    private void SetAccent(string value)
    {
        App.Settings.AccentColor = value;
        ApplyLook();
        FillAccents();
    }

    private void ApplyLook()
    {
        App.SaveSettings();
        (Window.GetWindow(this) as MainWindow)?.ApplyTheme();
    }

    private void Splash_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_filling && SplashCombo.SelectedItem is SplashDesign design)
        {
            App.Settings.Splash.Design = design.Id;
            App.SaveSettings();
        }
    }

    // ---------- Discord ----------

    private void Channel_Click(object sender, RoutedEventArgs e)
    {
        DiscordChannels.Add(Window.GetWindow(this));
        ShowChannels();
    }

    private void ShowChannels() => ChannelText.Text = DiscordChannels.All.Count == 0
        ? Tr("Dafür brauchst du einen Webhook-Link vom Server. Das geht auch später.", "You need a webhook link from the server for this. You can also do it later.")
        : Tr("Eingerichtet: ", "Set up: ") + string.Join(", ", DiscordChannels.All.Select(c => c.Label));

    // ---------- Fertig ----------

    private void ShowSummary()
    {
        ErrorText.Visibility = Visibility.Collapsed;
        AutostartRow.Visibility = _way == Way.Clippy ? Visibility.Visible : Visibility.Collapsed;
        ObsAutostartRow.Visibility = _way == Way.Clippy && !OwnRecorder.IsOn && OwnRecorder.ObsStartsWithWindows ? Visibility.Visible : Visibility.Collapsed;
        DoneHint.Text = _way == Way.Clippy && !OwnRecorder.IsOn
            ? Tr("Sobald du einschaltest, nimmt Clippy im Hintergrund auf. Du erkennst es am kleinen Symbol neben der Uhr. Es geht nichts ins Internet.",
                "As soon as you turn it on, Clippy records in the background. You can tell by the small icon next to the clock. Nothing is sent to the internet.")
            : Tr("Dann zeige ich dir jetzt kurz, wie du Clips schneidest und verschickst.", "Then I'll quickly show you how to cut and share clips.");
        Summary.Clear();
        if (_way == Way.Clippy)
        {
            _recording!.Describe(Summary, stopObsAutostart: false);
        }
        else
        {
            Summary.Add(Tr("Aufnahme", "Recording"), _way == Way.Obs ? Tr("macht OBS", "done by OBS") : Tr("macht Clippy nicht", "not done by Clippy"));
            Summary.Add(Tr("Clip-Ordner", "Clip folders"), App.Settings.ClipFolders.Count == 0
                ? Tr("noch keiner, die Bibliothek bleibt erstmal leer", "none yet, the library stays empty for now") : string.Join('\n', App.Settings.ClipFolders));
        }

        var tier = App.Settings.Tier;
        Summary.Add("Discord", Tr($"Clips bis {App.Settings.LimitFor(tier)} MB", $"clips up to {App.Settings.LimitFor(tier)} MB"));
    }

    private async Task FinishAsync(bool tour)
    {
        if (_way != Way.Clippy && OwnRecorder.IsOn && !await Dialogs.ConfirmAsync(Tr("Aufnahme von Clippy ausschalten?", "Turn off Clippy's recording?"),
            Tr("Clippy nimmt dann nicht mehr selbst auf. Deine Einstellungen dafür bleiben gespeichert, du kannst sie jederzeit wieder einschalten.",
                "Clippy will then stop recording by itself. Its settings are kept, you can turn it back on at any time."),
            Tr("Ausschalten", "Turn off")))
        {
            return;
        }

        Lock(true);
        ErrorText.Visibility = Visibility.Collapsed;
        try
        {
            string? hint = null;
            if (_way == Way.Clippy)
            {
                hint = await _recording!.ApplyAsync(ObsAutostartRow.Visibility == Visibility.Visible && ObsAutostartSwitch.IsChecked == true);
                var autostart = AutostartSwitch.IsChecked == true;
                if (ToastMini.Load().Autostart != autostart)
                {
                    ToastMini.Change(c => c.Autostart = autostart);
                }
            }
            else
            {
                if (OwnRecorder.IsOn)
                {
                    OwnRecorder.TurnOff();
                    if (_way == Way.Obs)
                    {
                        hint = await Task.Run(OwnRecorder.BringObsAutostartBack);
                    }
                }

                OwnRecorder.Choose(obs: _way == Way.Obs);
            }

            if (hint is not null)
            {
                await Dialogs.InfoAsync(Tr("Fast fertig", "Almost done"), hint);
            }

            Finished?.Invoke(tour);
        }
        catch (Exception ex)
        {
            Log.Error("Einrichtung abschließen", ex);
            ErrorText.Text = Tr("Das hat nicht geklappt: ", "That didn't work: ") + ex.Message;
            ErrorText.Visibility = Visibility.Visible;
            Lock(false);
        }
    }
}
