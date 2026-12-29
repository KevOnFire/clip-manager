using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ClipManager.Editor;

/// <summary>
/// Meldung unten rechts im Video nach dem Kamera-Knopf: Vorschaubild zum Ziehen, Speichern, PNG oder JPG.
/// Zeigt nur an und meldet Klicks, das Bild selbst holt der Editor (EditorView.Still.cs).
/// </summary>
public partial class StillToast : UserControl
{
    private static readonly Brush HintColor = Frozen(0xD0, 0xD0, 0xD6);
    private static readonly Brush ErrorColor = Frozen(0xFF, 0x9A, 0x90);
    private Point? _dragStart;

    public StillToast()
    {
        InitializeComponent();
    }

    public event EventHandler? SaveRequested;

    public event EventHandler? SaveAsRequested;

    public event EventHandler? CloseRequested;

    /// <summary>Das Vorschaubild wird gezogen (der Editor startet das eigentliche Ziehen).</summary>
    public event EventHandler? DragRequested;

    /// <summary>Umgeschaltet: true = JPG, false = PNG.</summary>
    public event EventHandler<bool>? FormatChanged;

    /// <summary>Knöpfe und Ziehen gehen erst, wenn das Bild da ist.</summary>
    private bool Ready
    {
        set
        {
            SaveButton.IsEnabled = value;
            SaveAsButton.IsEnabled = value;
            Thumb.IsHitTestVisible = value;
            DragLabel.Visibility = value ? Visibility.Visible : Visibility.Hidden;
        }
    }

    /// <summary>„Speichern“ zeigen (beim Bereich ist das Bild schon gespeichert).</summary>
    public bool CanSave
    {
        set => SaveButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetFormat(bool jpg)
    {
        PngOption.IsChecked = !jpg;
        JpgOption.IsChecked = jpg;
    }

    /// <summary>Bild wird gerade geholt.</summary>
    public void ShowBusy(string info)
    {
        ThumbImage.ImageSource = null;
        Show(Tr("Hole das Bild …", "Getting the image …"), "", info, check: false, ready: false);
    }

    public void ShowDone(string title, string hint, string info, ImageSource? image)
    {
        if (image != null)
        {
            ThumbImage.ImageSource = image;
        }

        Show(title, hint, info, check: true, ready: true);
    }

    /// <summary>Etwas hat nicht geklappt. <paramref name="usable"/>: das Bild ist trotzdem da (nur Kopieren/Speichern ging nicht).</summary>
    public void ShowProblem(string title, string text, bool usable)
    {
        Show(title, text, InfoText.Text, check: false, ready: usable);
        HintText.Foreground = ErrorColor;
    }

    public void SetInfo(string info) => InfoText.Text = info;

    private void Show(string title, string hint, string info, bool check, bool ready)
    {
        TitleText.Text = title;
        CheckIcon.Visibility = check ? Visibility.Visible : Visibility.Collapsed;
        HintText.Text = hint;
        HintText.Foreground = HintColor;
        HintText.Visibility = hint.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        InfoText.Text = info;
        Ready = ready;
    }

    private void Save_Click(object sender, RoutedEventArgs e) => SaveRequested?.Invoke(this, EventArgs.Empty);

    private void SaveAs_Click(object sender, RoutedEventArgs e) => SaveAsRequested?.Invoke(this, EventArgs.Empty);

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    private void Format_Click(object sender, RoutedEventArgs e) => FormatChanged?.Invoke(this, JpgOption.IsChecked == true);

    private void Thumb_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => _dragStart = e.GetPosition(this);

    private void Thumb_MouseMove(object sender, MouseEventArgs e)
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

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
