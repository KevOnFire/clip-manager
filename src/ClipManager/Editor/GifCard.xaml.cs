using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClipManager.Core.Editing;
using ClipManager.Core.Export;
using ClipManager.Core.Media;

namespace ClipManager.Editor;

/// <summary>Was die GIF-Karte gerade zeigt.</summary>
public enum GifStep
{
    Setup,
    Busy,
    Done,
}

/// <summary>
/// Karte „GIF aus dieser Stelle“ über der Zeitleiste: einstellen, Fortschritt, fertiges GIF zum Reinziehen.
/// Zeigt nur an und meldet Klicks, gerechnet wird im Editor (EditorView.Gif.cs).
/// </summary>
public partial class GifCard : UserControl
{
    private static readonly Brush Good = Frozen(Color.FromRgb(0x4C, 0xD0, 0x7D));
    private static readonly Brush Tight = Frozen(Color.FromRgb(0xF2, 0xD0, 0x4B));
    private static readonly Brush Bad = Frozen(Color.FromRgb(0xFF, 0x6B, 0x6B));
    private static readonly Brush ShrinkColor = Frozen(Color.FromRgb(0xFF, 0xD2, 0x7A));
    private static readonly Brush TooBigColor = Frozen(Color.FromRgb(0xFF, 0x9A, 0x90));
    private static readonly Brush NoteFill = Frozen(Color.FromArgb(0x29, 0x4C, 0xD0, 0x7D));
    private static readonly Brush NoteColor = Frozen(Color.FromRgb(0xC6, 0xF3, 0xD6));
    private static readonly Brush ProblemFill = Frozen(Color.FromArgb(0x29, 0xFF, 0x6B, 0x6B));
    private static readonly Brush ProblemColor = Frozen(Color.FromRgb(0xFF, 0xC9, 0xC4));

    // Fertiges GIF in Schleife: Windows zeigt von einem GIF sonst nur das erste Bild.
    private readonly DispatcherTimer _loop = new(DispatcherPriority.Render);
    private readonly Stopwatch _loopClock = new();
    private GifPreview? _preview;
    private int _shownFrame = -1;
    private Point? _dragStart;

    public GifCard()
    {
        InitializeComponent();
        foreach (var width in GifPlanner.Widths)
        {
            WidthOptions.Children.Add(Option(width == 0 ? "Original" : width.ToString(), width));
        }

        foreach (var fps in GifPlanner.FpsChoices)
        {
            FpsOptions.Children.Add(Option(fps.ToString("0"), fps));
        }

        _loop.Tick += (_, _) => ShowLoopFrame();
        IsVisibleChanged += (_, _) => UpdateLoop();
        Unloaded += (_, _) => _loop.Stop();
        Loaded += (_, _) => UpdateLoop();
    }

    public event EventHandler? CloseRequested;

    /// <summary>Größe, Bilder/s oder der Discord-Haken wurden geändert.</summary>
    public event EventHandler? OptionsChanged;

    /// <summary>− oder + am Bereich: Edge −1 = Anfang, 1 = Ende, Direction −1 = früher, 1 = später.</summary>
    public event EventHandler<(int Edge, int Direction)>? RangeStepRequested;

    public event EventHandler? StartRequested;

    public event EventHandler? CancelRequested;

    public event EventHandler? CopyRequested;

    public event EventHandler? SaveAsRequested;

    public event EventHandler? ExplorerRequested;

    /// <summary>Das fertige GIF wird gezogen (der Editor startet das eigentliche Ziehen).</summary>
    public event EventHandler? DragRequested;

    /// <summary>„Nochmal anpassen“: zurück zum Einstellen.</summary>
    public event EventHandler? AgainRequested;

    public GifStep Step { get; private set; }

    /// <summary>Gewählte Breite in Pixeln, 0 = Original.</summary>
    public int SelectedWidth => Selected(WidthOptions) is int width ? width : 480;

    public double SelectedFps => Selected(FpsOptions) is double fps ? fps : 15;

    public bool FitDiscord => FitCheck.IsChecked == true;

    // ---------- 1. Einstellen ----------

    public void SetOptions(int width, double fps, bool fitDiscord)
    {
        Select(WidthOptions, width, 480);
        Select(FpsOptions, fps, 15.0);
        FitCheck.IsChecked = fitDiscord;
    }

    public void ShowSetup()
    {
        Show(GifStep.Setup);
        SetPreview(null, null);
    }

    /// <param name="seconds">Länge im fertigen GIF (ohne Rausgeschnittenes, mit Zeitlupe).</param>
    public void SetRange(TimeRange range, double seconds)
    {
        var (start, end) = (TimeText.Format(range.Start), TimeText.Format(range.End));
        StartText.Text = start;
        EndText.Text = end;
        RangeInfo.Text = Tr($"{start} – {end} · {SnapshotTexts.Length(seconds)} · ohne Ton",
            $"{start} – {end} · {SnapshotTexts.Length(seconds)} · no audio");
        WarnText.Visibility = seconds > ClipSelection.WarnSeconds && seconds <= ClipSelection.MaxSeconds ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Bis zu dieser Größe zeigt Discord das GIF an (Text am Haken).</summary>
    public void SetLimit(double limitMb) => FitCheck.Content = Tr($"Immer passend für Discord machen (bis {limitMb:0.#} MB)",
        $"Always make it fit Discord (up to {limitMb:0.#} MB)");

    /// <summary>Voraussichtliche Größe zeigen. <paramref name="limitMb"/> = bis hierhin zeigt Discord das GIF.</summary>
    public void SetEstimate(GifEstimate estimate, double limitMb, bool withoutNitro)
    {
        var limit = $"{limitMb:0.#} MB";
        SizeText.Text = $"≈ {SnapshotTexts.Size(estimate.Bytes)}";
        (FitText.Text, FitText.Foreground) = estimate.Fit switch
        {
            GifFit.TooBig => (Tr("Zu groß", "Too big"), Bad),
            GifFit.Tight => (Tr("Knapp, passt", "Tight, but fits"), Tight),
            _ => (Tr("Passt für Discord", "Fits Discord"), Good),
        };
        FitBar.Background = FitText.Foreground;
        SetBar(FitFill, FitRest, estimate.Share);
        FitDetail.Text = Tr($"{SnapshotTexts.Dimensions(estimate.Size)} · Discord{(withoutNitro ? " ohne Nitro" : "")}: bis {limit}",
            $"{SnapshotTexts.Dimensions(estimate.Size)} · Discord{(withoutNitro ? " without Nitro" : "")}: up to {limit}");
        if (estimate.Fit == GifFit.TooBig)
        {
            ShowHint(Tr($"Zu groß für Discord ({limit}). Hilft: {(SelectedWidth is 0 or > 480 ? "kleiner (480), " : "")}weniger Bilder/s oder kürzer.",
                $"Too big for Discord ({limit}). What helps: {(SelectedWidth is 0 or > 480 ? "smaller (480), " : "")}fewer frames/s or shorter."), TooBigColor);
        }
        else if (estimate.Shrunk)
        {
            ShowHint(Tr($"Wäre zu groß für {limit}. Clippy macht es von selbst kleiner: etwa {estimate.Size.Width} px, {SnapshotTexts.Fps(estimate.Size.Fps)}.",
                $"Would be too big for {limit}. Clippy makes it smaller by itself: about {estimate.Size.Width} px, " +
                $"{SnapshotTexts.Fps(estimate.Size.Fps)}."), ShrinkColor);
        }
        else
        {
            ShowHint(null, ShrinkColor);
        }

        StartButton.IsEnabled = true;
    }

    /// <summary>Aus diesem Bereich geht kein GIF (alles rausgeschnitten, zu lang).</summary>
    public void SetBlocked(string title, string text)
    {
        SizeText.Text = title;
        FitText.Text = "";
        SetBar(FitFill, FitRest, 0);
        FitDetail.Text = text;
        ShowHint(null, ShrinkColor);
        StartButton.IsEnabled = false;
    }

    private void ShowHint(string? text, Brush color)
    {
        FitHint.Text = text ?? "";
        FitHint.Foreground = color;
        FitHint.Visibility = text != null ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- 2. Wird gemacht ----------

    public void ShowBusy()
    {
        Show(GifStep.Busy);
        SetPreview(null, null);
    }

    public void SetProgress(double fraction, string title, string detail)
    {
        fraction = Math.Clamp(fraction, 0, 1);
        BusyText.Text = title;
        PercentText.Text = $"{Math.Round(fraction * 100):0} %";
        BusyDetail.Text = detail;
        SetBar(BusyFill, BusyRest, fraction);
    }

    // ---------- 3. Fertig ----------

    /// <param name="file">Das fertige GIF (Name und Ersatzbild, falls <paramref name="preview"/> fehlt).</param>
    public void ShowDone(string file, string info, GifPreview? preview)
    {
        FileText.Text = Path.GetFileName(file);
        FileText.ToolTip = FileText.Text;
        DoneInfo.Text = info;
        ShowNote(null);
        Show(GifStep.Done);
        SetPreview(preview, file);
    }

    /// <summary>Kurze Meldung unter den Knöpfen (grün, bei <paramref name="problem"/> rot).</summary>
    public void ShowNote(string? text, bool problem = false)
    {
        NoteText.Text = text ?? "";
        NoteText.Foreground = problem ? ProblemColor : NoteColor;
        NoteBox.Background = problem ? ProblemFill : NoteFill;
        NoteBox.Visibility = text != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetPreview(GifPreview? preview, string? file)
    {
        _preview = preview;
        _shownFrame = -1;
        LoopImage.ImageSource = null;
        if (preview != null)
        {
            _loopClock.Restart();
            ShowLoopFrame();
        }
        else if (file != null)
        {
            LoopImage.ImageSource = Load(image => image.UriSource = new Uri(file));
        }

        UpdateLoop();
    }

    private void UpdateLoop()
    {
        if (_preview is { Frames.Count: > 1, Fps: > 0 } preview && IsVisible)
        {
            _loop.Interval = TimeSpan.FromSeconds(0.5 / preview.Fps);
            _loop.Start();
        }
        else
        {
            _loop.Stop();
        }
    }

    private void ShowLoopFrame()
    {
        if (_preview is not { Frames.Count: > 0 } preview)
        {
            return;
        }

        var index = preview.IndexAt(_loopClock.Elapsed.TotalSeconds);
        if (index != _shownFrame)
        {
            _shownFrame = index;
            LoopImage.ImageSource = Load(image => image.StreamSource = new MemoryStream(preview.Frames[index]));
        }
    }

    private static BitmapImage? Load(Action<BitmapImage> source)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            source(image);
            if (image.UriSource != null)
            {
                // Gleicher Name, neues GIF: nicht das alte Bild nehmen (geht nur bei Dateien, sonst stürzt EndInit ab)
                image.CreateOptions |= BitmapCreateOptions.IgnoreImageCache;
            }

            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException)
        {
            return null;
        }
    }

    // ---------- Klicks ----------

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    private void Options_Click(object sender, RoutedEventArgs e) => OptionsChanged?.Invoke(this, EventArgs.Empty);

    private void StartEarlier_Click(object sender, RoutedEventArgs e) => RangeStepRequested?.Invoke(this, (-1, -1));

    private void StartLater_Click(object sender, RoutedEventArgs e) => RangeStepRequested?.Invoke(this, (-1, 1));

    private void EndEarlier_Click(object sender, RoutedEventArgs e) => RangeStepRequested?.Invoke(this, (1, -1));

    private void EndLater_Click(object sender, RoutedEventArgs e) => RangeStepRequested?.Invoke(this, (1, 1));

    private void Start_Click(object sender, RoutedEventArgs e) => StartRequested?.Invoke(this, EventArgs.Empty);

    private void Cancel_Click(object sender, RoutedEventArgs e) => CancelRequested?.Invoke(this, EventArgs.Empty);

    private void Copy_Click(object sender, RoutedEventArgs e) => CopyRequested?.Invoke(this, EventArgs.Empty);

    private void SaveAs_Click(object sender, RoutedEventArgs e) => SaveAsRequested?.Invoke(this, EventArgs.Empty);

    private void Explorer_Click(object sender, RoutedEventArgs e) => ExplorerRequested?.Invoke(this, EventArgs.Empty);

    private void Again_Click(object sender, MouseButtonEventArgs e) => AgainRequested?.Invoke(this, EventArgs.Empty);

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

    // ---------- Kleinkram ----------

    private void Show(GifStep step)
    {
        Step = step;
        SetupPanel.Visibility = step == GifStep.Setup ? Visibility.Visible : Visibility.Collapsed;
        BusyPanel.Visibility = step == GifStep.Busy ? Visibility.Visible : Visibility.Collapsed;
        DonePanel.Visibility = step == GifStep.Done ? Visibility.Visible : Visibility.Collapsed;
    }

    private RadioButton Option(string text, object value)
    {
        var option = new RadioButton { Content = text, Tag = value, Style = (Style)FindResource("SnapSegment") };
        option.Click += Options_Click;
        return option;
    }

    private static object? Selected(Panel options) =>
        options.Children.OfType<RadioButton>().FirstOrDefault(o => o.IsChecked == true)?.Tag;

    private static void Select(Panel options, object value, object fallback)
    {
        var all = options.Children.OfType<RadioButton>().ToList();
        var chosen = all.FirstOrDefault(o => o.Tag.Equals(value)) ?? all.First(o => o.Tag.Equals(fallback));
        chosen.IsChecked = true;
    }

    private static void SetBar(ColumnDefinition fill, ColumnDefinition rest, double share)
    {
        share = Math.Clamp(share, 0, 1);
        fill.Width = new GridLength(share, GridUnitType.Star);
        rest.Width = new GridLength(1 - share, GridUnitType.Star);
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
