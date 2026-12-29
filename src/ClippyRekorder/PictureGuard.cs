namespace ClippyRekorder;

/// <summary>
/// Bleibt das Bild vom Bildschirm schwarz, nimmt OBS ihn auf dem anderen Weg auf (DXGI oder Windows Graphics Capture). Welcher bei welchem
/// Spiel und Treiber schwarz bleibt, lässt sich vorher nicht sagen. Ist wirklich alles schwarz (Ladebildschirm, Sperrbildschirm), schadet
/// das Wechseln nicht, es wird dann aber immer seltener.
/// Auf WGC bleibt es nur so lange wie nötig, denn manche Windows zeichnen dabei einen gelben Rahmen (<see cref="Border"/>): Hat DXGI wieder
/// ein Bild, geht es zurück.
/// </summary>
/// <param name="avoidWgc">WGC hätte einen Rahmen: nie damit anfangen und länger warten, damit er nicht bei jedem Ladebildschirm aufblitzt.</param>
internal sealed class MonitorGuard(int method, bool avoidWgc = false)
{
    public const int Dxgi = 1, Wgc = 2;

    private const long FirstPause = 30000, LongestPause = 600000;

    private const long FirstProbe = 2000, NextProbe = 10000, StableFor = 60000;

    private readonly long _blackFor = avoidWgc ? 15000 : 4000;

    /// <summary>Hat der Nutzer selbst WGC eingestellt, bleibt es dabei.</summary>
    private readonly bool _wantsWgc = method == Wgc && !avoidWgc;

    private long _probeAt = -1, _probePause = NextProbe, _backSince = -1;

    private long _blackSince = -1, _waitUntil, _pause = FirstPause;
    private int _tries;

    /// <summary>Wie in OBS: 0 = sucht OBS aus, am PC meistens DXGI.</summary>
    public int Method { get; private set; } = avoidWgc ? Dxgi : method;

    /// <summary>Seit dem letzten Wechsel war noch kein Bild da.</summary>
    public bool IsTrying { get; private set; }

    /// <summary>Etwa jede Sekunde, solange aufgenommen wird.</summary>
    /// <param name="black">null = weiß man gerade nicht.</param>
    /// <returns>Es soll jetzt der andere Weg (<see cref="Method"/>) sein.</returns>
    public bool Look(bool? black, long now)
    {
        if (black is not { } isBlack)
        {
            return false;
        }

        if (!isBlack)
        {
            if (IsTrying && Method == Wgc && !_wantsWgc)
            {
                _probeAt = now + (_probePause == NextProbe ? FirstProbe : _probePause);
            }
            else if (_backSince >= 0 && now - _backSince >= StableFor)
            {
                (_probePause, _backSince) = (NextProbe, -1);
            }

            (_blackSince, _tries, _pause, _waitUntil, IsTrying) = (-1, 0, FirstPause, 0, false);
            return false;
        }

        if (_blackSince < 0)
        {
            _blackSince = now;
        }

        if (now - _blackSince < _blackFor || now < _waitUntil)
        {
            return false;
        }

        Method = Method == Wgc ? Dxgi : Wgc;
        (_blackSince, IsTrying, _probeAt, _backSince) = (now, true, -1, -1);
        if (++_tries % 2 == 0)
        {
            // Beide Wege sind schwarz, dann ist es wohl der Bildschirm selbst
            _waitUntil = now + _pause;
            _pause = Math.Min(_pause * 2, LongestPause);
        }

        return true;
    }

    /// <summary>Der Bildschirm ist gerade gesperrt: Was davor war, zählt nicht.</summary>
    public void Forget() => _blackSince = -1;

    /// <summary>WGC läuft, und es ist Zeit nachzusehen, ob DXGI wieder ein Bild hat.</summary>
    public bool ShouldProbe(long now) => Method == Wgc && !IsTrying && _probeAt >= 0 && now >= _probeAt;

    /// <summary>Ergebnis davon. Klappt es, gilt ab jetzt wieder DXGI, sonst wird immer seltener nachgesehen.</summary>
    public void Probed(bool works, long now)
    {
        // Auch nach einem Erfolg erst einmal länger warten: Ist DXGI gleich wieder schwarz, soll es nicht hin und her gehen
        _probePause = Math.Min(_probePause * 2, LongestPause);
        if (works)
        {
            (Method, _blackSince, _probeAt, _backSince) = (Dxgi, -1, -1, now);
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

    private const long BlackFor = 4000, GoodFor = 2000;

    private long _missingSince = -1, _blackSince = -1, _goodSince = -1;

    /// <summary>Gerade ist das Fenster dran.</summary>
    public bool UsesWindow { get; private set; }

    public void Forget() => (_missingSince, _blackSince, _goodSince, UsesWindow) = (-1, -1, -1, false);

    /// <summary>Etwa jede Sekunde, solange ein Spiel da ist.</summary>
    /// <param name="hooked">Die Spielaufnahme hängt am Spiel.</param>
    /// <param name="black">Ihr Bild ist schwarz, null = weiß man gerade nicht.</param>
    /// <returns><see cref="UsesWindow"/> hat sich geändert.</returns>
    public bool Look(bool hooked, bool? black, long now)
    {
        _missingSince = hooked ? -1 : _missingSince < 0 ? now : _missingSince;
        if (!hooked)
        {
            (_blackSince, _goodSince) = (-1, -1);
        }
        else if (black == true)
        {
            (_blackSince, _goodSince) = (_blackSince < 0 ? now : _blackSince, -1);
        }
        else if (black == false)
        {
            (_blackSince, _goodSince) = (-1, _goodSince < 0 ? now : _goodSince);
        }

        var wanted = UsesWindow
            ? !(_goodSince >= 0 && now - _goodSince >= GoodFor)
            : _missingSince >= 0 && now - _missingSince >= HookWithin || _blackSince >= 0 && now - _blackSince >= BlackFor;
        if (wanted == UsesWindow)
        {
            return false;
        }

        UsesWindow = wanted;
        return true;
    }
}
