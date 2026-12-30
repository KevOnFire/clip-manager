using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using ClipManager.Core;
using ClipManager.Core.Editing;
using ClipManager.Core.Media.Ai;

namespace ClipManager.Editor;

/// <summary>
/// Zoom-Effekt im Editor: Keyframes („Rauten“) in der Zoom-Spur, Ausschnitt im Video als Rahmen ziehen,
/// Vorschau zoomt das Bild (samt Objekten) genau wie der Export (gleiche Kurve aus <see cref="ZoomPath"/>).
/// </summary>
public partial class EditorView
{
    private enum ZoomDrag
    {
        None,
        Move,
        Resize,
    }

    private bool _showZoom;
    private string? _selectedZoom;

    /// <summary>Gewählte Kachel je Zoom mit Punkten: „Points“ oder „Auto“ (nur für die Karte, nicht gespeichert).</summary>
    private readonly Dictionary<string, string> _zoomModes = new();
    private bool _zoomEditing;
    private bool _zoomPanelUpdating;
    private ZoomDrag _zoomDrag;
    private Point _zoomDragStart;
    private ZoomKey? _zoomDragOrig;
    private bool _zoomMoved;
    private bool _zoomTransformed;

    // Erweiterter Zoom: Punkt, der gerade gezogen wird (über seine Zeit), Rahmen fürs Verfolgen, laufende Verfolgung
    private double? _zoomPointTime;
    private bool _zoomPickBox;
    private Point? _zoomBoxStart;
    private CancellationTokenSource? _zoomTrackCts;

    /// <summary>Läuft das Verfolgen, hält FFmpeg den Clip offen (vor Löschen und Ersetzen darauf warten).</summary>
    private Task _zoomTrackTask = Task.CompletedTask;

    /// <summary>Der Clip wurde losgelassen (Editor zu, gelöscht, ersetzt): Ergebnisse vom Verfolgen kommen zu spät.</summary>
    private bool _clipReleased;

    // Live-Anzeige beim Verfolgen (Kev 13.12., Vorschau https://claude.ai/artifact/3XarFrKrFRxLmmdmAcvgWB, Variante A)
    private List<ClipManager.Core.Media.TrackSample>? _zoomLive;
    private (double W, double H) _zoomLiveSize;
    private double _zoomLiveSeconds;
    private double _zoomLiveTotal;
    private double _zoomLiveFps;
    private string _zoomLiveEngine = string.Empty;
    private System.Diagnostics.Stopwatch? _zoomLiveClock;
    private (double Wall, double Secs)? _zoomLiveFirst;
    private double? _zoomLiveEta;

    // Womit zuletzt gerechnet wurde (Grafikkarte/Prozessor), fürs Abzeichen
    private static string? _lastVitDevice;
    private static string? _lastSam2Device;
    private string? _zoomTrackStatus;
    private bool _zoomAutoStep;
    private double _zoomStep = 0.25;
    private bool _zoomNewPoint;
    private string? _zoomPointsSignature;
    private string? _zoomTrackRangeFor;
    private double _zoomTrackFrom;
    private double _zoomTrackTo;
    private string? _zoomCardAnchor;
    private Point? _zoomCardManual;      // von Hand verschobene Karte (links/oben), gilt solange dieselbe Raute offen ist
    private Point? _zoomCardGrab;
    private double _zoomCardLeft;

    /// <summary>Zooms (Id), bei denen der Zeitraum fürs Verfolgen schon festgelegt ist (Kev 14.12.: erst Zeitraum, dann Rest).</summary>
    private readonly HashSet<string> _zoomRangeSet = new();


    /// <summary>Längster Bereich, der am Stück verfolgt wird.</summary>
    private const double ZoomTrackMaxSeconds = 30;

    private void InitZoom()
    {
        TimelineView.ZoomPressed += (_, id) => SelectZoom(id, seek: id != null);
        TimelineView.ZoomMenuRequested += (_, id) => ShowZoomMenu(id);
        TimelineView.ZoomAddRequested += (_, at) => ShowZoomAddMenu(at);
        TimelineView.Rendered += (_, _) =>
        {
            QueuePositionZoomCard();
            if (_zoomAttention)
            {
                PositionRangeAttention();
            }
        };
        TimelineView.TrackRangeChanged += (_, r) =>
        {
            _zoomTrackFrom = r.From;
            _zoomTrackTo = r.To;
            _zoomTrackStatus = null;
            // Balken gezogen = Zeitraum festgelegt
            if (_selectedZoom != null)
            {
                _zoomRangeSet.Add(_selectedZoom);
            }

            UpdateZoomPanel();
            UpdateZoomVisuals();
        };
        ZoomCardLayer.SizeChanged += (_, _) => QueuePositionZoomCard();
        ZoomCard.SizeChanged += (_, _) => QueuePositionZoomCard();
        VideoFrame.SizeChanged += (_, _) => UpdateZoomVisuals();
        UpdateZoomPanel();
    }

    /// <summary>Neuer Clip: Auswahl weg.</summary>
    private void ResetZoomUi()
    {
        _zoomTrackCts?.Cancel();
        _zoomPickBox = false;
        _zoomTrackStatus = null;
        _selectedZoom = null;
        _zoomEditing = false;
        TimelineView.SelectedZoom = null;
        UpdateZoomPanel();
        UpdateZoomVisuals();
    }

    private void ZoomMode_Click(object sender, RoutedEventArgs e)
    {
        if (_showZoom)
        {
            return;
        }

        SetShowObjects(false, persist: false);
        SetShowZoom(true);
    }

    private void SetShowZoom(bool on)
    {
        if (_showZoom == on)
        {
            return;
        }

        _showZoom = on;
        TimelineView.ShowZoom = on;
        if (on)
        {
            CloseDiscordSound();
            CloseVoice();
        }

        ZoomPanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        ZoomModeButton.Appearance = on ? Wpf.Ui.Controls.ControlAppearance.Primary : Wpf.Ui.Controls.ControlAppearance.Secondary;
        if (on)
        {
            TrackHeaders.Visibility = Visibility.Collapsed;
            LayerArea.Visibility = Visibility.Collapsed;
            ObjectsZoomCheck.Visibility = Visibility.Collapsed;
            AudioModeButton.Appearance = Wpf.Ui.Controls.ControlAppearance.Secondary;
            ObjectsModeButton.Appearance = Wpf.Ui.Controls.ControlAppearance.Secondary;
            SelectOverlay(null);
        }
        else
        {
            _zoomEditing = false;
        }

        UpdateTracksHint();
        UpdateZoomPanel();
        UpdateZoomVisuals();
    }

    private ZoomKey? SelectedZoomKey => _selectedZoom != null ? _timeline?.FindZoom(_selectedZoom) : null;

    private void SelectZoom(string? id, bool seek = false)
    {
        _selectedZoom = id;
        TimelineView.SelectedZoom = id;
        if (id != null)
        {
            _zoomEditing = true;
            YieldGif();
            SetPlaying(false);
            if (seek && _timeline?.FindZoom(id) is { } key)
            {
                // Erweitert: zum ersten Punkt (dort wird gearbeitet), sonst zur Raute
                Seek(TimeSpan.FromSeconds(key.HasPath ? key.Points[0].Time : key.Time));
            }
        }
        else
        {
            _zoomEditing = false;
        }

        UpdateZoomPanel();
        UpdateZoomVisuals();
    }

    private void StopZoomEditing()
    {
        if (_zoomPickBox)
        {
            _zoomPickBox = false;
            ZoomEditCanvas.Cursor = null;
        }

        if (_zoomEditing)
        {
            _zoomEditing = false;
            UpdateZoomPanel();
            UpdateZoomVisuals();
        }
    }

    /// <summary>Zeitleiste geändert (auch Rückgängig): Auswahl prüfen, Anzeige auffrischen.</summary>
    private void OnZoomsChanged()
    {
        if (_showObjects && !_showZoom)
        {
            ObjectsZoomCheck.Visibility = _timeline?.Zooms.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        if (_selectedZoom != null && SelectedZoomKey == null)
        {
            _selectedZoom = null;
            _zoomEditing = false;
            TimelineView.SelectedZoom = null;
        }

        UpdateZoomPanel();
        UpdateZoomVisuals();
    }

    // ---------- Einstellungs-Karte (unter der Raute) ----------

    private void UpdateZoomPanel()
    {
        var key = _showZoom ? SelectedZoomKey : null;
        SetRangeAttention(key != null && !_zoomPickBox && _timeline != null && AutoWaitsForRange(key));
        // Beim Rahmen-Ziehen fürs Verfolgen ist die Karte weg, damit sie nichts vom Bild verdeckt (Kev 13.12.),
        // ebenso während die KI rechnet: dann zeigt nur der Ladekreis unten rechts im Video den Stand (Kev 14.12.)
        ZoomCard.Visibility = key != null && !_zoomPickBox && _zoomTrackCts == null ? Visibility.Visible : Visibility.Collapsed;
        UpdateTrackHud();
        if (key == null || _timeline == null || ZoomModeOf(key) != "Auto")
        {
            TimelineView.TrackRange = null;
        }

        if (key == null || _timeline == null)
        {
            return;
        }

        _zoomPanelUpdating = true;
        try
        {
            var index = _timeline.Zooms.ToList().FindIndex(z => z.Id == key.Id) + 1;
            ZoomKeyTitle.Text = $"Zoom {index} · {ZoomTimeLabel(key.Time)}";
            var current = key.HasPath ? CurrentZoomPoint(key) : null;
            ZoomStrengthSlider.Value = current?.Zoom ?? key.Zoom;
            ZoomStrengthLabel.Text = current != null
                ? Tr($"Stärke P{key.Points.IndexOf(current) + 1}", $"Strength P{key.Points.IndexOf(current) + 1}")
                : key.HasPath ? Tr("Stärke alle", "Strength, all") : Tr("Stärke", "Strength");
            ZoomStrengthLabel.ToolTip = key.HasPath
                ? Tr("Steht der Abspielkopf auf einem Punkt, gilt die Stärke nur für diesen Punkt, sonst für alle",
                    "If the playhead is on a point, the strength only applies to that point, otherwise to all")
                : null;
            ZoomStrengthText.Text = (current?.Zoom ?? key.Zoom).ToString("0.0", Translation.Culture) + "×";
            ZoomTransitionSlider.Value = key.Transition;
            ZoomTransitionSlider.IsEnabled = key.Motion != ZoomMotion.Cut;
            ZoomTransitionText.Text = key.Motion == ZoomMotion.Cut ? Tr("sofort", "instant") : key.Transition.ToString("0.0", Translation.Culture) + " s";
            ZoomSmoothButton.IsChecked = key.Motion == ZoomMotion.Smooth;
            ZoomLinearButton.IsChecked = key.Motion == ZoomMotion.Linear;
            ZoomCutButton.IsChecked = key.Motion == ZoomMotion.Cut;
            ZoomEditButton.Content = _zoomEditing ? Tr("Ergebnis ansehen", "Show result") : key.Advanced ? Tr("Punkte setzen", "Set points") : Tr("Ausschnitt ändern", "Change area");
            ZoomEditButton.ToolTip = _zoomEditing
                ? Tr("Rahmen ausblenden und zeigen, wie es im Export aussieht", "Hide the frame and show how it looks in the export")
                : key.Advanced
                ? Tr("Ganzes Bild mit Pfad zeigen: Klick ins Bild = Punkt zur aktuellen Zeit",
                    "Show the whole picture with the path: click the picture = point at the current time")
                : Tr("Ganzes Bild mit Rahmen zeigen: Rahmen ziehen = verschieben, Ecke = Größe",
                    "Show the whole picture with the frame: drag the frame = move, corner = size");

            // Automatisch vor dem Verfolgen: kein „Punkte setzen“ (Kev 14.12.: erst Zeitraum, dann Rahmen)
            ZoomEditButton.Visibility = AutoNotTracked(key) ? Visibility.Collapsed : Visibility.Visible;

            // Erweitert: welche Kachel (Fest / Punkte / Automatisch)
            var mode = ZoomModeOf(key);
            ZoomModeFixedButton.IsChecked = mode == "Fixed";
            ZoomModePointsButton.IsChecked = mode == "Points";
            ZoomModeAutoButton.IsChecked = mode == "Auto";
            ZoomFixedSection.Visibility = mode == "Fixed" ? Visibility.Visible : Visibility.Collapsed;
            ZoomFullButton.Visibility = mode == "Fixed" ? Visibility.Visible : Visibility.Collapsed;
            ZoomPathSection.Visibility = key.Advanced ? Visibility.Visible : Visibility.Collapsed;
            ZoomAdvancedCheck.IsChecked = key.Advanced;
            ZoomAdvancedPanel.Visibility = key.Advanced ? Visibility.Visible : Visibility.Collapsed;
            ZoomHandSection.Visibility = mode == "Points" ? Visibility.Visible : Visibility.Collapsed;
            ZoomTrackSection.Visibility = mode == "Auto" ? Visibility.Visible : Visibility.Collapsed;
            SetZoomStepOnly(false);
            ZoomAdvancedHint.Text = mode == "Fixed"
                ? _zoomEditing
                    ? Tr("Den Rahmen im Video an die Stelle ziehen, auf die gezoomt werden soll. Ecke ziehen = Größe.",
                        "Drag the frame in the video to where it should zoom in. Drag a corner = size.")
                    : Tr("„Ausschnitt ändern“ zeigt den Rahmen im Video.", "“Change area” shows the frame in the video.")
                : string.Empty;
            if (key.Advanced)
            {
                ZoomPointsChip.Text = key.Points.Count == 1 ? Tr("1 Punkt", "1 point") : Tr($"{key.Points.Count} Punkte", $"{key.Points.Count} points");
                ZoomEngineChip.Text = App.Settings.Sam2Tracking ? "SAM 2" : Tr("Kleine KI", "Small AI");
                ZoomEngineDevice.Text = DeviceShort(App.Settings.Sam2Tracking ? _lastSam2Device : _lastVitDevice);
                ZoomEngineDevice.Visibility = ZoomEngineDevice.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                var tracking = _zoomTrackCts != null;
                ZoomTrackProgressPanel.Visibility = tracking ? Visibility.Visible : Visibility.Collapsed;
                if (tracking)
                {
                    var pct = TrackPercent();
                    ZoomTrackPercent.Text = $"{pct} %";
                    ZoomTrackBar.Value = pct;
                    ZoomTrackEta.Text = TrackEtaText() ?? string.Empty;
                    var frames = (int)Math.Round(_zoomLiveTotal * _zoomLiveFps);
                    var frame = Math.Min(frames, (int)Math.Round(_zoomLiveSeconds * _zoomLiveFps));
                    ZoomTrackWhat.Text = Tr($"{_zoomLiveEngine} · Bild {frame} von {frames} · {ZoomTimeLabel(_zoomTrackFrom + _zoomLiveSeconds)}",
                        $"{_zoomLiveEngine} · Frame {frame} of {frames} · {ZoomTimeLabel(_zoomTrackFrom + _zoomLiveSeconds)}");
                }
                ZoomPointsHint.Text = _zoomAutoStep
                    ? Tr($"Ins Video klicken = Punkt hier. Danach springt das Video {StepLabel(_zoomStep)} weiter.",
                        $"Click in the video = point here. Then the video jumps {StepLabel(_zoomStep)} ahead.")
                    : Tr("Ins Video klicken = Punkt hier. Dann „Weiter ▶“ und wieder klicken.",
                        "Click in the video = point here. Then “Next ▶” and click again.");
                ZoomSmoothSlider.Value = key.Smooth;
                ZoomSmoothText.Text = key.Smooth < 0.01 ? Tr("aus", "off") : $"{key.Smooth * 100:0} %";
                ZoomRampOutSlider.Value = key.RampOut;
                ZoomRampOutText.Text = key.RampOut < 0.05 ? Tr("bleibt", "stays") : key.RampOut.ToString("0.0", Translation.Culture) + " s";
                EnsureTrackRange(key);
                if (mode == "Auto")
                {
                    TimelineView.TrackRange = (_zoomTrackFrom, _zoomTrackTo);
                }

                ZoomTrackFromButton.Content = ZoomTimeLabel(_zoomTrackFrom);
                ZoomTrackToButton.Content = ZoomTimeLabel(_zoomTrackTo);
                var busy = _zoomTrackCts != null;
                ZoomTrackFromButton.IsEnabled = !busy;
                ZoomTrackToButton.IsEnabled = !busy;
                ZoomTrackButton.Content = busy || _zoomPickBox ? Tr("Abbrechen", "Cancel") : Tr("Rahmen um das Objekt ziehen", "Draw a box around the object");
                // Erst Zeitraum, dann Rahmen-Knopf (Kev 14.12.)
                var waiting = AutoWaitsForRange(key);
                ZoomRangeOkButton.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
                ZoomTrackStep2Title.Visibility = waiting ? Visibility.Collapsed : Visibility.Visible;
                ZoomTrackButton.Visibility = waiting ? Visibility.Collapsed : Visibility.Visible;
                ZoomAutoStepCheck.IsChecked = _zoomAutoStep;
                foreach (var b in ZoomStepButtons.Children.OfType<Wpf.Ui.Controls.Button>())
                {
                    b.Appearance = Look(Math.Abs(double.Parse((string)b.Tag, CultureInfo.InvariantCulture) - _zoomStep) < 1e-6);
                }

                ZoomStepNextButton.Content = Tr($"Weiter ▶  +{StepLabel(_zoomStep)}", $"Next ▶  +{StepLabel(_zoomStep)}");
                // Liste: bei „Punkte“ immer, bei „Automatisch“ sobald verfolgt wurde (rote Punkte prüfen)
                var showList = mode == "Points" || key.Points.Count > 1;
                ZoomPointsBox.Visibility = showList ? Visibility.Visible : Visibility.Collapsed;
                if (showList)
                {
                    FillZoomPointsList(key);
                }

                ZoomAdvancedHint.Text = _zoomTrackStatus
                    ?? (_zoomTrackCts != null
                        ? string.Empty
                        : _zoomPickBox
                        ? Tr($"Zieh jetzt im Video einen Rahmen um das, was verfolgt werden soll (Bild bei {ZoomTimeLabel(_zoomTrackFrom)}).",
                            $"Now draw a box in the video around what should be tracked (frame at {ZoomTimeLabel(_zoomTrackFrom)}).")
                        : AutoWaitsForRange(key)
                        ? Tr("Zieh den orangen Balken „Verfolgen“ unten in der Zoom-Spur über die Stelle (Ränder = Anfang/Ende) oder nimm Von/bis vom Abspielkopf.",
                            "Drag the orange “Track” bar at the bottom of the zoom track over the section (edges = start/end) or take from/to from the playhead.")
                        : mode == "Auto" && key.Points.Count <= 1
                        ? Tr("Jetzt auf „Rahmen um das Objekt ziehen“ klicken und im Video einen Rahmen um das Objekt ziehen.",
                            "Now click “Draw a box around the object” and draw a box around the object in the video.")
                        : mode == "Auto"
                        ? Tr("Fertig verfolgt. Rote Punkte kannst du per Hand korrigieren.", "Tracking done. You can correct red points by hand.")
                        : string.Empty);
                SetZoomStepOnly(waiting);
                if (waiting)
                {
                    ZoomRangeOkButton.Content = Tr($"Zeitraum {ZoomTimeLabel(_zoomTrackFrom)} – {ZoomTimeLabel(_zoomTrackTo)} übernehmen ✓",
                        $"Use time range {ZoomTimeLabel(_zoomTrackFrom)} – {ZoomTimeLabel(_zoomTrackTo)} ✓");
                    ZoomAdvancedHint.Text = string.Empty;
                }
            }
        }
        finally
        {
            _zoomPanelUpdating = false;
        }

        ZoomAdvancedHint.Visibility = string.IsNullOrEmpty(ZoomAdvancedHint.Text) ? Visibility.Collapsed : Visibility.Visible;
        PositionZoomCard();

        static Wpf.Ui.Controls.ControlAppearance Look(bool on) =>
            on ? Wpf.Ui.Controls.ControlAppearance.Primary : Wpf.Ui.Controls.ControlAppearance.Secondary;
    }

    /// <summary>„Automatisch“, aber noch nichts verfolgt (nur der Startpunkt): im Video keine Box/Punkte zeigen.</summary>
    private bool AutoNotTracked(ZoomKey key) => ZoomModeOf(key) == "Auto" && key.Points.Count <= 1;

    /// <summary>„Automatisch“ und der Zeitraum ist noch nicht festgelegt: alles andere ausgegraut.</summary>
    private bool AutoWaitsForRange(ZoomKey key) => AutoNotTracked(key) && !_zoomRangeSet.Contains(key.Id);

    /// <summary>
    /// Solange der Zeitraum fehlt, zeigt die Karte nur Schritt 1 (orange umrandet, mit Erklärung).
    /// Stärke, Glätten, Am Ende raus und das KI-Abzeichen kommen erst danach (Kev 14.12.: sonst drückt man zuerst die Knöpfe).
    /// </summary>
    private void SetZoomStepOnly(bool on)
    {
        var rest = on ? Visibility.Collapsed : Visibility.Visible;
        ZoomStrengthRow.Visibility = rest;
        ZoomEngineBadge.Visibility = rest;
        if (on)
        {
            ZoomPathSection.Visibility = Visibility.Collapsed;
        }

        ZoomStep1Text.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        ZoomStep1Box.Padding = on ? new Thickness(12, 10, 12, 12) : new Thickness(0);
        ZoomStep1Box.BorderBrush = on ? new SolidColorBrush(Color.FromRgb(0xFF, 0x9B, 0x6A)) : Brushes.Transparent;
        ZoomStep1Box.Background = on ? new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0x9B, 0x6A)) : Brushes.Transparent;
    }

    private bool _zoomAttention;
    private System.Windows.Media.Animation.Storyboard? _zoomAttentionPulse;

    /// <summary>Oranger Balken in der Zoom-Spur leuchtet und pulsiert, Sprechblase darüber zeigt hin.</summary>
    private void SetRangeAttention(bool on)
    {
        if (_zoomAttention == on)
        {
            if (on)
            {
                PositionRangeAttention();
            }

            return;
        }

        _zoomAttention = on;
        TimelineView.TrackRangeAttention = on;
        ZoomRangeGlow.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        ZoomRangeBubble.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _zoomAttentionPulse?.Stop();
        _zoomAttentionPulse = null;
        if (!on)
        {
            return;
        }

        PositionRangeAttention();
        if (ClipManager.Views.Motion.Enabled)
        {
            var ease = new System.Windows.Media.Animation.SineEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut };
            var glow = new System.Windows.Media.Animation.DoubleAnimation(1, 0.35, TimeSpan.FromMilliseconds(700))
            {
                AutoReverse = true,
                RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
                EasingFunction = ease,
            };
            System.Windows.Media.Animation.Storyboard.SetTarget(glow, ZoomRangeGlow);
            System.Windows.Media.Animation.Storyboard.SetTargetProperty(glow, new PropertyPath(UIElement.OpacityProperty));
            var bob = new System.Windows.Media.Animation.DoubleAnimation(0, -5, TimeSpan.FromMilliseconds(700))
            {
                AutoReverse = true,
                RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
                EasingFunction = ease,
            };
            System.Windows.Media.Animation.Storyboard.SetTarget(bob, ZoomRangeBubble);
            System.Windows.Media.Animation.Storyboard.SetTargetProperty(bob, new PropertyPath("RenderTransform.Y"));
            _zoomAttentionPulse = new System.Windows.Media.Animation.Storyboard();
            _zoomAttentionPulse.Children.Add(glow);
            _zoomAttentionPulse.Children.Add(bob);
            _zoomAttentionPulse.Begin();
        }
    }

    /// <summary>Leuchtrahmen genau auf den orangen Balken legen, Sprechblase darüber (über dem Filmstreifen).</summary>
    private void PositionRangeAttention()
    {
        if (!_zoomAttention || !TimelineView.IsVisible || TimelineView.TrackRangeRect is not { } bar)
        {
            ZoomRangeGlow.Visibility = Visibility.Collapsed;
            ZoomRangeBubble.Visibility = Visibility.Collapsed;
            return;
        }

        Rect r;
        try
        {
            r = TimelineView.TransformToVisual(ZoomCardLayer).TransformBounds(bar);
        }
        catch (InvalidOperationException)
        {
            return; // gerade umgehängt (Vollbild)
        }

        // Leuchtrahmen mit Abstand außen herum, damit er die Griffe nicht verdeckt (Kev 14.12.)
        r.Inflate(12, 5);
        Canvas.SetLeft(ZoomRangeGlow, Math.Round(r.Left));
        Canvas.SetTop(ZoomRangeGlow, Math.Round(r.Top));
        ZoomRangeGlow.Width = Math.Max(10, r.Width);
        ZoomRangeGlow.Height = Math.Max(10, r.Height);
        ZoomRangeGlow.Visibility = Visibility.Visible;

        ZoomRangeBubble.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = ZoomRangeBubble.DesiredSize;
        var center = r.Left + r.Width / 2;
        var left = Math.Clamp(center - size.Width / 2, 8, Math.Max(8, ZoomCardLayer.ActualWidth - size.Width - 8));
        Canvas.SetLeft(ZoomRangeBubble, Math.Round(left));
        Canvas.SetTop(ZoomRangeBubble, Math.Round(r.Top - size.Height - 4));
        ZoomRangeBubbleArrow.Margin = new Thickness(Math.Clamp(center - left - 8, 10, Math.Max(10, size.Width - 26)), -1, 0, 0);
        ZoomRangeBubble.Visibility = Visibility.Visible;
    }

    private void ZoomRangeOk_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedZoomKey is not { } key)
        {
            return;
        }

        EnsureTrackRange(key);
        _zoomRangeSet.Add(key.Id);
        _zoomTrackStatus = null;
        UpdateZoomPanel();
        UpdateZoomVisuals();
    }

    /// <summary>Ladekreis unten rechts im Video, solange die KI verfolgt: Prozent, KI + GPU/CPU, Bild N von M, Restzeit.</summary>
    private void UpdateTrackHud()
    {
        if (_zoomTrackCts == null)
        {
            ZoomTrackHud.Visibility = Visibility.Collapsed;
            return;
        }

        ZoomTrackHud.Visibility = Visibility.Visible;
        var pct = TrackPercent();
        ZoomTrackHudPercent.Text = $"{pct} %";
        ZoomTrackRing.Data = RingArc(pct / 100.0, 56, 5);
        var device = DeviceShort(App.Settings.Sam2Tracking ? _lastSam2Device : _lastVitDevice);
        ZoomTrackHudTitle.Text = Tr($"{_zoomLiveEngine} verfolgt …", $"{_zoomLiveEngine} is tracking …") + (device.Length > 0 ? $" · {device}" : string.Empty);
        var frames = (int)Math.Round(_zoomLiveTotal * _zoomLiveFps);
        var frame = Math.Min(frames, (int)Math.Round(_zoomLiveSeconds * _zoomLiveFps));
        ZoomTrackHudWhat.Text = Tr($"Bild {frame} von {frames} · {ZoomTimeLabel(_zoomTrackFrom + _zoomLiveSeconds)}",
            $"Frame {frame} of {frames} · {ZoomTimeLabel(_zoomTrackFrom + _zoomLiveSeconds)}");
        ZoomTrackHudEta.Text = TrackEtaText() ?? string.Empty;
    }

    /// <summary>Bogen für den Ladekreis (oben los, im Uhrzeigersinn), Anteil 0..1.</summary>
    private static Geometry RingArc(double part, double size, double stroke)
    {
        var r = (size - stroke) / 2;
        var c = size / 2;
        part = Math.Clamp(part, 0, 1);
        if (part >= 0.999)
        {
            return new EllipseGeometry(new Point(c, c), r, r);
        }

        if (part <= 0.001)
        {
            return Geometry.Empty;
        }

        var angle = part * 2 * Math.PI;
        var start = new Point(c, c - r);
        var end = new Point(c + r * Math.Sin(angle), c - r * Math.Cos(angle));
        var figure = new PathFigure { StartPoint = start, IsClosed = false };
        figure.Segments.Add(new ArcSegment(end, new Size(r, r), 0, part > 0.5, SweepDirection.Clockwise, true));
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        geometry.Freeze();
        return geometry;
    }

    private static string ZoomTimeLabel(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return $"{(int)t.TotalMinutes}:{t.Seconds:00}{Tr(",", ".")}{t.Milliseconds / 100}";
    }

    private bool _zoomCardQueued;

    private void QueuePositionZoomCard()
    {
        if (_zoomCardQueued || ZoomCard.Visibility != Visibility.Visible)
        {
            return;
        }

        _zoomCardQueued = true;
        Dispatcher.InvokeAsync(() =>
        {
            _zoomCardQueued = false;
            PositionZoomCard();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Karte unter die gewählte Raute legen (im freien Teil der Zoom-Spur). Passt sie dort nicht hin,
    /// kommt sie über den Filmstreifen. Links/rechts bleibt sie im Fenster.
    /// </summary>
    private void PositionZoomCard()
    {
        if (ZoomCard.Visibility != Visibility.Visible || _selectedZoom == null || !TimelineView.IsVisible
            || TimelineView.ZoomDiamondPoint(_selectedZoom) is not { } diamond)
        {
            return;
        }

        var w = ZoomCard.ActualWidth;
        var h = ZoomCard.ActualHeight;
        if (w <= 0 || h <= 0)
        {
            ZoomCard.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            w = ZoomCard.DesiredSize.Width;
            h = ZoomCard.DesiredSize.Height;
        }

        GeneralTransform toLayer;
        try
        {
            toLayer = TimelineView.TransformToVisual(ZoomCardLayer);
        }
        catch (InvalidOperationException)
        {
            return; // gerade umgehängt (Vollbild)
        }

        var at = toLayer.Transform(diamond);
        var laneBottom = toLayer.Transform(new Point(0, TimelineControl.LanesTop + TimelineView.LanesHeight - 4)).Y;
        var below = toLayer.Transform(new Point(0, TimelineControl.ZoomBandBottom)).Y + 4;
        // Darf notfalls bis knapp unter die Beschriftung der Raute hochrutschen, damit sie in der Spur bleibt.
        var highest = at.Y + 28;
        var top = below + h <= laneBottom
            ? below
            : laneBottom - h >= highest
            ? laneBottom - h
            : toLayer.Transform(new Point(0, 0)).Y - h - 6;
        var maxLeft = Math.Max(8, ZoomCardLayer.ActualWidth - w - 8);
        if (_zoomCardManual is { } manual && _zoomCardAnchor == _selectedZoom)
        {
            // Von Hand verschoben: dort lassen (nur im Fenster halten)
            Canvas.SetLeft(ZoomCard, Math.Round(Math.Clamp(manual.X, 0, maxLeft)));
            Canvas.SetTop(ZoomCard, Math.Round(Math.Clamp(manual.Y, 0, Math.Max(0, ZoomCardLayer.ActualHeight - h))));
            return;
        }

        _zoomCardManual = null;
        var left = Math.Clamp(at.X - w / 2, 8, maxLeft);
        // Solange dieselbe Raute offen ist, bleibt die Karte stehen (Kev 12.12.: beim Ziehen am Übergang wanderte sie mit).
        // Nur wenn die Raute aus dem Bereich der Karte rausläuft, rückt sie nach.
        if (_zoomCardAnchor == _selectedZoom && at.X >= _zoomCardLeft && at.X <= _zoomCardLeft + w)
        {
            left = Math.Clamp(_zoomCardLeft, 8, maxLeft);
        }

        _zoomCardAnchor = _selectedZoom;
        _zoomCardLeft = left;
        Canvas.SetLeft(ZoomCard, Math.Round(left));
        Canvas.SetTop(ZoomCard, Math.Round(Math.Max(0, top)));
    }

    // Karte am Titel verschieben
    private void ZoomCardHeader_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindAncestor<ButtonBase>(d) != null)
        {
            return; // Knöpfe im Titel (löschen, schließen) normal
        }

        _zoomCardGrab = e.GetPosition(ZoomCard);
        ((UIElement)sender).CaptureMouse();
        e.Handled = true;
    }

    private void ZoomCardHeader_MouseMove(object sender, MouseEventArgs e)
    {
        if (_zoomCardGrab is not { } grab || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var p = e.GetPosition(ZoomCardLayer);
        var left = Math.Clamp(p.X - grab.X, 0, Math.Max(0, ZoomCardLayer.ActualWidth - ZoomCard.ActualWidth));
        var top = Math.Clamp(p.Y - grab.Y, 0, Math.Max(0, ZoomCardLayer.ActualHeight - ZoomCard.ActualHeight));
        _zoomCardManual = new Point(left, top);
        _zoomCardAnchor = _selectedZoom;
        Canvas.SetLeft(ZoomCard, Math.Round(left));
        Canvas.SetTop(ZoomCard, Math.Round(top));
    }

    private void ZoomCardHeader_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_zoomCardGrab != null)
        {
            _zoomCardGrab = null;
            ((UIElement)sender).ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    private static T? FindAncestor<T>(DependencyObject? d)
        where T : DependencyObject
    {
        while (d != null && d is not T)
        {
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }

        return d as T;
    }

    private void ObjectsZoom_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded)
        {
            UpdateZoomVisuals();
        }
    }

    private void ZoomClose_Click(object sender, RoutedEventArgs e) => SelectZoom(null);

    /// <summary>Esc = Bearbeitung beenden, Entf = Zoom löschen. True, wenn die Taste verbraucht wurde.</summary>
    private bool HandleZoomKey(KeyEventArgs e)
    {
        if (!_showZoom || _selectedZoom == null || _timeline == null)
        {
            return false;
        }

        switch (e.Key)
        {
            case Key.Escape:
                if (_zoomPickBox)
                {
                    // Rahmen ziehen abbrechen, Karte kommt zurück
                    _zoomPickBox = false;
                    _zoomBoxStart = null;
                    ZoomTrackBox.Visibility = Visibility.Collapsed;
                    ZoomEditCanvas.Cursor = null;
                    UpdateZoomPanel();
                    UpdateZoomVisuals();
                    return true;
                }

                SelectZoom(null);
                return true;
            case Key.Delete:
            case Key.Back:
                _timeline.RemoveZoom(_selectedZoom);
                SelectZoom(null);
                return true;
            default:
                return false;
        }
    }

    private void ShowZoomAddMenu(TimeSpan at)
    {
        SelectZoom(null);
        ShowMenu((Tr("Zoom hier hinzufügen", "Add zoom here"), Wpf.Ui.Controls.SymbolRegular.ZoomIn24, () => AddZoomAt(at)));
    }

    private void AddZoom_Click(object sender, RoutedEventArgs e) => AddZoomAt(Position);

    private void AddZoomAt(TimeSpan pos)
    {
        if (_timeline == null)
        {
            return;
        }

        var now = _timeline.ZoomAt(pos);
        var key = new ZoomKey
        {
            Time = pos.TotalSeconds,
            Zoom = now.IsFull ? 2 : now.Zoom,
            X = now.X,
            Y = now.Y,
        };
        var added = _timeline.AddZoom(key);
        SetShowZoom(true);
        SelectZoom(added.Id, seek: true);
    }

    private void ZoomSlider_MouseDown(object sender, MouseButtonEventArgs e) => _timeline?.BeginChange();

    private void ZoomStrength_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_zoomPanelUpdating || _selectedZoom == null || _timeline == null)
        {
            return;
        }

        var value = Math.Round(e.NewValue, 1);
        if (SelectedZoomKey is { HasPath: true } key && CurrentZoomPoint(key) is { } point)
        {
            // Erweitert + Abspielkopf auf einem Punkt: Stärke nur für diesen Punkt (Kev 13.12.: jeder Punkt eigene Stufe)
            SetPointZoom(point.Time, value, recordUndo: false);
            return;
        }

        _timeline.UpdateZoom(_selectedZoom, k =>
        {
            k.Zoom = value;
            if (k.Advanced)
            {
                // Kein Punkt gewählt: Stärke gilt für alle Punkte
                k.Points = k.Points.Select(p => p with { Zoom = value }).ToList();
            }
        }, recordUndo: false);
    }

    /// <summary>Punkt genau an der aktuellen Zeit (der „gewählte“), sonst null.</summary>
    private ZoomPoint? CurrentZoomPoint(ZoomKey key)
    {
        var now = Position.TotalSeconds;
        return key.Points.FirstOrDefault(q => Math.Abs(q.Time - now) < ZoomPath.SamePointTime);
    }

    private void SetPointZoom(double time, double zoom, bool recordUndo = true)
    {
        if (_selectedZoom == null || _timeline == null)
        {
            return;
        }

        zoom = Math.Clamp(Math.Round(zoom, 1), 1, ZoomPath.MaxZoom);
        _timeline.UpdateZoom(_selectedZoom, k =>
            k.Points = k.Points.Select(q => Math.Abs(q.Time - time) < 1e-6 ? q with { Zoom = zoom } : q).ToList(), recordUndo);
    }

    private void ZoomTransition_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_zoomPanelUpdating || _selectedZoom == null || _timeline == null)
        {
            return;
        }

        var value = Math.Round(e.NewValue, 1);
        _timeline.UpdateZoom(_selectedZoom, k => k.Transition = value, recordUndo: false);
    }

    private void ZoomMotion_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedZoom == null || _timeline == null || sender is not FrameworkElement { Tag: string tag }
            || !Enum.TryParse<ZoomMotion>(tag, out var motion))
        {
            return;
        }

        _timeline.UpdateZoom(_selectedZoom, k => k.Motion = motion);
    }

    private void ZoomEdit_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedZoomKey is not { } key)
        {
            return;
        }

        _zoomEditing = !_zoomEditing;
        if (!_zoomEditing)
        {
            // Ergebnis: dorthin, wo die Fahrt fertig ist.
            Seek(TimeSpan.FromSeconds(Math.Min(ZoomPath.ArrivalTime(key) + 0.05, _timeline!.Duration.TotalSeconds)));
        }
        else
        {
            SetPlaying(false);
        }

        UpdateZoomPanel();
        UpdateZoomVisuals();
    }

    private void ZoomFull_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedZoom != null)
        {
            SetZoomFull(_selectedZoom);
        }
    }

    private void SetZoomFull(string id) => _timeline?.UpdateZoom(id, k =>
    {
        k.Zoom = 1;
        k.X = 0.5;
        k.Y = 0.5;
        k.Points = k.Points.Select(p => p with { Zoom = 1 }).ToList();
    });

    private void ZoomDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedZoom != null && _timeline?.RemoveZoom(_selectedZoom) == true)
        {
            SelectZoom(null);
        }
    }

    private void ShowZoomMenu(string id)
    {
        if (_timeline?.FindZoom(id) is not { } key)
        {
            return;
        }

        // Nur das Menü, die Einstellungs-Karte geht dabei nicht auf (Kev 12.12.). Offene Karte einer anderen Raute schließen.
        if (_selectedZoom != null && _selectedZoom != id)
        {
            SelectZoom(null);
        }

        ShowMenu(new (string, Wpf.Ui.Controls.SymbolRegular, Action)[]
        {
            (Tr("Einstellen …", "Adjust …"), Wpf.Ui.Controls.SymbolRegular.Settings24, () => SelectZoom(id, seek: true)),
            (Tr("Zoom löschen", "Delete zoom"), Wpf.Ui.Controls.SymbolRegular.Delete24, () =>
            {
                _timeline?.RemoveZoom(id);
                SelectZoom(null);
            }),
            (Tr("Auf ganzes Bild (1×)", "To whole picture (1×)"), Wpf.Ui.Controls.SymbolRegular.ZoomOut24, () => SetZoomFull(id)),
            (Tr("Dorthin springen", "Jump there"), Wpf.Ui.Controls.SymbolRegular.Previous24, () => Seek(TimeSpan.FromSeconds(key.Time))),
        });
    }

    // ---------- Video: Vorschau und Rahmen ----------

    /// <summary>Bild zoomen (Vorschau) oder Rahmen zum Bearbeiten zeigen.</summary>
    private void UpdateZoomVisuals(TimeSpan? at = null)
    {
        var fw = FrameW;
        var fh = FrameH;
        var key = SelectedZoomKey;
        var editing = _showZoom && _zoomEditing && key != null && !_playing && _timeline != null;
        ZoomEditCanvas.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;

        // Vorschau: gezoomt wie im Export, auch im Objekt-Modus (Kev 12.12.). Ganzes Bild nur beim Bearbeiten
        // des Zoom-Rahmens und solange ein Objekt ausgewählt ist bzw. gemalt wird (Griffe brauchen das ganze Bild).
        // Im Objekt-Modus per Haken „Zoom zeigen“ abschaltbar (Kev 12.12.: Objekte lieber im ganzen Bild setzen).
        var objectEditing = _showObjects && (_selectedOverlay != null || _penMode || ObjectsZoomCheck.IsChecked != true);
        var view = _timeline == null || editing || objectEditing || fw < 2 || fh < 2
            ? ZoomView.Full
            : _timeline.ZoomAt(at ?? Position);
        ApplyZoomTransform(view, fw, fh);

        if (!editing || key == null || fw < 2 || fh < 2)
        {
            if (ZoomPathCanvas.Children.Count > 0)
            {
                ZoomPathCanvas.Children.Clear();
            }

            return;
        }

        var plain = key.Advanced ? Visibility.Collapsed : Visibility.Visible;
        ZoomRect.Visibility = plain;
        ZoomGrip.Visibility = plain;
        ZoomDim.Visibility = plain;
        if (key.Advanced)
        {
            DrawZoomPath(key, (at ?? Position).TotalSeconds, fw, fh);
            return;
        }

        ZoomPathCanvas.Children.Clear();
        var frame = new ZoomView(key.Zoom, key.X, key.Y).Clamped();
        var (left, top) = frame.Corner;
        var w = fw * frame.Size;
        var h = fh * frame.Size;
        Canvas.SetLeft(ZoomRect, left * fw);
        Canvas.SetTop(ZoomRect, top * fh);
        ZoomRect.Width = Math.Max(4, w);
        ZoomRect.Height = Math.Max(4, h);
        Canvas.SetLeft(ZoomGrip, left * fw + w - 9);
        Canvas.SetTop(ZoomGrip, top * fh + h - 9);
        ZoomRectLabel.Text = frame.Zoom.ToString("0.0", Translation.Culture) + "×";
        ZoomDim.Data = new CombinedGeometry(
            GeometryCombineMode.Exclude,
            new RectangleGeometry(new Rect(0, 0, fw, fh)),
            new RectangleGeometry(new Rect(left * fw, top * fh, w, h)));
    }

    private void ApplyZoomTransform(ZoomView view, double fw, double fh)
    {
        if (view.IsFull || fw < 2 || fh < 2)
        {
            if (_zoomTransformed)
            {
                VideoPicture.RenderTransform = Transform.Identity;
                OverlayCanvas.RenderTransform = Transform.Identity;
                OverlayEditCanvas.RenderTransform = Transform.Identity;
                VideoFrame.Clip = null;
                _zoomTransformed = false;
            }

            return;
        }

        var (left, top) = view.Corner;
        var z = view.Clamped().Zoom;
        var matrix = new MatrixTransform(z, 0, 0, z, -left * fw * z, -top * fh * z);
        matrix.Freeze();
        VideoPicture.RenderTransform = matrix;
        OverlayCanvas.RenderTransform = matrix;
        OverlayEditCanvas.RenderTransform = matrix; // Hover-Rahmen passt dann zum gezoomten Objekt
        if (!_zoomTransformed || VideoFrame.Clip is not RectangleGeometry { Rect: var r } || r.Width != fw || r.Height != fh)
        {
            VideoFrame.Clip = new RectangleGeometry(new Rect(0, 0, fw, fh));
        }

        _zoomTransformed = true;
    }

    private void ZoomRect_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => BeginZoomDrag(ZoomDrag.Move, ZoomRect, e);

    private void ZoomGrip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => BeginZoomDrag(ZoomDrag.Resize, ZoomGrip, e);

    private void BeginZoomDrag(ZoomDrag mode, UIElement element, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (SelectedZoomKey is not { } key || _timeline == null)
        {
            return;
        }

        _timeline.BeginChange();
        _zoomDrag = mode;
        _zoomDragStart = e.GetPosition(VideoFrame);
        _zoomDragOrig = key.Clone();
        _zoomMoved = false;
        element.CaptureMouse();
    }

    /// <summary>
    /// Klick neben den Rahmen: Bearbeitung beenden (Rahmen springt nicht dorthin, Kev 12.12.2026).
    /// Verschieben geht nur, indem man in den Rahmen klickt und zieht.
    /// </summary>
    private void ZoomEditCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (SelectedZoomKey is not { Advanced: true } key || _timeline == null || _selectedZoom == null || FrameW < 2 || FrameH < 2)
        {
            SelectZoom(null);
            return;
        }

        var p = e.GetPosition(VideoFrame);
        if (_zoomPickBox)
        {
            // Rahmen fürs Verfolgen aufziehen
            _zoomBoxStart = p;
            SetTrackBox(p, p);
            ZoomEditCanvas.CaptureMouse();
            return;
        }

        if (AutoNotTracked(key))
        {
            // Automatisch: hier werden keine Punkte geklickt, erst Zeitraum und Rahmen (Kev 14.12.)
            return;
        }

        _timeline.BeginChange();
        _zoomMoved = false;
        var hit = HitZoomPoint(key, p);
        if (hit is { } point)
        {
            _zoomPointTime = point.Time;
            if (Math.Abs(Position.TotalSeconds - point.Time) > 0.001)
            {
                Seek(TimeSpan.FromSeconds(point.Time));
            }
        }
        else
        {
            // Neuer Punkt zur aktuellen Zeit (ersetzt einen Punkt zur selben Zeit)
            var t = Math.Round(Position.TotalSeconds, 3);
            var x = Math.Clamp(p.X / FrameW, 0, 1);
            var y = Math.Clamp(p.Y / FrameH, 0, 1);
            // Gab es hier schon einen Punkt (z. B. den ersten nach „Erweitert“), wird er nur versetzt: dann nicht weiterspringen (Kev 13.12.)
            var replaces = key.Points.Any(q => Math.Abs(q.Time - t) < ZoomPath.SamePointTime);
            _timeline.UpdateZoom(_selectedZoom, k =>
            {
                var zoom = InheritedZoom(k, t);
                k.Points.RemoveAll(q => Math.Abs(q.Time - t) < ZoomPath.SamePointTime);
                k.Points.Add(new ZoomPoint(t, x, y, zoom));
            }, recordUndo: false);
            _zoomPointTime = t;
            _zoomMoved = true;
            _zoomNewPoint = !replaces;
        }

        ZoomEditCanvas.CaptureMouse();
    }

    private void ZoomEditCanvas_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (SelectedZoomKey is not { Advanced: true } key || _selectedZoom == null || _timeline == null)
        {
            return;
        }

        e.Handled = true;
        if (!AutoNotTracked(key) && HitZoomPoint(key, e.GetPosition(VideoFrame)) is { } point && key.Points.Count > 1)
        {
            _timeline.UpdateZoom(_selectedZoom, k => k.Points.RemoveAll(q => Math.Abs(q.Time - point.Time) < 1e-6));
        }
    }

    private void ZoomEditCanvas_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (SelectedZoomKey is not { Advanced: true } key || _selectedZoom == null || _timeline == null
            || AutoNotTracked(key) || HitZoomPoint(key, e.GetPosition(VideoFrame)) is not { } point)
        {
            return;
        }

        e.Handled = true;
        var zoom = Math.Clamp(Math.Round(point.Zoom + Math.Sign(e.Delta) * 0.1, 1), 1, ZoomPath.MaxZoom);
        _timeline.UpdateZoom(_selectedZoom, k =>
            k.Points = k.Points.Select(q => Math.Abs(q.Time - point.Time) < 1e-6 ? q with { Zoom = zoom } : q).ToList());
    }

    /// <summary>Punkt unter der Maus (bis 14 px daneben), sonst null.</summary>
    private ZoomPoint? HitZoomPoint(ZoomKey key, Point p)
    {
        ZoomPoint? best = null;
        var bestDist = 14.0;
        foreach (var q in key.Points)
        {
            var d = Math.Sqrt(Math.Pow(q.X * FrameW - p.X, 2) + Math.Pow(q.Y * FrameH - p.Y, 2));
            if (d <= bestDist)
            {
                best = q;
                bestDist = d;
            }
        }

        return best;
    }

    private void SetTrackBox(Point a, Point b)
    {
        Canvas.SetLeft(ZoomTrackBox, Math.Min(a.X, b.X));
        Canvas.SetTop(ZoomTrackBox, Math.Min(a.Y, b.Y));
        ZoomTrackBox.Width = Math.Abs(a.X - b.X);
        ZoomTrackBox.Height = Math.Abs(a.Y - b.Y);
        ZoomTrackBox.Visibility = Visibility.Visible;
    }

    /// <summary>Pfad, Punkte (Nummer, rot = unsicher, groß = aktuelle Zeit) und den gerade gezeigten Ausschnitt zeichnen.</summary>
    private void DrawZoomPath(ZoomKey key, double now, double fw, double fh)
    {
        ZoomPathCanvas.Children.Clear();
        ZoomPathCanvas.Children.Add(new Rectangle { Width = fw, Height = fh, Fill = new SolidColorBrush(Color.FromArgb(0x55, 0, 0, 0)) });
        var violet = Color.FromRgb(0xB4, 0x6B, 0xFF);
        // Automatisch, noch nicht verfolgt: keine vorgegebene Box und kein Punkt 1 (Kev 14.12.: verwirrend)
        var autoEmpty = AutoNotTracked(key);
        var pts = autoEmpty ? new List<ZoomPoint>() : key.Points;
        if (pts.Count > 1)
        {
            var line = new Polyline { Stroke = new SolidColorBrush(violet), StrokeThickness = 2.5, StrokeLineJoin = PenLineJoin.Round };
            var a = pts[0].Time;
            var b = pts[^1].Time;
            var steps = Math.Clamp((int)((b - a) * 30), 20, 600);
            for (var i = 0; i <= steps; i++)
            {
                var v = ZoomPath.PathCenter(key, a + (b - a) * i / steps);
                line.Points.Add(new Point(v.X * fw, v.Y * fh));
            }

            ZoomPathCanvas.Children.Add(line);
        }

        for (var i = 0; i < pts.Count; i++)
        {
            var q = pts[i];
            var current = Math.Abs(q.Time - now) < ZoomPath.SamePointTime;
            var size = current ? 26.0 : 18.0;
            var dot = new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(size / 2),
                Background = new SolidColorBrush(q.Unsure ? Color.FromRgb(0xE0, 0x40, 0x40) : current ? violet : Color.FromRgb(0x2A, 0x21, 0x40)),
                BorderBrush = new SolidColorBrush(current ? Color.FromRgb(0xFF, 0x9B, 0x6A) : Colors.White),
                BorderThickness = new Thickness(current ? 2.5 : 1.5),
                Child = new TextBlock
                {
                    Text = (i + 1).ToString(CultureInfo.InvariantCulture),
                    FontSize = current ? 12 : 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                ToolTip = $"{ZoomTimeLabel(q.Time)} · {q.Zoom.ToString("0.0", Translation.Culture)}×",
            };
            Canvas.SetLeft(dot, q.X * fw - size / 2);
            Canvas.SetTop(dot, q.Y * fh - size / 2);
            ZoomPathCanvas.Children.Add(dot);
        }

        // Was zur aktuellen Zeit zu sehen ist (orange, gestrichelt)
        if (_timeline != null && !autoEmpty)
        {
            var view = _timeline.ZoomAt(TimeSpan.FromSeconds(now));
            if (!view.IsFull)
            {
                var (left, top) = view.Corner;
                var rect = new Rectangle
                {
                    Width = fw * view.Size,
                    Height = fh * view.Size,
                    Stroke = new SolidColorBrush(Color.FromRgb(0xFF, 0x9B, 0x6A)),
                    StrokeThickness = 2,
                    StrokeDashArray = new DoubleCollection { 5, 4 },
                };
                Canvas.SetLeft(rect, left * fw);
                Canvas.SetTop(rect, top * fh);
                ZoomPathCanvas.Children.Add(rect);
            }
        }

        // Anleitung oben im Video, damit klar ist, was ein Klick gerade macht (Kev 12.12.: schwer zu verstehen)
        DrawZoomLive(fw, fh);
        var text = _zoomTrackCts != null
            ? Tr($"{_zoomLiveEngine} verfolgt … {TrackPercent()} %", $"{_zoomLiveEngine} is tracking … {TrackPercent()}%") + (TrackEtaText() is { } etaText ? " · " + etaText : string.Empty) + Tr(" · Esc = abbrechen",
                " · Esc = cancel")
            : _zoomPickBox
            ? Tr($"Zieh einen Rahmen um das, was verfolgt werden soll · {ZoomTimeLabel(_zoomTrackFrom)} bis {ZoomTimeLabel(_zoomTrackTo)} · Esc = abbrechen",
                $"Draw a box around what should be tracked · {ZoomTimeLabel(_zoomTrackFrom)} to {ZoomTimeLabel(_zoomTrackTo)} · Esc = cancel")
            : autoEmpty && AutoWaitsForRange(key)
            ? Tr("Schritt 1: Zeitraum festlegen · orangen Balken unten in der Zoom-Spur ziehen",
                "Step 1: set the time range · drag the orange bar at the bottom of the zoom track")
            : autoEmpty
            ? Tr("Schritt 2: in der Karte „Rahmen um das Objekt ziehen“ klicken", "Step 2: click “Draw a box around the object” in the card")
            : Tr($"Klick ins Bild = Punkt bei {ZoomTimeLabel(now)}", $"Click the picture = point at {ZoomTimeLabel(now)}")
              + (_zoomAutoStep ? Tr($" · danach geht's {StepLabel(_zoomStep)} weiter", $" · then it moves {StepLabel(_zoomStep)} ahead") : Tr($" · dann „Weiter ▶“ in der Karte (+{StepLabel(_zoomStep)})",
                  $" · then “Next ▶” in the card (+{StepLabel(_zoomStep)})"))
              + Tr(" · Punkt ziehen = verschieben · Rechtsklick = löschen", " · drag a point = move · right-click = delete");
        var banner = new Grid { Width = fw, IsHitTestVisible = false };
        banner.Children.Add(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(8, 8, 8, 0),
            Padding = new Thickness(10, 4, 10, 4),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x1C, 0x1A, 0x22)),
            BorderBrush = new SolidColorBrush(_zoomPickBox ? Color.FromRgb(0xFF, 0x9B, 0x6A) : violet),
            BorderThickness = new Thickness(1),
            Child = new TextBlock { Text = text, FontSize = 12.5, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center },
        });
        // Während die KI rechnet, steht der Stand im Ladekreis unten rechts, oben bleibt das Bild frei
        if (_zoomTrackCts == null)
        {
            ZoomPathCanvas.Children.Add(banner);
        }
    }

    /// <summary>Live beim Verfolgen: Spur der bisherigen Treffer und Rahmen auf dem Objekt.</summary>
    private void DrawZoomLive(double fw, double fh)
    {
        if (_zoomLive is not { Count: > 0 } live)
        {
            return;
        }

        var orange = Color.FromRgb(0xF7, 0xA2, 0x7D);
        var trail = new Polyline
        {
            Stroke = new SolidColorBrush(orange),
            StrokeThickness = 2,
            StrokeDashArray = new DoubleCollection { 3, 2 },
            StrokeLineJoin = PenLineJoin.Round,
            Opacity = 0.9,
            IsHitTestVisible = false,
        };
        foreach (var q in live)
        {
            trail.Points.Add(new Point(q.X * fw, q.Y * fh));
        }

        ZoomPathCanvas.Children.Add(trail);
        var last = live[^1];
        var w = Math.Max(16, _zoomLiveSize.W * fw);
        var h = Math.Max(16, _zoomLiveSize.H * fh);
        var box = new Border
        {
            Width = w,
            Height = h,
            BorderBrush = new SolidColorBrush(last.Score < ClipManager.Core.Media.ObjectTracker.LostScore ? Color.FromRgb(0xFF, 0x6B, 0x6B) : orange),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(3),
            IsHitTestVisible = false,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = orange, BlurRadius = 14, ShadowDepth = 0, Opacity = 0.7 },
        };
        Canvas.SetLeft(box, last.X * fw - w / 2);
        Canvas.SetTop(box, last.Y * fh - h / 2);
        ZoomPathCanvas.Children.Add(box);
        var halo = new Rectangle
        {
            Width = w + 12,
            Height = h + 12,
            RadiusX = 5,
            RadiusY = 5,
            Stroke = new SolidColorBrush(Color.FromArgb(0x88, orange.R, orange.G, orange.B)),
            StrokeDashArray = new DoubleCollection { 3, 3 },
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(halo, last.X * fw - w / 2 - 6);
        Canvas.SetTop(halo, last.Y * fh - h / 2 - 6);
        ZoomPathCanvas.Children.Add(halo);
    }

    private int TrackPercent() =>
        _zoomLiveTotal <= 0 ? 0 : (int)Math.Clamp(Math.Round(_zoomLiveSeconds / _zoomLiveTotal * 100), 0, 100);

    private string? TrackEtaText()
    {
        if (_zoomLiveEta is not { } e)
        {
            return _zoomLiveFirst == null ? Tr("KI startet …", "AI is starting …") : null;
        }

        return e < 1.5 ? Tr("gleich fertig", "almost done") : e < 60 ? Tr($"noch ~{Math.Ceiling(e):0} s", $"~{Math.Ceiling(e):0} s left") : Tr($"noch ~{Math.Ceiling(e / 60):0} min",
            $"~{Math.Ceiling(e / 60):0} min left");
    }

    /// <summary>„GPU“ / „CPU“ fürs Abzeichen, wenn schon einmal gerechnet wurde.</summary>
    private static string DeviceShort(string? device) => device switch
    {
        null => string.Empty,
        _ when device.Contains(Tr("Grafik", "Graphics"), StringComparison.OrdinalIgnoreCase) => "GPU",
        _ => "CPU",
    };

    /// <summary>Kachel der Karte: „Fixed“ (kein Erweitert), sonst „Points“ oder „Auto“.</summary>
    private string ZoomModeOf(ZoomKey key) =>
        !key.Advanced ? "Fixed" : _zoomModes.TryGetValue(key.Id, out var m) ? m : "Points";

    private void ZoomKind_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedZoom == null || _timeline == null || SelectedZoomKey is not { } key || sender is not FrameworkElement { Tag: string mode })
        {
            return;
        }

        var wasAdvanced = key.Advanced;
        if (mode != "Fixed")
        {
            _zoomModes[key.Id] = mode;
        }

        _zoomTrackStatus = null;
        if (wasAdvanced != (mode != "Fixed"))
        {
            SetZoomAdvanced(mode != "Fixed");
            return;
        }

        UpdateZoomPanel();
        UpdateZoomVisuals();
    }

    private void ZoomAdvanced_Changed(object sender, RoutedEventArgs e)
    {
        if (_zoomPanelUpdating || _selectedZoom == null || _timeline == null)
        {
            return;
        }

        SetZoomAdvanced(ZoomAdvancedCheck.IsChecked == true);
    }

    private void SetZoomAdvanced(bool on)
    {
        if (_selectedZoom == null || _timeline == null)
        {
            return;
        }

        // Erster Punkt genau auf dem Bild, das gerade zu sehen ist (Kev 13.12.: lag vorher einen Übergang später).
        // Die Fahrt rein (Raute) rückt dafür um den Übergang nach vorne.
        var first = Math.Round(Position.TotalSeconds, 3);
        _timeline.UpdateZoom(_selectedZoom, k =>
        {
            k.Advanced = on;
            if (on && k.Points.Count == 0)
            {
                k.Points.Add(new ZoomPoint(first, k.X, k.Y, k.Zoom));
            }
        });
        _zoomTrackStatus = null;
        if (on)
        {
            _zoomEditing = true;
            SetPlaying(false);
        }

        UpdateZoomPanel();
        UpdateZoomVisuals();
    }

    private void ZoomSmooth_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_zoomPanelUpdating && _selectedZoom != null)
        {
            var value = Math.Round(e.NewValue, 2);
            _timeline?.UpdateZoom(_selectedZoom, k => k.Smooth = value, recordUndo: false);
        }
    }

    private void ZoomRampOut_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_zoomPanelUpdating && _selectedZoom != null)
        {
            var value = Math.Round(e.NewValue, 1);
            _timeline?.UpdateZoom(_selectedZoom, k => k.RampOut = value, recordUndo: false);
        }
    }

    // ---------- Verfolgen ----------

    private void ZoomTrack_Click(object sender, RoutedEventArgs e)
    {
        if (_zoomTrackCts != null)
        {
            _zoomTrackCts.Cancel();
            return;
        }

        _zoomTrackStatus = null;
        if (_zoomPickBox)
        {
            _zoomPickBox = false;
        }
        else if (SelectedZoomKey is { } key)
        {
            EnsureTrackRange(key);
            if (_zoomTrackTo - _zoomTrackFrom < 0.3)
            {
                _zoomTrackStatus = Tr("„Bis“ muss nach „Von“ liegen.", "“To” has to come after “From”.");
            }
            else
            {
                // Zum Anfang springen, dort wird der Rahmen gezogen
                _zoomPickBox = true;
                _zoomEditing = true;
                SetPlaying(false);
                Seek(TimeSpan.FromSeconds(_zoomTrackFrom));
            }
        }

        ZoomEditCanvas.Cursor = _zoomPickBox ? Cursors.Cross : null;
        UpdateZoomPanel();
        UpdateZoomVisuals();
    }

    /// <summary>Von/Bis fürs Verfolgen: pro Raute, Standard = Abspielkopf bis 5 s später.</summary>
    private void EnsureTrackRange(ZoomKey key)
    {
        if (_zoomTrackRangeFor == key.Id || _timeline == null)
        {
            return;
        }

        _zoomTrackRangeFor = key.Id;
        var duration = _timeline.Duration.TotalSeconds;
        _zoomTrackFrom = Math.Clamp(Position.TotalSeconds, 0, Math.Max(0, duration - 0.5));
        _zoomTrackTo = Math.Min(duration, _zoomTrackFrom + 5);
    }

    private void ZoomTrackFrom_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedZoomKey is not { } key || _timeline == null)
        {
            return;
        }

        EnsureTrackRange(key);
        _zoomTrackFrom = Position.TotalSeconds;
        if (_zoomTrackTo <= _zoomTrackFrom + 0.3)
        {
            _zoomTrackTo = Math.Min(_timeline.Duration.TotalSeconds, _zoomTrackFrom + 5);
        }

        _zoomTrackTo = Math.Min(_zoomTrackTo, _zoomTrackFrom + ZoomTrackMaxSeconds);
        _zoomTrackStatus = null;
        _zoomRangeSet.Add(key.Id);
        UpdateZoomPanel();
        UpdateZoomVisuals();
    }

    private void ZoomTrackTo_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedZoomKey is not { } key || _timeline == null)
        {
            return;
        }

        EnsureTrackRange(key);
        var t = Position.TotalSeconds;
        _zoomTrackStatus = null;
        if (t <= _zoomTrackFrom + 0.3)
        {
            _zoomTrackStatus = Tr("„Bis“ muss nach „Von“ liegen: erst weiterspulen, dann „bis“ anklicken.",
                "“To” has to come after “From”: move ahead first, then click “to”.");
        }
        else if (t - _zoomTrackFrom > ZoomTrackMaxSeconds)
        {
            _zoomTrackTo = _zoomTrackFrom + ZoomTrackMaxSeconds;
            _zoomTrackStatus = Tr($"Höchstens {ZoomTrackMaxSeconds:0} s am Stück, „bis“ ist auf {ZoomTimeLabel(_zoomTrackTo)} gesetzt.",
                $"At most {ZoomTrackMaxSeconds:0} s at a time, “to” is set to {ZoomTimeLabel(_zoomTrackTo)}.");
        }
        else
        {
            _zoomTrackTo = t;
        }

        if (t > _zoomTrackFrom + 0.3)
        {
            _zoomRangeSet.Add(key.Id);
        }

        UpdateZoomPanel();
        UpdateZoomVisuals();
    }

    // ---------- Punkte per Hand ----------

    private void ZoomAddPoint_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedZoomKey is not { } key || _selectedZoom == null || _timeline == null)
        {
            return;
        }

        // Neuer Punkt dort, wo der Zoom gerade hinschaut (danach im Video an die richtige Stelle ziehen)
        var t = Math.Round(Position.TotalSeconds, 3);
        var view = _timeline.ZoomAt(TimeSpan.FromSeconds(t));
        var near = key.Points.OrderBy(q => Math.Abs(q.Time - t)).FirstOrDefault();
        var x = view.IsFull ? near?.X ?? 0.5 : view.X;
        var y = view.IsFull ? near?.Y ?? 0.5 : view.Y;
        _timeline.UpdateZoom(_selectedZoom, k =>
        {
            var zoom = InheritedZoom(k, t);
            k.Points.RemoveAll(q => Math.Abs(q.Time - t) < ZoomPath.SamePointTime);
            k.Points.Add(new ZoomPoint(t, x, y, zoom));
        });
        _zoomEditing = true;
        SetPlaying(false);
        _zoomTrackStatus = Tr($"Punkt bei {ZoomTimeLabel(t)} gesetzt. Zieh ihn im Video an die richtige Stelle.",
            $"Point set at {ZoomTimeLabel(t)}. Drag it to the right spot in the video.");
        UpdateZoomPanel();
        UpdateZoomVisuals();
    }

    /// <summary>
    /// Zoom für einen neuen Punkt zur Zeit t: ein Punkt zur selben Zeit behält seinen Zoom,
    /// sonst gilt der Zoom des Punkts davor (Kev 13.12.: bleibt gleich, bis man ihn ändert),
    /// ohne Punkt davor der nächste danach, sonst der Zoom der Raute.
    /// </summary>
    private static double InheritedZoom(ZoomKey k, double t)
    {
        var same = k.Points.FirstOrDefault(q => Math.Abs(q.Time - t) < ZoomPath.SamePointTime);
        if (same != null)
        {
            return same.Zoom;
        }

        var before = k.Points.Where(q => q.Time < t).OrderByDescending(q => q.Time).FirstOrDefault();
        var after = k.Points.Where(q => q.Time > t).OrderBy(q => q.Time).FirstOrDefault();
        return (before ?? after)?.Zoom ?? k.Zoom;
    }

    private static string StepLabel(double s) => s.ToString("0.##", Translation.Culture) + " s";

    private void ZoomStep_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag })
        {
            _zoomStep = double.Parse(tag, CultureInfo.InvariantCulture);
            _zoomTrackStatus = null;
            UpdateZoomPanel();
            UpdateZoomVisuals();
        }
    }

    private void ZoomStepNext_Click(object sender, RoutedEventArgs e) => ZoomStepBy(_zoomStep);

    private void ZoomStepBack_Click(object sender, RoutedEventArgs e) => ZoomStepBy(-_zoomStep);

    /// <summary>Bild für Bild: Video um den Abstand weiter/zurück, Punkte-Modus an.</summary>
    private void ZoomStepBy(double delta)
    {
        if (_timeline == null)
        {
            return;
        }

        SetPlaying(false);
        _zoomEditing = true;
        var t = Math.Clamp(Position.TotalSeconds + delta, 0, _timeline.Duration.TotalSeconds);
        Seek(TimeSpan.FromSeconds(t));
        _zoomTrackStatus = null;
        UpdateZoomPanel();
        UpdateZoomVisuals();
    }

    private void ZoomAutoStep_Changed(object sender, RoutedEventArgs e)
    {
        if (!_zoomPanelUpdating)
        {
            _zoomAutoStep = ZoomAutoStepCheck.IsChecked == true;
            _zoomTrackStatus = null;
            UpdateZoomPanel();
            UpdateZoomVisuals();
        }
    }

    /// <summary>Liste aller Punkte: Nummer, Zeit, Zoom, unsicher; Klick = hinspringen, ✕ = löschen.</summary>
    private void FillZoomPointsList(ZoomKey key)
    {
        var now = Position.TotalSeconds;
        var signature = string.Join(";", key.Points.Select(q =>
            $"{q.Time:0.000},{q.Zoom:0.0},{q.Unsure},{Math.Abs(q.Time - now) < ZoomPath.SamePointTime}"));
        if (signature == _zoomPointsSignature)
        {
            return;
        }

        _zoomPointsSignature = signature;
        ZoomPointsList.Children.Clear();
        var canDelete = key.Points.Count > 1;
        var dim = new SolidColorBrush(Color.FromRgb(0xA5, 0xA5, 0xAD));
        var red = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B));
        var rowBack = new SolidColorBrush(Color.FromRgb(0x1D, 0x1D, 0x22));
        var rowHover = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x31));
        var rowCurrent = new SolidColorBrush(Color.FromArgb(0x66, 0xB4, 0x6B, 0xFF));
        for (var i = 0; i < key.Points.Count; i++)
        {
            var q = key.Points[i];
            var current = Math.Abs(q.Time - now) < ZoomPath.SamePointTime;
            var time = q.Time;

            // Zeile wie in der Vorschau: Punkt (rot = unsicher), „P1 · 1:13,9“, Zoom, ✕
            var line = new DockPanel { LastChildFill = true };
            var delete = new Button
            {
                Content = "✕",
                Width = 24,
                Height = 24,
                Margin = new Thickness(8, 0, 0, 0),
                FontSize = 11,
                Focusable = false,
                Cursor = Cursors.Hand,
                IsEnabled = canDelete,
                ToolTip = canDelete ? Tr("Punkt löschen", "Delete point") : Tr("Der letzte Punkt bleibt (oben „Fest“ = normaler Zoom)",
                    "The last point stays (“Fixed” at the top = normal zoom)"),
                Template = MiniButtonTemplate(),
            };
            delete.Click += (_, _) => DeleteZoomPoint(time);
            DockPanel.SetDock(delete, Dock.Right);
            line.Children.Add(delete);

            var zoomText = new TextBlock
            {
                Text = q.Zoom.ToString("0.#", Translation.Culture) + "×",
                FontSize = 12.5,
                Foreground = dim,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(zoomText, Dock.Right);
            line.Children.Add(zoomText);

            var dot = new Ellipse
            {
                Width = 8,
                Height = 8,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (q.Unsure)
            {
                dot.Fill = red;
            }
            else
            {
                dot.SetResourceReference(Shape.FillProperty, "AccentButtonBackground");
            }

            DockPanel.SetDock(dot, Dock.Left);
            line.Children.Add(dot);
            line.Children.Add(new TextBlock
            {
                Text = $"P{i + 1} · {ZoomTimeLabel(q.Time)}" + (q.Unsure ? Tr(" · unsicher", " · unsure") : string.Empty),
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = q.Unsure ? red : Brushes.White,
                FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal,
            });

            var row = new Border
            {
                Margin = new Thickness(0, 0, 4, 4),
                Padding = new Thickness(8, 3, 4, 3),
                CornerRadius = new CornerRadius(6),
                Background = current ? rowCurrent : rowBack,
                Cursor = Cursors.Hand,
                ToolTip = Tr("Hinspringen", "Jump there"),
                Child = line,
            };
            row.MouseEnter += (_, _) => { if (!current) row.Background = rowHover; };
            row.MouseLeave += (_, _) => { if (!current) row.Background = rowBack; };
            row.MouseLeftButtonUp += (_, ev) =>
            {
                ev.Handled = true;
                _zoomEditing = true;
                SetPlaying(false);
                Seek(TimeSpan.FromSeconds(time));
                UpdateZoomPanel();
                UpdateZoomVisuals();
            };
            ZoomPointsList.Children.Add(row);
        }
    }

    /// <summary>Kleiner dunkler Knopf (✕ in der Punkte-Liste).</summary>
    private static ControlTemplate MiniButtonTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border), "Bd");
        border.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(0x2F, 0x2F, 0x35)));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(0x45, 0x45, 0x4E)), "Bd"));
        template.Triggers.Add(hover);
        var off = new Trigger { Property = IsEnabledProperty, Value = false };
        off.Setters.Add(new Setter(OpacityProperty, 0.35));
        template.Triggers.Add(off);
        return template;
    }

    private void DeleteZoomPoint(double time)
    {
        if (_selectedZoom == null || _timeline == null || SelectedZoomKey is not { Points.Count: > 1 })
        {
            return;
        }

        _timeline.UpdateZoom(_selectedZoom, k => k.Points.RemoveAll(q => Math.Abs(q.Time - time) < 1e-6));
        _zoomTrackStatus = null;
        UpdateZoomPanel();
        UpdateZoomVisuals();
    }

    private async Task TrackFromBoxAsync(Rect box)
    {
        _zoomPickBox = false;
        ZoomEditCanvas.Cursor = null;
        ZoomTrackBox.Visibility = Visibility.Collapsed;
        var id = _selectedZoom;
        var ffmpeg = App.LocateFfmpeg();
        if (id == null || _timeline == null || box.Width < 6 || box.Height < 6 || FrameW < 2 || FrameH < 2)
        {
            UpdateZoomPanel();
            return;
        }

        if (ffmpeg == null)
        {
            _zoomTrackStatus = Tr("FFmpeg fehlt, Verfolgen geht nicht.", "FFmpeg is missing, tracking doesn't work.");
            UpdateZoomPanel();
            return;
        }

        var start = _zoomTrackFrom;
        var max = Math.Min(Math.Min(ZoomTrackMaxSeconds, _zoomTrackTo - start), _timeline.Duration.TotalSeconds - start);
        var frac = (box.X / FrameW, box.Y / FrameH, box.Width / FrameW, box.Height / FrameH);
        using var cts = new CancellationTokenSource();
        _zoomTrackCts = cts;
        _zoomTrackStatus = null;
        _zoomEditing = true;
        _zoomLive = new List<ClipManager.Core.Media.TrackSample>();
        _zoomLiveSize = (frac.Item3, frac.Item4);
        _zoomLiveSeconds = 0;
        _zoomLiveTotal = max;
        _zoomLiveFps = App.Settings.Sam2Tracking ? AiTracking.Sam2Fps : ClipManager.Core.Media.GrayFrameReader.Fps;
        _zoomLiveEngine = App.Settings.Sam2Tracking ? "SAM 2" : Tr("KI", "AI");
        _zoomLiveClock = System.Diagnostics.Stopwatch.StartNew();
        _zoomLiveFirst = null;
        _zoomLiveEta = null;
        TimelineView.TrackDone = start;
        UpdateZoomPanel();
        UpdateZoomVisuals();
        try
        {
            var progress = new Progress<double>(s =>
            {
                if (_clipReleased || _zoomTrackCts != cts || _zoomLiveClock == null)
                {
                    return;
                }

                // Restzeit aus dem bisherigen Tempo; Zählung erst ab dem ersten Bild (vorher lädt die KI)
                var wall = _zoomLiveClock.Elapsed.TotalSeconds;
                _zoomLiveSeconds = s;
                if (_zoomLiveFirst is not { } first)
                {
                    _zoomLiveFirst = (wall, s);
                }
                else if (s > first.Secs + 0.05 && wall > first.Wall + 0.3)
                {
                    var rate = (s - first.Secs) / (wall - first.Wall);
                    var eta = Math.Max(0, (_zoomLiveTotal - s) / rate);
                    _zoomLiveEta = _zoomLiveEta is { } old ? old * 0.7 + eta * 0.3 : eta;
                }

                TimelineView.TrackDone = start + s;
                UpdateZoomPanel();
            });
            var live = new Progress<ClipManager.Core.Media.TrackSample>(sample =>
            {
                if (_clipReleased || _zoomTrackCts != cts || _zoomLive == null)
                {
                    return;
                }

                _zoomLive.Add(sample);
                var at = TimeSpan.FromSeconds(sample.Time);
                ScrubTo(at);
                UpdateZoomVisuals(at);
            });
            var kind = App.Settings.Sam2Tracking ? TrackerKind.Sam2 : TrackerKind.Vit;
            var (sourceWidth, sourceHeight, token) = (_info?.Width ?? 0, _info?.Height ?? 0, cts.Token);
            var tracking = Task.Run(() => AiTracking.TrackAsync(
                ffmpeg.Ffmpeg, _clip.Path, start, max, sourceWidth, sourceHeight, frac, kind,
                App.VitModelPath, App.Sam2Folder, progress, token, m => Log.Info(m), live));
            _zoomTrackTask = tracking;
            var run = await tracking;
            if (_clipReleased)
            {
                return;
            }

            var samples = run.Samples;
            if (run.Kind == TrackerKind.Sam2)
            {
                _lastSam2Device = run.Device;
            }
            else if (run.Kind == TrackerKind.Vit)
            {
                _lastVitDevice = run.Device;
            }
            Log.Info($"Verfolgt mit {run.Kind} auf {run.Device}: {samples.Count} Treffer");
            var zoom = _timeline.FindZoom(id)?.Zoom ?? 2;
            var points = ClipManager.Core.Media.ObjectTracker.ToPoints(samples, zoom);
            if (points.Count < 2 || _timeline.FindZoom(id) == null)
            {
                _zoomTrackStatus = Tr("Nicht gefunden. Zieh den Rahmen etwas größer um das Objekt, oder setz die Punkte per Hand.",
                    "Not found. Draw the box a little bigger around the object, or set the points by hand.");
                return;
            }

            var end = samples[^1].Time;
            _timeline.UpdateZoom(id, k =>
            {
                var keep = k.Points.Where(p => p.Time < start - 0.01 || p.Time > end + 0.01).ToList();
                keep.AddRange(points);
                k.Points = keep;
            });
            var unsure = points.Count(p => p.Unsure);
            var lost = !cts.IsCancellationRequested && end < start + max - 0.2;
            var by = run.Kind switch
            {
                TrackerKind.Sam2 => "SAM 2",
                TrackerKind.Vit => Tr("KI", "AI"),
                _ => Tr("ohne KI", "without AI"),
            };
            _zoomTrackStatus = Tr($"{ZoomTimeLabel(start)} bis {ZoomTimeLabel(end)} verfolgt ({by}, {run.Device}), {points.Count} Punkte",
                $"Tracked {ZoomTimeLabel(start)} to {ZoomTimeLabel(end)} ({by}, {run.Device}), {points.Count} points")
                + (unsure > 0 ? Tr($", {unsure} unsicher (rot, bitte prüfen)", $", {unsure} unsure (red, please check)") : string.Empty) + "."
                + (lost ? Tr($" Bei {ZoomTimeLabel(end)} verloren: dort einen Punkt per Hand setzen und von da neu verfolgen.",
                    $" Lost at {ZoomTimeLabel(end)}: set a point there by hand and track again from there.") : string.Empty);
        }
        catch (OperationCanceledException) when (_clipReleased)
        {
            // Editor wurde geschlossen
        }
        catch (Exception ex)
        {
            Log.Error($"Verfolgen in \"{_clip.Path}\" fehlgeschlagen", ex);
            _zoomTrackStatus = Tr("Verfolgen hat nicht geklappt (Details im Log).", "Tracking didn't work (details in the log).");
        }
        finally
        {
            if (_zoomTrackCts == cts)
            {
                _zoomTrackCts = null;
                _zoomLive = null;
                _zoomLiveClock = null;
                TimelineView.TrackDone = null;
            }

            if (!_clipReleased)
            {
                UpdateZoomPanel();
                UpdateZoomVisuals();
            }
        }
    }

    private void ZoomEdit_MouseMove(object sender, MouseEventArgs e)
    {
        if (_zoomBoxStart is { } boxStart)
        {
            e.Handled = true;
            SetTrackBox(boxStart, e.GetPosition(VideoFrame));
            return;
        }

        if (_zoomPointTime is { } pointTime && _selectedZoom != null && _timeline != null && FrameW >= 2 && FrameH >= 2)
        {
            e.Handled = true;
            var mp = e.GetPosition(VideoFrame);
            var x = Math.Clamp(mp.X / FrameW, 0, 1);
            var y = Math.Clamp(mp.Y / FrameH, 0, 1);
            _zoomMoved = true;
            _timeline.UpdateZoom(_selectedZoom, k =>
                k.Points = k.Points.Select(q => Math.Abs(q.Time - pointTime) < 1e-6 ? q with { X = x, Y = y, Unsure = false } : q).ToList(),
                recordUndo: false);
            return;
        }

        if (_zoomDrag == ZoomDrag.None || _zoomDragOrig is not { } orig || _selectedZoom == null || _timeline == null)
        {
            return;
        }

        e.Handled = true;
        var fw = FrameW;
        var fh = FrameH;
        if (fw < 2 || fh < 2)
        {
            return;
        }

        var p = e.GetPosition(VideoFrame);
        if (Math.Abs(p.X - _zoomDragStart.X) + Math.Abs(p.Y - _zoomDragStart.Y) >= 2)
        {
            _zoomMoved = true;
        }

        var start = new ZoomView(orig.Zoom, orig.X, orig.Y).Clamped();
        if (_zoomDrag == ZoomDrag.Move)
        {
            var x = start.X + (p.X - _zoomDragStart.X) / fw;
            var y = start.Y + (p.Y - _zoomDragStart.Y) / fh;
            var moved = new ZoomView(start.Zoom, x, y).Clamped();
            _timeline.UpdateZoom(_selectedZoom, k =>
            {
                k.X = moved.X;
                k.Y = moved.Y;
            }, recordUndo: false);
        }
        else
        {
            // Linke obere Ecke bleibt, Seitenverhältnis bleibt wie das Video.
            var (left, top) = start.Corner;
            var size = Math.Max((p.X / fw) - left, (p.Y / fh) - top);
            size = Math.Clamp(size, 1 / ZoomPath.MaxZoom, Math.Min(1 - left, 1 - top));
            var zoom = Math.Round(1 / size, 2);
            _timeline.UpdateZoom(_selectedZoom, k =>
            {
                k.Zoom = Math.Clamp(zoom, 1, ZoomPath.MaxZoom);
                k.X = left + size / 2;
                k.Y = top + size / 2;
            }, recordUndo: false);
        }
    }

    private void ZoomEdit_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_zoomBoxStart is { } boxStart)
        {
            e.Handled = true;
            var end = e.GetPosition(VideoFrame);
            _zoomBoxStart = null;
            ZoomEditCanvas.ReleaseMouseCapture();
            _ = TrackFromBoxAsync(new Rect(boxStart, end));
            return;
        }

        if (_zoomPointTime != null)
        {
            e.Handled = true;
            EndPointDrag();
            return;
        }

        if (_zoomDrag != ZoomDrag.None)
        {
            e.Handled = true;
            EndZoomDrag();
        }
    }

    private void ZoomEdit_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_zoomBoxStart != null)
        {
            // Rahmen abgebrochen (z. B. Fenster gewechselt)
            _zoomBoxStart = null;
            ZoomTrackBox.Visibility = Visibility.Collapsed;
        }

        EndPointDrag();
        EndZoomDrag();
    }

    private void EndPointDrag()
    {
        if (_zoomPointTime == null)
        {
            return;
        }

        _zoomPointTime = null;
        if (Mouse.Captured == ZoomEditCanvas)
        {
            ZoomEditCanvas.ReleaseMouseCapture();
        }

        if (!_zoomMoved)
        {
            // Nur angeklickt: leeren Rückgängig-Schritt wieder weg.
            _timeline?.Undo();
        }

        if (_zoomNewPoint && _zoomAutoStep && _timeline != null)
        {
            // Neuer Punkt gesetzt: ein Stück weiter, damit man direkt den nächsten setzen kann
            var next = Math.Min(Position.TotalSeconds + _zoomStep, _timeline.Duration.TotalSeconds);
            Seek(TimeSpan.FromSeconds(next));
        }

        _zoomNewPoint = false;
    }

    private void EndZoomDrag()
    {
        if (_zoomDrag == ZoomDrag.None)
        {
            return;
        }

        var moved = _zoomMoved;
        _zoomDrag = ZoomDrag.None;
        _zoomDragOrig = null;
        if (Mouse.Captured is UIElement captured && (captured == ZoomRect || captured == ZoomGrip))
        {
            captured.ReleaseMouseCapture();
        }

        if (!moved)
        {
            // Nur geklickt: leeren Rückgängig-Schritt wieder weg.
            _timeline?.Undo();
        }
    }
}
