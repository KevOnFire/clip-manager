using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using ClipManager.Core.Splash;

namespace ClipManager.Splash;

/// <summary>
/// Fläche, auf der ein Startbildschirm läuft. Im Startfenster kommt der Ladestand von außen (<see cref="SetStep"/>),
/// in den Einstellungen spielt <see cref="Demo"/> einen ausgedachten Ladevorgang in Schleife.
/// </summary>
internal sealed class SplashStage : FrameworkElement
{
    /// <summary>So lange dauert das Verschwinden.</summary>
    private const double ExitSeconds = 0.65;

    /// <summary>Höchstens so viel Ladestand pro Sekunde: lädt Clippy schneller, wäre die Animation sonst nicht zu sehen.</summary>
    private const double MaxSpeed = 0.62;

    private readonly SplashPainter _painter = new();
    private readonly Stopwatch _clock = new();
    private readonly bool _animate = SystemParameters.ClientAreaAnimation;
    private bool _ticking;
    private Window? _demoWindow;

    /// <summary>Bilder, bevor die Uhr losläuft: das erste dauert (Schriften, Leuchten), sonst wäre der Einstieg schon vorbei.</summary>
    private int _warmUp = 2;
    private double _last;
    private double _target;
    private double _shown;
    private double _doneAt = -1;
    private double _exitAt = -1;
    private string _step = Tr("Startet …", "Starting …");

    public string Design { get; private set; } = SplashDesigns.Default;

    public IReadOnlyList<string> Colors { get; private set; } = SplashDesigns.Find(null).Colors;

    public string Version { get; set; } = "";

    /// <summary>Vorschau: Ladevorgang vorspielen, in Schleife, solange die Fläche zu sehen ist.</summary>
    public bool Demo { get; init; }

    /// <summary>Standbild: fertig geladen, keine Bewegung (kleine Kacheln in den Einstellungen).</summary>
    public bool Still { get; init; }

    /// <summary>Alles geladen und kurz gezeigt.</summary>
    public event Action? Finished;

    /// <summary>Komplett verschwunden.</summary>
    public event Action? Gone;

    public SplashStage()
    {
        IsHitTestVisible = false;
        IsVisibleChanged += (_, _) => UpdateTicking();
        Loaded += (_, _) =>
        {
            WatchWindow(Demo ? Window.GetWindow(this) : null);
            UpdateTicking();
        };
        Unloaded += (_, _) =>
        {
            WatchWindow(null);
            Tick(false);
        };
    }

    public void Show(string design, IReadOnlyList<string> colors)
    {
        var restart = design != Design;
        Design = design;
        Colors = colors;
        _painter.Forget();
        if (restart)
        {
            Restart();
        }

        InvalidateVisual();
    }

    /// <summary>Von vorne abspielen.</summary>
    public void Restart()
    {
        _clock.Reset();
        _warmUp = 2;
        _last = _shown = _target = 0;
        _doneAt = _exitAt = -1;
        InvalidateVisual();
    }

    public void SetStep(string text, double percent)
    {
        _step = text;
        _target = Math.Clamp(percent / 100, 0, 1);
        if (!_animate)
        {
            InvalidateVisual();
        }
    }

    public void Exit()
    {
        if (_exitAt < 0)
        {
            _exitAt = _clock.Elapsed.TotalSeconds;
        }
    }

    private void UpdateTicking() => Tick(IsVisible && IsLoaded && !Still
        && (!Demo || (_animate && _demoWindow is { IsActive: true })));

    /// <summary>Die Vorschau macht Pause, solange man woanders ist (z.B. im Spiel).</summary>
    private void WatchWindow(Window? window)
    {
        if (_demoWindow != null)
        {
            _demoWindow.Activated -= OnWindowActive;
            _demoWindow.Deactivated -= OnWindowActive;
        }

        _demoWindow = window;
        if (window != null)
        {
            window.Activated += OnWindowActive;
            window.Deactivated += OnWindowActive;
        }
    }

    private void OnWindowActive(object? sender, EventArgs e) => UpdateTicking();

    private void Tick(bool on)
    {
        if (on == _ticking)
        {
            return;
        }

        _ticking = on;
        if (on)
        {
            if (_warmUp == 0)
            {
                _clock.Start();
            }

            CompositionTarget.Rendering += OnFrame;
        }
        else
        {
            CompositionTarget.Rendering -= OnFrame;
            _clock.Stop();
        }
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (_warmUp > 0)
        {
            if (--_warmUp == 0)
            {
                _clock.Restart();
            }

            InvalidateVisual();
            return;
        }

        var now = _clock.Elapsed.TotalSeconds;
        // Nach einem Hänger nicht springen
        var dt = Math.Min(0.1, now - _last);
        // Vorschau: 30 Bilder pro Sekunde reichen
        if (dt < (Demo ? 0.03 : 0.004))
        {
            return;
        }

        _last = now;
        if (Demo)
        {
            DemoSteps(now);
        }

        var before = _shown;
        _shown = _animate
            ? Math.Min(_target, _shown + Math.Min(MaxSpeed * dt, Math.Max(0.12 * dt, (_target - _shown) * (1 - Math.Exp(-dt * 7)))))
            : _target;
        if (_shown >= 1 && _doneAt < 0)
        {
            _doneAt = now;
        }

        if (_doneAt >= 0 && now - _doneAt >= (_animate ? SplashScenes.HoldSeconds(Design) : 0.1))
        {
            Finished?.Invoke();
            Finished = null;
        }

        if (_exitAt >= 0 && now - _exitAt >= ExitSeconds)
        {
            Gone?.Invoke();
            Gone = null;
        }

        if (_animate || _exitAt >= 0 || _shown != before)
        {
            InvalidateVisual();
        }
    }

    private void DemoSteps(double now)
    {
        (_step, _target) = now switch
        {
            < 0.4 => (Tr("Einstellungen laden …", "Loading settings …"), 0.12),
            < 0.9 => (Tr("FFmpeg suchen …", "Looking for FFmpeg …"), 0.4),
            < 1.5 => (Tr("Grafikkarte prüfen …", "Checking graphics card …"), 0.55),
            < 2.4 => (Tr("Clips einlesen …", "Reading clips …"), 0.8),
            _ => (Tr("Fertig", "Done"), 1.0),
        };
        if (_doneAt >= 0 && now - _doneAt > 1.4)
        {
            Exit();
        }

        if (_exitAt >= 0 && now - _exitAt > ExitSeconds + 0.4)
        {
            Restart();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        var scale = Math.Min(ActualWidth / SplashScenes.Width, ActualHeight / SplashScenes.Height);
        if (Still)
        {
            scale *= SplashScenes.TileZoom(Design);
        }

        if (scale <= 0 || Colors.Count == 0)
        {
            return;
        }

        var now = _clock.Elapsed.TotalSeconds;
        // Ohne Windows-Animationen (und als Kachel) gleich alles fertig aufgebaut zeigen
        var fixedView = Still || !_animate;
        var frame = new SplashFrame(
            fixedView ? 6 : now,
            Still || (Demo && !_animate) ? 1 : _shown,
            _exitAt < 0 || fixedView ? 0 : Math.Clamp((now - _exitAt) / ExitSeconds, 0, 1),
            Colors,
            Still || (Demo && !_animate) ? Tr("Fertig", "Done") : _step,
            Version,
            fixedView ? (Still || Demo || _shown >= 1 ? 60 : 0) : _doneAt < 0 ? 0 : now - _doneAt);
        if (_exitAt >= 0 && now - _exitAt >= ExitSeconds)
        {
            return;
        }

        _painter.Begin(dc, scale * VisualTreeHelper.GetDpi(this).DpiScaleX);
        using (_painter.At(ActualWidth / 2, ActualHeight / 2, scale))
        {
            SplashScenes.Draw(_painter, Design, frame);
        }
    }
}
