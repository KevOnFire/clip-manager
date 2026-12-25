namespace ClipManager.Core.Splash;

/// <summary>
/// Vorschub des Filmstreifens hinter dem Wolf („Aufgewacht“), in Logo-Koordinaten. Er läuft beim Laden gleichmäßig
/// und rollt danach aus, bis die Löcher genau wie im Logo stehen.
/// </summary>
public static class FilmRun
{
    /// <summary>Abstand von Loch zu Loch.</summary>
    public const double Hole = 87.6;

    /// <summary>Halbe Länge und halbe Breite des Streifens: sieben Löcher lang.</summary>
    public const double HalfLength = Hole * 3.5;
    public const double HalfWidth = 256;

    /// <summary>Vier Löcher pro Sekunde.</summary>
    public const double Speed = Hole * 4;

    /// <summary>So weit rollt er mindestens aus.</summary>
    private const double MinRollOut = 120;

    /// <param name="time">Sekunden seit dem Start.</param>
    /// <param name="done">Sekunden, seit alles geladen ist (0 = lädt noch).</param>
    public static double Offset(double time, double done)
    {
        if (done <= 0)
        {
            return time * Speed;
        }

        var from = (time - done) * Speed;
        var way = (Math.Ceiling((from + MinRollOut) / Hole) * Hole) - from;
        // Gleichmäßig bremsen: startet genau mit dem Tempo von vorher, darum kein Ruck
        var k = Math.Min(1, done * Speed / (2 * way));
        return from + (way * k * (2 - k));
    }

    /// <summary>So lange rollt er höchstens aus.</summary>
    public const double MaxRollOutSeconds = 2 * (MinRollOut + Hole) / Speed;
}
