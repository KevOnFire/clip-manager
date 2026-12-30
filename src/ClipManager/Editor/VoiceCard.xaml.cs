using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ClipManager.Core.Editing;
using ClipManager.Core.Export;
using ClipManager.Core.Settings;
using ClipManager.ObsSetup;
using ClipManager.Views;
using Wpf.Ui.Controls;

namespace ClipManager.Editor;

public enum VoiceStep
{
    /// <summary>Mikro in der Mitte, noch nichts aufgenommen.</summary>
    Start,

    /// <summary>Zählt runter oder nimmt auf.</summary>
    Recording,

    /// <summary>Anhören und bearbeiten.</summary>
    Edit,
}

/// <summary>
/// Karte „Sprachaufnahme“ über der Zeitleiste. Zeigt an, bearbeitet die Stellen (<see cref="VoiceEdit"/>) und meldet Klicks;
/// Mikro, Clip und Einfügen macht der Editor (EditorView.Voice.cs).
/// </summary>
public partial class VoiceCard : UserControl
{
    private static readonly Brush Red = Frozen(0xE6, 0x2F, 0x4A);

    private VoiceSettings _settings = new();
    private VoiceEdit? _edit;
    private bool _filling;
    private bool _dbRemembered;
    private double _level;

    public VoiceCard()
    {
        InitializeComponent();
        Wave.Pressed += (_, _) => StopRequested?.Invoke(this, EventArgs.Empty);
        Wave.PartResized += (_, _) => ShowLength();
        Wave.SelectionChanged += (_, _) => ShowPart();
        ApplyStep(animate: false);
    }

    public event EventHandler? CloseRequested;

    /// <summary>Aufnehmen (auch „Nochmal aufnehmen“).</summary>
    public event EventHandler? RecordRequested;

    /// <summary>Aufnahme fertig.</summary>
    public event EventHandler? FinishRequested;

    public event EventHandler? PlayRequested;

    /// <summary>Anhören aufhören.</summary>
    public event EventHandler? StopRequested;

    public event EventHandler? InsertRequested;

    /// <summary>„Letzte Aufnahme“ wieder öffnen.</summary>
    public event EventHandler? ResumeRequested;

    /// <summary>Am Titel gezogen, um so viel.</summary>
    public event EventHandler<Vector>? Dragged;

    /// <summary>Mikro oder ein Haken geändert (steht schon in den Einstellungen).</summary>
    public event EventHandler? OptionsChanged;

    public VoiceStep Step { get; private set; }

    public bool IsPlaying { get; private set; }

    /// <summary>Die Mikro-Liste ist aufgeklappt, sie braucht dann die Tasten.</summary>
    public bool IsChoosing => MicBox.IsDropDownOpen;

    public bool DuckClip
    {
        get => DuckCheck.IsChecked == true;
        set => DuckCheck.IsChecked = value;
    }

    // ---------- Schritte ----------

    /// <param name="waiting">Länge der Aufnahme, die noch nicht eingefügt ist, null = keine da.</param>
    public void ShowStart(VoiceSettings settings, string info, double? waiting)
    {
        _settings = settings;
        _filling = true;
        CountdownCheck.IsChecked = settings.Countdown;
        HearCheck.IsChecked = settings.HearClip;
        var mics = ObsInstall.Microphones().Where(m => m.Id != null).ToList();
        MicBox.ItemsSource = mics;
        MicBox.SelectedItem = mics.FirstOrDefault(m => m.Id == settings.Mic) ?? mics.FirstOrDefault();
        _filling = false;
        InfoText.Text = info;
        MainButton.IsEnabled = true;
        SetStep(VoiceStep.Start);
        ResumeButton.Visibility = waiting == null ? Visibility.Collapsed : Visibility.Visible;
        ResumeButton.Content = Tr($"Letzte Aufnahme ({SnapshotTexts.Length(waiting ?? 0)})", $"Last recording ({SnapshotTexts.Length(waiting ?? 0)})");
    }

    public void ShowRecording()
    {
        InfoText.Text = "";
        ClockText.Text = "0:00";
        _level = 0;
        MainButton.IsEnabled = true;
        SetStep(VoiceStep.Recording);
    }

    /// <param name="inserted">Schon im Clip: der Knopf heißt dann „Übernehmen“.</param>
    public void ShowEdit(float[] samples, VoiceEdit edit, string info, bool inserted)
    {
        _edit = edit;
        InfoText.Text = info;
        SetInserted(inserted);
        MainButton.IsEnabled = true;
        Wave.Load(samples, edit);
        SetPlaying(false);
        SetStep(VoiceStep.Edit);
        ShowPart();
    }

    public void SetInserted(bool inserted) => InsertButton.Content = inserted ? Tr("Übernehmen", "Apply") : Tr("Einfügen", "Insert");

    /// <summary>Meldung unten, null = weg.</summary>
    public void ShowNote(string? text)
    {
        NoteText.Text = text ?? "";
        NoteBox.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Wird gerade fertig gerechnet.</summary>
    public void SetBusy(bool busy) => MainButton.IsEnabled = InsertButton.IsEnabled = AgainButton.IsEnabled = !busy;

    private void SetStep(VoiceStep step)
    {
        var changed = Step != step;
        Step = step;
        ApplyStep(changed && Motion.Enabled && IsVisible);
    }

    private void ApplyStep(bool animate)
    {
        static Visibility If(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
        ShowNote(null);
        HintText.Visibility = StartPanel.Visibility = If(Step == VoiceStep.Start);
        Clock.Visibility = RecordingText.Visibility = If(Step == VoiceStep.Recording);
        Wave.Visibility = EditPanel.Visibility = If(Step == VoiceStep.Edit);
        CountText.Visibility = ResumeButton.Visibility = Visibility.Collapsed;
        if (Step == VoiceStep.Recording)
        {
            MainButton.Background = Red;
            Ring.Fill = Red;
        }
        else
        {
            MainButton.SetResourceReference(BackgroundProperty, "AccentButtonBackground");
            Ring.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentButtonBackground");
        }

        ShowMainIcon();

        // Das Mikro rutscht mit etwas Schwung nach links und wird kleiner
        var left = Step != VoiceStep.Start;
        Glide(MicShift, TranslateTransform.XProperty, left ? -((Width - 34) / 2 - 34) : 0, 0.55);
        Glide(MicScale, ScaleTransform.ScaleXProperty, left ? 0.74 : 1, 0.45);
        Glide(MicScale, ScaleTransform.ScaleYProperty, left ? 0.74 : 1, 0.45);
        Bars.BeginAnimation(OpacityProperty, new DoubleAnimation(Step == VoiceStep.Recording ? 1 : 0, TimeSpan.FromSeconds(animate && Step == VoiceStep.Recording ? 0.35 : 0))
        {
            BeginTime = TimeSpan.FromSeconds(animate && Step == VoiceStep.Recording ? 0.2 : 0),
        });
        if (animate && Step == VoiceStep.Edit)
        {
            Motion.FadeIn(Wave, fromY: 0, durationMs: 260);
        }

        Breathe(Step == VoiceStep.Start && Motion.Enabled);
        ClockDot.BeginAnimation(OpacityProperty, Step == VoiceStep.Recording && Motion.Enabled
            ? new DoubleAnimation(1, 0.2, TimeSpan.FromSeconds(0.6)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever }
            : null);

        void Glide(Animatable target, DependencyProperty property, double to, double seconds) => target.BeginAnimation(property,
            new DoubleAnimation(to, TimeSpan.FromSeconds(animate ? seconds : 0)) { EasingFunction = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut } });
    }

    /// <summary>Ring um das Mikro: ruhig atmend, solange nichts läuft, sonst stellt ihn <see cref="ShowSound"/>.</summary>
    private void Breathe(bool on)
    {
        var scale = on ? new DoubleAnimation(1, 1.3, TimeSpan.FromSeconds(1.2)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } } : null;
        RingScale.BeginAnimation(ScaleTransform.ScaleXProperty, scale);
        RingScale.BeginAnimation(ScaleTransform.ScaleYProperty, scale);
        RingScale.ScaleX = RingScale.ScaleY = 1;
    }

    private void ShowMainIcon()
    {
        MainIcon.Symbol = Step switch
        {
            VoiceStep.Recording when MainButton.IsMouseOver => SymbolRegular.Stop24,
            VoiceStep.Edit => IsPlaying ? SymbolRegular.Pause24 : SymbolRegular.Play24,
            _ => SymbolRegular.Mic24,
        };
        MainButton.ToolTip = Step switch
        {
            VoiceStep.Start => Tr("Aufnehmen", "Record"),
            VoiceStep.Recording => Tr("Fertig (Leertaste)", "Done (Space)"),
            _ => Tr("Anhören (Leertaste)", "Listen (Space)"),
        };
    }

    // ---------- Beim Aufnehmen ----------

    /// <summary>Zahl beim Runterzählen, null = weg.</summary>
    public void ShowCount(int? number)
    {
        CountText.Visibility = number == null ? Visibility.Collapsed : Visibility.Visible;
        CountText.Text = number?.ToString() ?? "";
        if (number == null || !Motion.Enabled)
        {
            return;
        }

        var scale = new ScaleTransform();
        CountText.RenderTransform = scale;
        var shrink = new DoubleAnimation(1.6, 1, TimeSpan.FromSeconds(0.45)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, shrink);
        CountText.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 0.9, TimeSpan.FromSeconds(0.2)));
    }

    /// <summary>Ein Bild vom Visualizer.</summary>
    /// <param name="bands">Höhe der Balken, null = noch still (beim Runterzählen).</param>
    /// <param name="level">Lautstärke 0..1 für den Ring ums Mikro.</param>
    /// <param name="frame">Sekunden seit dem letzten Bild.</param>
    public void ShowSound(double[]? bands, double level, double seconds, double frame)
    {
        Bars.Show(bands, frame);
        _level += (level - _level) * (level > _level ? 0.45 : 0.12);
        RingScale.ScaleX = RingScale.ScaleY = 1.06 + _level * 0.6;
        ClockText.Text = $"{(int)seconds / 60}:{(int)seconds % 60:00}";
    }

    // ---------- Bearbeiten ----------

    public void SetPlaying(bool playing)
    {
        IsPlaying = playing;
        ShowMainIcon();
        if (!playing)
        {
            Wave.ShowHead(null);
        }
    }

    /// <summary>Strich beim Anhören, Stelle in der fertigen Aufnahme.</summary>
    public void ShowPlayPosition(double seconds) => Wave.ShowHead(_edit?.ToSource(seconds));

    private void ShowLength()
    {
        var length = _edit?.OutputLength ?? 0;
        LengthText.Text = Tr($"Länge {SnapshotTexts.Length(length)}", $"Length {SnapshotTexts.Length(length)}");
        UndoButton.IsEnabled = _edit?.CanUndo == true;
        InsertButton.IsEnabled = AgainButton.IsEnabled = true;
        InsertButton.IsEnabled = MainButton.IsEnabled = Step != VoiceStep.Edit || length >= 0.1;
    }

    /// <summary>Knöpfe für die ausgewählte Stelle.</summary>
    private void ShowPart()
    {
        var part = Wave.SelectedPart;
        _dbRemembered = false;
        PartHint.Visibility = Wave.Selection == null ? Visibility.Visible : Visibility.Collapsed;
        PartPanel.Visibility = Wave.Selection == null ? Visibility.Collapsed : Visibility.Visible;
        CutButton.Content = part?.Kind == VoicePartKind.Cut ? Tr("Wieder reinnehmen", "Put back in") : Tr("Rausschneiden", "Cut out");
        MuteButton.Content = part?.Kind == VoicePartKind.Mute ? Tr("Wieder laut", "Unmute") : Tr("Stumm", "Mute");
        _filling = true;
        DbSlider.Value = part?.Kind == VoicePartKind.Volume ? part.Db : 0;
        _filling = false;
        DbText.Text = VoiceWave.DbText(DbSlider.Value);
        ShowLength();
    }

    private void Toggle(VoicePartKind kind)
    {
        if (_edit == null || Wave.Selection is not { } s)
        {
            return;
        }

        StopRequested?.Invoke(this, EventArgs.Empty);
        _edit.Remember();
        if (Wave.SelectedPart?.Kind == kind)
        {
            _edit.Clear(s.Start, s.End);
        }
        else
        {
            _edit.Set(s.Start, s.End, kind);
        }

        Wave.InvalidateVisual();
        ShowPart();
    }

    private void Cut_Click(object sender, RoutedEventArgs e) => Toggle(VoicePartKind.Cut);

    private void Mute_Click(object sender, RoutedEventArgs e) => Toggle(VoicePartKind.Mute);

    private void Db_MouseDown(object sender, MouseButtonEventArgs e) => _dbRemembered = false;

    private void Db_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_filling || _edit == null || Wave.Selection is not { } s)
        {
            return;
        }

        StopRequested?.Invoke(this, EventArgs.Empty);
        if (!_dbRemembered)
        {
            _dbRemembered = true; // einmal pro Ziehen, sonst ist jedes dB ein Rückgängig-Schritt
            _edit.Remember();
        }

        _edit.Set(s.Start, s.End, VoicePartKind.Volume, e.NewValue);
        DbText.Text = VoiceWave.DbText(e.NewValue);
        CutButton.Content = Tr("Rausschneiden", "Cut out");
        MuteButton.Content = Tr("Stumm", "Mute");
        Wave.InvalidateVisual();
        ShowLength();
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => Undo();

    public void Undo()
    {
        StopRequested?.Invoke(this, EventArgs.Empty);
        if (_edit?.Undo() == true)
        {
            Wave.Select(null);
            ShowPart();
        }
    }

    /// <summary>Entf: ausgewählte Stelle rausschneiden.</summary>
    public void CutSelection()
    {
        if (Wave.Selection != null && Wave.SelectedPart?.Kind != VoicePartKind.Cut)
        {
            Toggle(VoicePartKind.Cut);
        }
    }

    // ---------- Klicks ----------

    /// <summary>Der große Knopf, auch per Leertaste.</summary>
    public void PressMain()
    {
        if (!MainButton.IsEnabled)
        {
            return;
        }

        var request = Step switch
        {
            VoiceStep.Start => RecordRequested,
            VoiceStep.Recording => FinishRequested,
            _ => IsPlaying ? StopRequested : PlayRequested,
        };
        request?.Invoke(this, EventArgs.Empty);
    }

    private void Main_Click(object sender, RoutedEventArgs e) => PressMain();

    private void Main_Hover(object sender, MouseEventArgs e) => ShowMainIcon();

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    private void Resume_Click(object sender, RoutedEventArgs e) => ResumeRequested?.Invoke(this, EventArgs.Empty);

    // ---------- Am Titel verschieben ----------

    private Point? _grab;

    private void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _grab = e.GetPosition(this);
        Header.CaptureMouse();
        e.Handled = true;
    }

    private void Header_MouseMove(object sender, MouseEventArgs e)
    {
        if (_grab is { } grab)
        {
            Dragged?.Invoke(this, e.GetPosition(this) - grab);
        }
    }

    private void Header_MouseUp(object sender, MouseButtonEventArgs e) => Header.ReleaseMouseCapture();

    private void Header_LostCapture(object sender, MouseEventArgs e) => _grab = null;

    private void Again_Click(object sender, RoutedEventArgs e) => RecordRequested?.Invoke(this, EventArgs.Empty);

    private void Insert_Click(object sender, RoutedEventArgs e) => InsertRequested?.Invoke(this, EventArgs.Empty);

    private void Mic_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_filling && MicBox.SelectedItem is MicrophoneChoice { Id: { } id })
        {
            _settings.Mic = id;
            OptionsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Option_Click(object sender, RoutedEventArgs e)
    {
        _settings.Countdown = CountdownCheck.IsChecked == true;
        _settings.HearClip = HearCheck.IsChecked == true;
        _settings.DuckClip = DuckClip;
        OptionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
