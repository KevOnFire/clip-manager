using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ClipManager.Core;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;

namespace ClipManager.Recording;

/// <summary>
/// Einrichtungs-Assistent für die Aufnahme ohne OBS: erst die drei Schritte aus
/// <see cref="RecordingSetupPanel"/>, am Ende ein Test-Clip.
/// </summary>
public partial class RecordingSetupWindow : FluentWindow
{
    private const int LastStep = 3;
    private static readonly Brush Green = Frozen(0x43, 0xD9, 0xA3), Yellow = Frozen(0xFF, 0xC2, 0x4A), Red = Frozen(0xFF, 0x5C, 0x6C);

    private readonly bool _stopObsAutostart;
    private readonly DispatcherTimer _stateTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private int _step;
    private bool _applying;

    /// <param name="stopObsAutostart">OBS beim Umschalten nicht mehr mit Windows starten.</param>
    public RecordingSetupWindow(bool stopObsAutostart = false)
    {
        InitializeComponent();
        _stopObsAutostart = stopObsAutostart;
        Steps.Height = Math.Clamp(SystemParameters.WorkArea.Height - 220, 300, 560);

        _stateTimer.Tick += (_, _) => ShowState();
        ShowStep(0);
    }

    /// <summary>Eingerichtet, Clippy nimmt jetzt selbst auf.</summary>
    public bool Applied { get; private set; }

    /// <summary>Hinweis, wenn beim Umschalten etwas nicht ging.</summary>
    public string? Hint { get; private set; }

    // ---------- Schritte ----------

    private void ShowStep(int step)
    {
        _step = step;
        foreach (var (index, chip) in new[] { Chip0, Chip1, Chip2, Chip3 }.Index())
        {
            chip.SetResourceReference(Border.BorderBrushProperty, index == step ? "AccentFillColorDefaultBrush" : "ControlStrokeColorDefaultBrush");
            var text = (TextBlock)chip.Child;
            text.Opacity = index <= step ? 1 : 0.6;
            text.FontWeight = index == step ? FontWeights.SemiBold : FontWeights.Normal;
        }

        Steps.ScrollToTop();
        Panel.ShowStep(step);
        Panel.Visibility = step < LastStep ? Visibility.Visible : Visibility.Collapsed;
        Step3.Visibility = step == LastStep ? Visibility.Visible : Visibility.Collapsed;
        if (step == LastStep)
        {
            ShowSummary();
        }

        ShowButtons();
    }

    private void ShowButtons()
    {
        BackButton.Visibility = _step > 0 && !Applied ? Visibility.Visible : Visibility.Hidden;
        CancelButton.Visibility = Applied ? Visibility.Collapsed : Visibility.Visible;
        NextButton.Content = Applied ? Tr("Fertig", "Done") : _step < LastStep ? Tr("Weiter", "Next") : OwnRecorder.IsOn ? Tr("Übernehmen", "Apply") : Tr("Aufnahme einschalten",
            "Turn on recording");
    }

    private void ShowSummary()
    {
        DoneTitle.Text = Tr("Alles richtig so?", "Everything correct?");
        DoneHint.Text = OwnRecorder.IsOn ? Tr("Filter und Lautstärken aus dem Mixer bleiben, wie sie sind.",
            "Filters and volumes from the mixer stay as they are.")
            : Tr("Danach nimmt Clippy im Hintergrund auf und startet auch mit Windows. Du erkennst es am kleinen Symbol neben der Uhr. Es geht nichts ins Internet.",
                "After this, Clippy records in the background and also starts with Windows. You can tell by the small icon next to the clock. " +
                "Nothing is sent to the internet.");
        Panel.Describe(Summary, _stopObsAutostart);
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;
        ShowStep(_step - 1);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private async void Next_Click(object sender, RoutedEventArgs e)
    {
        if (Applied)
        {
            Close();
        }
        else if (_step < LastStep)
        {
            ShowStep(_step + 1);
        }
        else
        {
            await ApplyAsync();
        }
    }

    private async Task ApplyAsync()
    {
        NextButton.IsEnabled = BackButton.IsEnabled = CancelButton.IsEnabled = false;
        ErrorText.Visibility = Visibility.Collapsed;
        _applying = true;
        try
        {
            Hint = await Panel.ApplyAsync(_stopObsAutostart);
            Applied = true;
            StartTest();
        }
        catch (Exception ex)
        {
            Log.Error("Aufnahme einrichten", ex);
            ErrorText.Text = Tr("Das hat nicht geklappt: ", "That didn't work: ") + ex.Message;
            ErrorText.Visibility = Visibility.Visible;
        }
        finally
        {
            _applying = false;
            NextButton.IsEnabled = BackButton.IsEnabled = CancelButton.IsEnabled = true;
            ShowButtons();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_applying)
        {
            // Mittendrin zumachen ginge schief: Die Aufnahme ginge trotzdem an, und die Seite dahinter wüsste nichts davon
            e.Cancel = true;
        }
        else if (_testing is not null)
        {
            // Läuft der Test-Clip noch, erst alles zurückstellen
            e.Cancel = true;
            _closeAfterTest = true;
            _testing.Cancel();
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _stateTimer.Stop();
        Panel.Stop();
        if (_link is not null && OwnRecorder.Link == _link)
        {
            OwnRecorder.Link = null;
            _ = _link.DisposeAsync().AsTask();
        }

        base.OnClosed(e);
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
