namespace ClippyRekorder;

/// <summary>
/// Bleibt das Bild vom Bildschirm schwarz, nimmt OBS ihn auf dem anderen Weg auf (DXGI oder Windows Graphics Capture). Welcher bei welchem
/// Spiel und Treiber schwarz bleibt, lässt sich vorher nicht sagen. Ist wirklich alles schwarz (Ladebildschirm, Sperrbildschirm), schadet
/// das Wechseln nicht, es wird dann aber immer seltener.
/// </summary>
internal sealed class MonitorGuard(int method)
{
    public const int Dxgi = 1, Wgc = 2;

    private const long BlackFor = 4000, FirstPause = 30000, LongestPause = 600000;

    private long _blackSince = -1, _waitUntil, _pause = FirstPause;
    private int _tries;

    /// <summary>Wie in OBS: 0 = sucht OBS aus, am PC meistens DXGI.</summary>
    public int Method { get; private set; } = method;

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
            (_blackSince, _tries, _pause, _waitUntil, IsTrying) = (-1, 0, FirstPause, 0, false);
            return false;
        }

        if (_blackSince < 0)
        {
            _blackSince = now;
        }

        if (now - _blackSince < BlackFor || now < _waitUntil)
        {
            return false;
        }

        Method = Method == Wgc ? Dxgi : Wgc;
        (_blackSince, IsTrying) = (now, true);
        if (++_tries % 2 == 0)
        {
            // Beide Wege sind schwarz, dann ist es wohl der Bildschirm selbst
            _waitUntil = now + _pause;
            _pause = Math.Min(_pause * 2, LongestPause);
        }

        return true;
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
