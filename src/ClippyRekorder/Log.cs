namespace ClippyRekorder;

/// <summary>Protokoll des letzten Starts, damit man bei Problemen etwas zum Weiterschicken hat.</summary>
internal static class Log
{
    /// <summary>Mehr schreibt ein Lauf nicht. Ein Gerät mit Wackelkontakt könnte sonst über Tage die Platte füllen.</summary>
    private const long MaxBytes = 4 * 1024 * 1024;

    private static readonly Lock Gate = new();
    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static StreamWriter? _file;
    private static long _written;

    public static string FilePath { get; } = Path.Combine(Files.LogFolder, "protokoll.txt");

    public static void Start()
    {
        try
        {
            Directory.CreateDirectory(Files.LogFolder);

            // Nach einem Absturz startet die Aufnahme neu: Das Protokoll davon soll dann noch da sein,
            // und die paar Läufe davor auch, denn nach einem schlechten Clip hat man meist schon wieder neu gestartet
            var names = new[] { "protokoll.txt", "protokoll-davor.txt", "protokoll-davor-2.txt", "protokoll-davor-3.txt", "protokoll-davor-4.txt" }
                .Select(n => Path.Combine(Files.LogFolder, n)).ToArray();
            for (var i = names.Length - 1; i > 0; i--)
            {
                if (File.Exists(names[i - 1]))
                {
                    File.Move(names[i - 1], names[i], overwrite: true);
                }
            }

            _file = new StreamWriter(new FileStream(FilePath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Dann eben ohne Protokoll
        }
    }

    /// <summary>Wird auch von OBS-Threads gerufen, darf also nie eine Ausnahme werfen.</summary>
    public static void Write(string text)
    {
        // Das Protokoll schickt man weiter: Der Windows-Name muss nicht drinstehen. OBS schreibt Pfade mit „/“
        if (Home.Length > 3)
        {
            text = text.Replace(Home, "%UserProfile%", StringComparison.OrdinalIgnoreCase)
                .Replace(Home.Replace('\\', '/'), "%UserProfile%", StringComparison.OrdinalIgnoreCase);
        }

        lock (Gate)
        {
            if (_file is null || _written > MaxBytes)
            {
                return;
            }

            try
            {
                var line = $"{DateTime.Now:HH:mm:ss.fff} {text.TrimEnd()}";
                _written += line.Length;
                _file.WriteLine(_written > MaxBytes ? "Protokoll ist voll, ab hier fehlt der Rest." : line);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                // Ohne Protokoll weiter
            }
        }
    }
}
