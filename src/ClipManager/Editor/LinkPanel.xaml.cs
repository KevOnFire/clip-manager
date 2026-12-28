using System.Windows;
using System.Windows.Controls;
using ClipManager.Core.Share;
using Button = System.Windows.Controls.Button;

namespace ClipManager.Editor;

/// <summary>„Link erstellen“: Dauer und Qualität wählen, einmaliger Hinweis, fertiger Link. Exportieren und Hochladen macht das Fenster.</summary>
public partial class LinkPanel : UserControl
{
    private string? _exportedText;
    private string _fullText = string.Empty;
    private SharedLink? _link;

    public LinkPanel()
    {
        InitializeComponent();
        Hours = ClipUploader.ValidHours(App.Settings.LinkHours);
        Rebuild();
    }

    /// <summary>Es darf losgehen (der Hinweis ist bestätigt).</summary>
    public event EventHandler? StartRequested;

    /// <summary>Gewählte Dauer in Stunden, <see cref="ClipUploader.Forever"/> = für immer.</summary>
    public int Hours { get; private set; }

    /// <summary>Extra in voller Qualität fertig machen statt den schon exportierten Clip zu nehmen.</summary>
    public bool FullQuality => _exportedText == null || App.Settings.LinkFullQuality;

    public void SelectHours(int hours)
    {
        Hours = ClipUploader.ValidHours(hours);
        Rebuild();
    }

    /// <param name="exportedText">Größe des schon exportierten, verkleinerten Clips. Null = es gibt nichts auszusuchen.</param>
    public void SetSizes(string? exportedText, string fullText)
    {
        (_exportedText, _fullText) = (exportedText, fullText);
        Rebuild();
    }

    public void ShowChoose(string? error = null)
    {
        Show(ChoosePanel);
        ErrorText.Text = error ?? string.Empty;
        ErrorText.Visibility = string.IsNullOrEmpty(error) ? Visibility.Collapsed : Visibility.Visible;
    }

    public void ShowResult(SharedLink link)
    {
        _link = link;
        LinkBox.Text = link.Url;
        LifeText.Text = Tr($"Der Link {SharedLinks.LifeText(link)}. Du findest ihn auch unter Einstellungen → Export.", $"The link {SharedLinks.LifeText(link)}. You can also find it under Settings → Export.");
        Show(ResultPanel);
        Copy();
    }

    /// <summary>Startet, beim allerersten Mal kommt erst der Hinweis.</summary>
    public void Start()
    {
        if (App.Settings.LinkNoticeAccepted)
        {
            StartRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        NoticeHint.Text = Hours == ClipUploader.Forever
            ? Tr("Mit „Für immer“ bekommst du ihn danach nicht mehr gelöscht.", "With “Forever”, you can't delete it afterwards.")
            : Tr("Er verschwindet nach der gewählten Zeit von selbst, früher löschen geht nicht.", "It disappears by itself after the time you chose, you can't delete it earlier.");
        Show(NoticePanel);
    }

    private void Show(FrameworkElement panel)
    {
        ChoosePanel.Visibility = panel == ChoosePanel ? Visibility.Visible : Visibility.Collapsed;
        NoticePanel.Visibility = panel == NoticePanel ? Visibility.Visible : Visibility.Collapsed;
        ResultPanel.Visibility = panel == ResultPanel ? Visibility.Visible : Visibility.Collapsed;
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void Rebuild()
    {
        HourChips.Children.Clear();
        foreach (var hours in ClipUploader.Hours)
        {
            HourChips.Children.Add(Chip(ClipUploader.Label(hours), hours == Hours, () =>
            {
                App.Settings.LinkHours = hours;
                SharedLinks.Save();
                SelectHours(hours);
            }));
        }

        HourHint.Text = Hours == ClipUploader.Forever
            ? Tr("Höchstens 200 MB, größere Clips macht Clippy passend. Lässt sich danach nicht mehr löschen.", "200 MB at most, Clippy shrinks larger clips to fit. Can't be deleted afterwards.")
            : Tr("Höchstens 1 GB, größere Clips macht Clippy passend. Danach ist der Clip von selbst weg.", "1 GB at most, Clippy shrinks larger clips to fit. After that time the clip is gone by itself.");

        QualityPanel.Visibility = _exportedText != null ? Visibility.Visible : Visibility.Collapsed;
        QualityChips.Children.Clear();
        if (_exportedText != null)
        {
            QualityChips.Children.Add(Chip(Tr($"Wie exportiert, {_exportedText}", $"As exported, {_exportedText}"), !FullQuality, () => SelectQuality(false)));
            QualityChips.Children.Add(Chip(Tr($"Volle Qualität, {_fullText}", $"Full quality, {_fullText}"), FullQuality, () => SelectQuality(true)));
        }
    }

    private void SelectQuality(bool full)
    {
        App.Settings.LinkFullQuality = full;
        SharedLinks.Save();
        Rebuild();
    }

    private Button Chip(string text, bool active, Action click)
    {
        var chip = new Button
        {
            Content = text,
            Style = (Style)FindResource(active ? "ChipButtonActive" : "ChipButton"),
            Margin = new Thickness(0, 0, 6, 8),
        };
        chip.Click += (_, _) => click();
        return chip;
    }

    private void Copy() =>
        ResultTitle.Text = _link != null && SharedLinks.Copy(_link) 
            ? Tr("✓ Link ist kopiert", "✓ Link copied")
            : Tr("✓ Link ist fertig (Kopieren hat nicht geklappt)", "✓ Link is ready (copying didn't work)");

    private void Start_Click(object sender, RoutedEventArgs e) => Start();

    private void Accept_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.LinkNoticeAccepted = true;
        SharedLinks.Save();
        StartRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Back_Click(object sender, RoutedEventArgs e) => ShowChoose();

    private void Copy_Click(object sender, RoutedEventArgs e) => Copy();

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (_link != null)
        {
            SharedLinks.Open(_link);
        }
    }
}
