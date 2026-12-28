using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ClipManager.Core.Editing;
using ClipManager.Core.Export;
using Wpf.Ui.Controls;

namespace ClipManager.Editor;

/// <summary>
/// Karte „Discord-Sound“ über der Zeitleiste: Name, Länge, anhören, fertige MP3 zum Speichern oder Rausziehen.
/// Zeigt nur an und meldet Klicks, gerechnet wird im Editor (EditorView.DiscordSound.cs).
/// </summary>
public partial class DiscordSoundCard : UserControl
{
    private static readonly Brush Good = Frozen(Color.FromRgb(0x45, 0xD4, 0x83));
    private static readonly Brush AtLimit = Frozen(Color.FromRgb(0xF2, 0xD0, 0x4B));
    private static readonly Brush NoteFill = Frozen(Color.FromArgb(0x29, 0x4C, 0xD0, 0x7D));
    private static readonly Brush NoteColor = Frozen(Color.FromRgb(0xC6, 0xF3, 0xD6));
    private static readonly Brush ProblemFill = Frozen(Color.FromArgb(0x29, 0xFF, 0x6B, 0x6B));
    private static readonly Brush ProblemColor = Frozen(Color.FromRgb(0xFF, 0xC9, 0xC4));

    private Point? _dragStart;
    private bool _usable;
    private bool _busy;

    public DiscordSoundCard()
    {
        InitializeComponent();
        NameBox.MaxLength = DiscordSound.MaxNameLength;
        SetBusy(false);
        SetListening(false);
    }

    public event EventHandler? CloseRequested;

    /// <summary>„Anhören“ oder „Stopp“.</summary>
    public event EventHandler? ListenRequested;

    public event EventHandler? MakeRequested;

    public event EventHandler? AgainRequested;

    public event EventHandler? SaveAsRequested;

    /// <summary>Die fertige Datei wird gezogen (der Editor startet das eigentliche Ziehen).</summary>
    public event EventHandler? DragRequested;

    public bool IsDone { get; private set; }

    public string SoundName
    {
        get => NameBox.Text;
        set => NameBox.Text = value;
    }

    public void ShowSetup()
    {
        IsDone = false;
        SetupPanel.Visibility = Visibility.Visible;
        DonePanel.Visibility = Visibility.Collapsed;
        ShowNote(null);
    }

    /// <param name="seconds">Länge im fertigen Sound (ohne Rausgeschnittenes, mit Zeitlupe). 0 = alles rausgeschnitten.</param>
    public void SetRange(string track, TimeRange range, double seconds)
    {
        RangeInfo.Text = Tr($"{TimeText.Format(range.Start)} bis {TimeText.Format(range.End)} · {track}",
            $"{TimeText.Format(range.Start)} to {TimeText.Format(range.End)} · {track}");
        _usable = seconds > 0;
        LengthText.Text = _usable ? SnapshotTexts.Length(seconds) : Tr("Nichts zu hören", "Nothing to hear");
        (FitText.Text, FitText.Foreground) = !_usable ? ("", Good)
            : seconds >= DiscordSound.MaxSeconds - 0.02 ? (Tr("Länger erlaubt Discord nicht", "Discord allows no more"), AtLimit)
            : (Tr("Passt für Discord", "Fits Discord"), Good);
        DetailText.Text = _usable
            ? Tr("MP3 · Lautstärke wird angepasst, damit er nicht viel lauter oder leiser ist als andere Sounds",
                "MP3 · The volume is adjusted so it isn't much louder or quieter than other sounds")
            : Tr("Diese Stelle ist rausgeschnitten. Zieh den grünen Bereich woanders hin.",
                "This part is cut out. Drag the green section somewhere else.");
        UpdateButtons();
    }

    /// <summary>Wird gerade gerechnet (meist unter einer Sekunde, mit Plugins länger).</summary>
    public void SetBusy(bool busy)
    {
        _busy = busy;
        MakeButton.Content = busy ? Tr("Moment …", "One moment …") : Tr("Sound machen", "Make sound");
        UpdateButtons();
    }

    public void SetListening(bool on)
    {
        foreach (var button in new[] { ListenButton, ListenAgainButton })
        {
            button.Content = on ? Tr("Stopp", "Stop") : Tr("Anhören", "Listen");
            button.Icon = new SymbolIcon { Symbol = on ? SymbolRegular.Stop24 : SymbolRegular.Play24 };
        }
    }

    public void ShowDone(string file, string info)
    {
        IsDone = true;
        FileText.Text = Path.GetFileName(file);
        FileText.ToolTip = FileText.Text;
        DoneInfo.Text = info;
        SetupPanel.Visibility = Visibility.Collapsed;
        DonePanel.Visibility = Visibility.Visible;
        ShowNote(null);
    }

    /// <summary>Kurze Meldung unten (grün, bei <paramref name="problem"/> rot).</summary>
    public void ShowNote(string? text, bool problem = false)
    {
        NoteText.Text = text ?? "";
        NoteText.Foreground = problem ? ProblemColor : NoteColor;
        NoteBox.Background = problem ? ProblemFill : NoteFill;
        NoteBox.Visibility = text != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateButtons() => MakeButton.IsEnabled = ListenButton.IsEnabled = _usable && !_busy;

    // Im Namensfeld kommen die Tasten nicht beim Editor an: Enter und Esc deshalb hier.
    private void Card_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
        else if (e.Key == Key.Enter && NameBox.IsKeyboardFocusWithin && MakeButton.IsEnabled)
        {
            e.Handled = true;
            MakeRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    private void Listen_Click(object sender, RoutedEventArgs e) => ListenRequested?.Invoke(this, EventArgs.Empty);

    private void Make_Click(object sender, RoutedEventArgs e) => MakeRequested?.Invoke(this, EventArgs.Empty);

    private void Again_Click(object sender, RoutedEventArgs e) => AgainRequested?.Invoke(this, EventArgs.Empty);

    private void SaveAs_Click(object sender, RoutedEventArgs e) => SaveAsRequested?.Invoke(this, EventArgs.Empty);

    private void Drag_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => _dragStart = e.GetPosition(this);

    private void Drag_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragStart is not { } start)
        {
            _dragStart = null;
            return;
        }

        var delta = e.GetPosition(this) - start;
        if (Math.Abs(delta.X) >= SystemParameters.MinimumHorizontalDragDistance
            || Math.Abs(delta.Y) >= SystemParameters.MinimumVerticalDragDistance)
        {
            _dragStart = null;
            DragRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
