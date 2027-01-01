namespace ClippyRekorder;

/// <summary>
/// Klemmt die Aufnahme, oder ist der Bildschirm wirklich schwarz (Spiel startet, Ladebildschirm)? Windows Graphics Capture hilft nur im
/// ersten Fall. Ist auf dem echten Bildschirm etwas zu sehen (<see cref="ScreenLook"/>), geht es deshalb schnell. Sonst dauert es länger,
/// aber nicht ewig: Manche Spiele im exklusiven Vollbild sieht auch der Blick auf den Bildschirm nur schwarz.
/// </summary>
/// <param name="blind">So lange, wenn dort nichts zu sehen ist.</param>
internal sealed class Blackout(long blind = 20000)
{
    public const long Sighted = 4000;

    private long _since = -1, _seenSince = -1;

    public void Reset() => (_since, _seenSince) = (-1, -1);

    /// <summary>Etwa jede Sekunde, solange nichts ankommt.</summary>
    /// <param name="seen">Auf dem Bildschirm ist etwas zu sehen.</param>
    /// <param name="sighted">So lange muss dort etwas zu sehen sein, während hier nichts ankommt.</param>
    /// <returns>Es liegt an der Aufnahme, also anders versuchen.</returns>
    public bool Look(bool seen, long now, long sighted = Sighted)
    {
        _since = _since < 0 ? now : _since;
        _seenSince = !seen ? -1 : _seenSince < 0 ? now : _seenSince;
        return _seenSince >= 0 && now - _seenSince >= sighted || now - _since >= blind;
    }
}

/// <summary>
/// Bleibt das Bild vom Bildschirm schwarz, nimmt OBS ihn auf dem anderen Weg auf (DXGI oder Windows Graphics Capture). Welcher bei welchem
/// Spiel und Treiber schwarz bleibt, lässt sich vorher nicht sagen. Ist wirklich alles schwarz (Ladebildschirm, Sperrbildschirm), schadet
/// das Wechseln nicht, es wird dann aber immer seltener.
/// Auf WGC bleibt es nur so lange wie nötig: Hat DXGI wieder ein Bild, geht es zurück. Wo Windows dabei einen gelben Rahmen zeichnet
/// (<see cref="Border"/>), wird DXGI nur neu gestartet. WGC kommt dort allein dann, wenn DXGI noch gar kein Bild hatte, seit die Aufnahme läuft.
/// </summary>
/// <param name="avoidWgc">WGC hätte einen Rahmen.</param>
/// <param name="dxgiWorks">DXGI hatte auf diesem PC schon einmal ein Bild, seit die Aufnahme läuft.</param>
internal sealed class MonitorGuard(int method, bool avoidWgc = false, bool dxgiWorks = false)
{
    public const int Dxgi = 1, Wgc = 2;

    private const long FirstPause = 30000, LongestPause = 600000;

    private const long FirstProbe = 2000, NextProbe = 10000, StableFor = 60000;

    private readonly Blackout _blackout = avoidWgc ? new(long.MaxValue) : new();

    /// <summary>Hat der Nutzer selbst WGC eingestellt, bleibt es dabei.</summary>
    private readonly bool _wantsWgc = method == Wgc && !avoidWgc;

    private long _probeAt = -1, _probePause = NextProbe, _backSince = -1;

    private long _waitUntil, _pause = FirstPause;
    private int _tries;

    /// <summary>Wie in OBS: 0 = sucht OBS aus, am PC meistens DXGI.</summary>
    public int Method { get; private set; } = avoidWgc ? Dxgi : method;

    public bool DxgiWorks { get; private set; } = dxgiWorks;

    /// <summary>Seit dem letzten Wechsel war noch kein Bild da.</summary>
    public bool IsTrying { get; private set; }

    /// <summary>Etwa jede Sekunde, solange aufgenommen wird.</summary>
    /// <param name="black">null = weiß man gerade nicht.</param>
    /// <param name="seen">Auf dem echten Bildschirm ist etwas zu sehen. Zählt nur, wenn es schwarz ist.</param>
    /// <returns>Jetzt mit <see cref="Method"/> neu anfangen.</returns>
    public bool Look(bool? black, long now, bool seen = false)
    {
        if (black is not { } isBlack)
        {
            return false;
        }

        if (!isBlack)
        {
            DxgiWorks |= Method == Dxgi;
            if (IsTrying && Method == Wgc && !_wantsWgc)
            {
                _probeAt = now + (_probePause == NextProbe ? FirstProbe : _probePause);
            }
            else if (_backSince >= 0 && now - _backSince >= StableFor)
            {
                (_probePause, _backSince) = (NextProbe, -1);
            }

            _blackout.Reset();
            (_tries, _pause, _waitUntil, IsTrying) = (0, FirstPause, 0, false);
            return false;
        }

        if (!_blackout.Look(seen, now) || now < _waitUntil)
        {
            return false;
        }

        Method = Method == Wgc || avoidWgc && (DxgiWorks || _tries % 2 == 0) ? Dxgi : Wgc;
        _blackout.Reset();
        (IsTrying, _probeAt, _backSince) = (true, -1, -1);
        if (++_tries % 2 == 0)
        {
            // Beide Wege sind schwarz, dann ist es wohl der Bildschirm selbst
            _waitUntil = now + _pause;
            _pause = Math.Min(_pause * 2, LongestPause);
        }

        return true;
    }

    /// <summary>Der Bildschirm ist gerade gesperrt: Was davor war, zählt nicht.</summary>
    public void Forget() => _blackout.Reset();

    /// <summary>WGC läuft, und es ist Zeit nachzusehen, ob DXGI wieder ein Bild hat.</summary>
    public bool ShouldProbe(long now) => Method == Wgc && !IsTrying && _probeAt >= 0 && now >= _probeAt;

    /// <summary>Ergebnis davon. Klappt es, gilt ab jetzt wieder DXGI, sonst wird immer seltener nachgesehen.</summary>
    public void Probed(bool works, long now)
    {
        // Auch nach einem Erfolg erst einmal länger warten: Ist DXGI gleich wieder schwarz, soll es nicht hin und her gehen
        _probePause = Math.Min(_probePause * 2, LongestPause);
        if (works)
        {
            _blackout.Reset();
            (Method, _probeAt, _backSince) = (Dxgi, -1, now);
        }
        else
        {
            _probeAt = now + _probePause;
        }
    }
}

/// <summary>
/// Kommt die Spielaufnahme nicht an das Bild (Spiel läuft als Administrator, Anti-Cheat) oder liefert sie nur Schwarz, wird stattdessen das
/// Fenster des Spiels aufgenommen. Das macht Windows selbst, dafür muss nichts ins Spiel hinein und Adminrechte braucht es auch nicht.
/// </summary>
internal sealed class GameGuard
{
    /// <summary>So lange braucht die Spielaufnahme bei manchen Spielen wirklich.</summary>
    private const long HookWithin = 10000;

    private const long GoodFor = 2000;

    private readonly Blackout _missing = new(), _black = new();
    private long _goodSince = -1;

    /// <summary>Gerade ist das Fenster dran.</summary>
    public bool UsesWindow { get; private set; }

    public void Forget()
    {
        _missing.Reset();
        _black.Reset();
        (_goodSince, UsesWindow) = (-1, false);
    }

    /// <summary>Etwa jede Sekunde, solange ein Spiel da ist.</summary>
    /// <param name="hooked">Die Spielaufnahme hängt am Spiel.</param>
    /// <param name="black">Ihr Bild ist schwarz, null = weiß man gerade nicht.</param>
    /// <param name="seen">Man sieht das Spiel, und auf dem Bildschirm ist dort etwas zu sehen.</param>
    /// <returns><see cref="UsesWindow"/> hat sich geändert.</returns>
    public bool Look(bool hooked, bool? black, long now, bool seen = false)
    {
        var stuck = false;
        if (!hooked)
        {
            _black.Reset();
            _goodSince = -1;
            stuck = _missing.Look(seen, now, HookWithin);
        }
        else
        {
            _missing.Reset();
            if (black == true)
            {
                _goodSince = -1;
                stuck = _black.Look(seen, now);
            }
            else if (black == false)
            {
                _black.Reset();
                _goodSince = _goodSince < 0 ? now : _goodSince;
            }
        }

        var wanted = UsesWindow
            ? !(_goodSince >= 0 && now - _goodSince >= GoodFor)
            : stuck;
        if (wanted == UsesWindow)
        {
            return false;
        }

        UsesWindow = wanted;
        return true;
    }
}

/// <summary>
/// Spiele wie Minecraft (<see cref="Fits"/>) sieht DXGI im Vollbild nur schwarz, und mit Windows Graphics Capture verschwindet dort der
/// echte Mauszeiger (Kev, 01.01.2027, bei OBS seit Jahren bekannt). Solange so ein Spiel den Bildschirm füllt, kommt das Bild deshalb
/// direkt vom Spiel. Die Spielaufnahme liegt dafür hinter dem Bildschirm, der nur ausgeblendet wird: So bleibt sie auch beim Raustabben dran.
/// </summary>
internal sealed class DirectGuard
{
    /// <summary>Länger soll das Bild nicht fehlen. Die Spielaufnahme hängt sonst nach ein bis zwei Sekunden am Spiel.</summary>
    public const long HookWithin = 6000;

    private readonly Blackout _black = new(long.MaxValue);
    private long _waitSince = -1;
    private bool _failed;

    /// <summary>Die Spielaufnahme wird gebraucht.</summary>
    public bool IsActive { get; private set; }

    /// <summary>Ihr Bild ist dran, der Bildschirm davor kann weg.</summary>
    public bool Covers { get; private set; }

    /// <summary>
    /// Bewusst nur diese: In andere Spiele soll beim ganzen Bildschirm nichts hinein (Anti-Cheat). GLFW und LWJGL sind die Fenster von
    /// Minecraft und anderen Spielen mit OpenGL.
    /// </summary>
    public static bool Fits(string windowClass, string exe) => windowClass.StartsWith("GLFW", StringComparison.Ordinal)
        || windowClass.StartsWith("LWJGL", StringComparison.Ordinal) || exe.Equals("javaw.exe", StringComparison.OrdinalIgnoreCase)
        || exe.Equals("java.exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>Anderes Spiel oder keins mehr.</summary>
    public void Forget()
    {
        _black.Reset();
        (_waitSince, _failed, IsActive, Covers) = (-1, false, false, false);
    }

    /// <summary>Das Spiel füllt den Bildschirm. Reicht dessen Aufnahme nicht?</summary>
    /// <param name="black">Sie ist schwarz.</param>
    /// <param name="wgc">Sie läuft über WGC, also ohne Mauszeiger im Spiel.</param>
    /// <returns>Die Spielaufnahme jetzt anlegen.</returns>
    public bool Start(bool? black, bool wgc)
    {
        if (IsActive || _failed || black != true && !wgc)
        {
            return false;
        }

        return IsActive = true;
    }

    /// <summary>Etwa jede Sekunde, solange <see cref="IsActive"/>.</summary>
    /// <param name="front">Das Spiel füllt gerade den Bildschirm.</param>
    /// <param name="hooked">Die Spielaufnahme hängt am Spiel.</param>
    /// <param name="black">Ihr Bild ist schwarz, null = weiß man gerade nicht.</param>
    /// <param name="seen">Auf dem echten Bildschirm ist etwas zu sehen. Zählt nur, wenn es schwarz ist.</param>
    /// <returns>false = es klappt bei diesem Spiel nicht, die Spielaufnahme kann wieder weg.</returns>
    public bool Look(bool front, bool hooked, bool? black, bool seen, long now)
    {
        Covers = front && hooked;
        if (!front)
        {
            _black.Reset();
            _waitSince = -1;
            return true;
        }

        _waitSince = hooked ? -1 : _waitSince < 0 ? now : _waitSince;
        if (black == false)
        {
            _black.Reset();
        }

        if (_waitSince >= 0 && now - _waitSince >= HookWithin || hooked && black == true && _black.Look(seen, now))
        {
            (_failed, IsActive, Covers) = (true, false, false);
        }

        return IsActive;
    }
}
