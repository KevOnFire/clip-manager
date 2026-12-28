using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClipManager.Core;
using ClipManager.Core.Media;
using ClipManager.Core.Obs;
using ClipManager.Core.Recording;
using ClipManager.ObsSetup;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;

namespace ClipManager.Recording;

/// <summary>Profil und Szenensammlung aus OBS aussuchen und vorher sehen, was davon mitkommt.</summary>
public partial class RecordingImportWindow : FluentWindow
{
    private static readonly Brush Good = new SolidColorBrush(Color.FromRgb(0x5F, 0xE0, 0x8A)), Different = new SolidColorBrush(Color.FromRgb(0xFF, 0xD1, 0x66));
    private readonly string _root = ObsConfigWriter.DefaultConfigRoot;
    private readonly bool _switching;
    private ObsImportResult? _read;

    /// <param name="switching">Danach nimmt Clippy statt OBS auf. Sonst nur die Werte neu holen.</param>
    public RecordingImportWindow(bool switching)
    {
        InitializeComponent();
        _switching = switching;
        var profiles = ObsConfigReader.ListProfiles(_root);
        var scenes = ObsConfigReader.ListSceneCollections(_root);
        var (profile, collection) = ObsConfigReader.CurrentSelection(_root);
        ProfileCombo.ItemsSource = profiles;
        ScenesCombo.ItemsSource = scenes;
        ProfileCombo.SelectedItem = Find(profiles, profile);
        ScenesCombo.SelectedItem = Find(scenes, collection);

        KeepButton.Content = OwnRecorder.Config is null ? Tr("Lieber neu einrichten", "Set up from scratch instead") : Tr("Meine Werte von vorher behalten", "Keep my previous values");
        KeepButton.Visibility = switching ? Visibility.Visible : Visibility.Collapsed;
        TakeButton.Content = switching ? Tr("Übernehmen und umschalten", "Import and switch") : Tr("Übernehmen", "Apply");
        AutostartPanel.Visibility = switching && OwnRecorder.ObsStartsWithWindows ? Visibility.Visible : Visibility.Collapsed;
        AutostartHint.Text = Tr("Sonst wollen beide gleichzeitig ans Spiel. Beim Zurückschalten geht es wieder an.",
            "Otherwise both try to grab the game at the same time. When you switch back, it's turned on again.")
            + (App.Settings.ObsSetup?.RunAsAdmin == true ? Tr(" Windows fragt dabei einmal nach, weil OBS bei dir als Admin startet.",
                " Windows will ask once because your OBS starts as admin.") : "");
        Show(scenes.Count > 0);
        Loaded += async (_, _) => await FindNvidiaAsync();
    }

    private bool _nvidia;

    /// <summary>Den Kodierer schreibt OBS im einfachen Modus nur auf, wenn man ihn umgestellt hat. Sonst hängt er von der Grafikkarte ab.</summary>
    private async Task FindNvidiaAsync()
    {
        try
        {
            _nvidia = (await App.GetFfmpegStatusAsync()).Nvidia == GpuEncoderState.Available;
        }
        catch (Exception ex)
        {
            Log.Error("Grafikkarte erkennen", ex);
        }

        if (_nvidia && IsVisible)
        {
            Show(ScenesCombo.Items.Count > 0);
        }
    }

    /// <summary>Das Übernommene, null = nichts aus OBS nehmen.</summary>
    public ObsImportResult? Import { get; private set; }

    public bool StopObsAutostart => AutostartPanel.Visibility == Visibility.Visible && AutostartSwitch.IsChecked == true;

    private static ObsConfigReader.Entry? Find(IReadOnlyList<ObsConfigReader.Entry> list, string? current) =>
        list.FirstOrDefault(e => string.Equals(e.Id, current, StringComparison.OrdinalIgnoreCase))
        ?? list.FirstOrDefault(e => string.Equals(e.Name, current, StringComparison.OrdinalIgnoreCase)) ?? list.FirstOrDefault();

    private void Selection_Changed(object sender, SelectionChangedEventArgs e) => Show(IsLoaded);

    private void Show(bool ready)
    {
        if (!ready || ProfileCombo.SelectedItem is not ObsConfigReader.Entry profile || ScenesCombo.SelectedItem is not ObsConfigReader.Entry scenes)
        {
            return;
        }

        try
        {
            _read = ObsImport.Read(_root, profile.Id, scenes.Id, _nvidia);
        }
        catch (Exception ex)
        {
            Log.Error("OBS lesen", ex);
            _read = null;
        }

        TakeButton.IsEnabled = _read is not null;
        ErrorText.Text = Tr("Das Profil ließ sich nicht lesen. Starte OBS einmal und mach es wieder zu, dann nochmal versuchen.",
            "The profile couldn't be read. Start OBS once and close it again, then try again.");
        ErrorText.Visibility = _read is null ? Visibility.Visible : Visibility.Collapsed;
        TakenGrid.Children.Clear();
        TakenGrid.RowDefinitions.Clear();
        NotesList.Children.Clear();
        if (_read is null)
        {
            NotesPanel.Visibility = Visibility.Collapsed;
            return;
        }

        FillNames(_read);
        foreach (var (label, value) in RecordingSummary.Of(_read, ObsInstall.Monitors().Select(m => (m.Id, m.Name)).ToList()))
        {
            var row = TakenGrid.RowDefinitions.Count;
            TakenGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Cell("✓", 0, row, Good);
            Cell(label, 1, row, null, "TextFillColorSecondaryBrush");
            Cell(value, 2, row, null, "TextFillColorPrimaryBrush");
        }

        var notes = _read.Notes.ToList();
        if (_switching && App.Settings.ObsSetup?.RunAsAdmin == true)
        {
            notes.Add(Tr("Als Admin aufnehmen geht hier noch nicht. Läuft ein Spiel selbst als Administrator, bekommt Clippy kein Bild davon.",
                "Recording as admin doesn't work here yet. If a game itself runs as administrator, Clippy gets no picture from it."));
        }

        if (_switching && ObsInstall.IsRunning())
        {
            notes.Add(Tr("OBS läuft gerade. Clippy fängt erst an, wenn du OBS zumachst.", "OBS is running. Clippy only starts once you close OBS."));
        }

        NotesPanel.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var note in notes)
        {
            var line = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            line.Children.Add(new TextBlock { Text = "!", Width = 22, FontWeight = FontWeights.Bold, Foreground = Different });
            line.Children.Add(new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap });
            NotesList.Children.Add(line);
        }
    }

    /// <summary>Hat eine Spur in OBS keinen Namen, aber in Clippy, gilt der aus Clippy.</summary>
    private static void FillNames(ObsImportResult import)
    {
        foreach (var index in import.UnnamedTracks)
        {
            if (App.Settings.TrackNames.TryGetValue(index, out var name) && name.Length > 0)
            {
                import.Config.Audio.Tracks[index].Name = name;
            }
        }
    }

    private void Cell(string text, int column, int row, Brush? brush, string? resource = null)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 12, 3) };
        if (brush is not null)
        {
            block.Foreground = brush;
        }
        else
        {
            block.SetResourceReference(ForegroundProperty, resource!);
        }

        Grid.SetColumn(block, column);
        Grid.SetRow(block, row);
        TakenGrid.Children.Add(block);
    }

    private void Take_Click(object sender, RoutedEventArgs e)
    {
        Import = _read;
        DialogResult = true;
    }

    private void Keep_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
