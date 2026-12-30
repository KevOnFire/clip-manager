using ClippyRekorder.Native;
using Microsoft.Win32;

namespace ClippyRekorder;

/// <summary>
/// Der gelbe Rahmen, den Windows bei „Windows Graphics Capture“ (WGC) um alles zeichnet, was aufgenommen wird. OBS schaltet ihn ab, das geht
/// aber erst ab Windows 11 und nur, wenn der Nutzer es Desktop-Apps nicht verboten hat (Datenschutz, Rahmen um Screenshots). DXGI hat nie einen.
/// </summary>
internal static class Border
{
    /// <summary>Erst ab hier kennt Windows „IsBorderRequired“.</summary>
    private const int FirstWithout = 20348;

    private const string Consent = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\graphicsCaptureWithoutBorder";

    /// <summary>Mit WGC wäre er zu sehen. Dann nur, wenn DXGI auf diesem PC gar nicht geht.</summary>
    public static bool ShowsUp { get; } = Read();

    private static bool Read()
    {
        // Der Test-Server soll beide Wege gehen. Er hat ein neues Windows, darf den Rahmen aber nicht ausschalten
        var test = Environment.GetEnvironmentVariable("CLIPPY_TEST_RAHMEN");
        var shows = OperatingSystem.IsWindows() && (test == "1"
            || test != "0" && (Environment.OSVersion.Version.Build < FirstWithout || IsDenied()));
        if (shows)
        {
            Log.Write("Dieses Windows zeichnet bei Windows Graphics Capture einen gelben Rahmen, das wird möglichst vermieden");
        }

        return shows;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool IsDenied()
    {
        try
        {
            return new[] { Registry.LocalMachine, Registry.CurrentUser }.Any(root => new[] { Consent, Consent + @"\NonPackaged" }.Any(path =>
            {
                using var key = root.OpenSubKey(path);
                return key?.GetValue("Value") as string == "Deny";
            }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>
    /// Sperrbildschirm oder Admin-Abfrage: Dann darf niemand den Bildschirm sehen, und schwarz heißt nicht, dass die Aufnahme klemmt.
    /// </summary>
    public static bool IsScreenLocked()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var desktop = Win32.OpenInputDesktop(0, false, 0x1);
        if (desktop == 0)
        {
            return true;
        }

        Win32.CloseDesktop(desktop);
        return false;
    }
}
