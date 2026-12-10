using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text;
using ClipManager.Core.Updates;

namespace ClipManager;

/// <summary>Sucht nach neuen Versionen auf GitHub und installiert sie.</summary>
internal static class AppUpdater
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(15) };

    public static Version CurrentVersion =>
        Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0, 0);

    public static string CurrentVersionText => CurrentVersion.ToString(3) + (IsBetaBuild ? " Beta" : "");

    /// <summary>Beta-Build aus einem PR (der Workflow setzt dann die InformationalVersion auf "…-beta").</summary>
    public static bool IsBetaBuild =>
        Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            .Split('+')[0].EndsWith("-beta", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Warum die letzte Abfrage bei GitHub nichts gebracht hat (für die Anzeige), sonst null.</summary>
    public static string? LastError { get; private set; }

    /// <summary>Alle Releases von GitHub (leer, wenn offline).</summary>
    public static async Task<IReadOnlyList<ReleaseInfo>> GetReleasesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var checker = new UpdateChecker(Http);
            var releases = await checker.GetReleasesAsync(cancellationToken);
            LastError = checker.LastError;
            return releases;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            LastError = "Keine Verbindung zu GitHub. Bist du online?";
            return Array.Empty<ReleaseInfo>();
        }
    }

    /// <summary>Gibt ein neueres Release zurück, oder null (auch wenn offline).</summary>
    public static async Task<ReleaseInfo?> CheckAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var checker = new UpdateChecker(Http);
            var release = await checker.GetLatestAsync(App.Settings.BetaUpdates, cancellationToken);
            LastError = checker.LastError;
            return release != null && UpdateChecker.IsNewer(release.Version, CurrentVersion) ? release : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            LastError = "Keine Verbindung zu GitHub. Bist du online?";
            return null;
        }
    }

    /// <summary>
    /// Mit dem Installer (Clippy-Setup.exe) installiert? Inno Setup legt dann den Deinstaller in den Programmordner.
    /// Solche Versionen aktualisieren sich über den neuen Installer, damit Windows die richtige Version kennt
    /// und auch Installationen unter "Programme" klappen (Windows fragt dann einmal nach Adminrechten).
    /// </summary>
    public static bool IsInstalled => File.Exists(Path.Combine(App.AppDirectory, "unins000.exe"));

    /// <summary>Läuft dieses Update über den Installer (statt über die ZIP)?</summary>
    public static bool UsesInstaller(ReleaseInfo release) => IsInstalled && release.SetupUrl != null;

    /// <summary>Kann dieses Update hier installiert werden?</summary>
    public static bool CanInstall(ReleaseInfo release) => UsesInstaller(release) || CanWriteAppDirectory();

    /// <summary>Kann das Programm in seinen eigenen Ordner schreiben? (Nicht der Fall z.B. unter C:\Program Files.)</summary>
    public static bool CanWriteAppDirectory()
    {
        try
        {
            var probe = Path.Combine(App.AppDirectory, ".update-test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Lädt das Release herunter, entpackt es und startet ein Skript, das nach dem Beenden
    /// die Dateien ersetzt und das Programm neu startet. Danach muss das Programm beendet werden.
    /// </summary>
    public static async Task PrepareAsync(ReleaseInfo release, IProgress<double> progress, CancellationToken cancellationToken = default)
    {
        var root = Path.Combine(Path.GetTempPath(), "ClipManagerUpdate");
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }

        Directory.CreateDirectory(root);

        if (UsesInstaller(release))
        {
            var setupPath = Path.Combine(root, UpdateChecker.SetupAssetName);
            try
            {
                await DownloadAsync(release.SetupUrl!, setupPath, 0, progress, cancellationToken);
                var setupScript = Path.Combine(root, "update.cmd");
                await File.WriteAllTextAsync(
                    setupScript,
                    UpdateScript.BuildSetup(Environment.ProcessId, setupPath),
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                    cancellationToken);
                StartScript(setupScript);
                return;
            }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound && CanWriteAppDirectory())
            {
                // Release ohne Installer (nur über den Ausweg-Feed möglich): dann eben wie bisher mit der ZIP.
            }
        }

        var zipPath = Path.Combine(root, "update.zip");
        var staging = Path.Combine(root, "files");
        await DownloadAsync(release.DownloadUrl, zipPath, release.SizeBytes, progress, cancellationToken);

        await Task.Run(() => ZipFile.ExtractToDirectory(zipPath, staging), cancellationToken);

        var exeName = Path.GetFileName(Environment.ProcessPath) ?? "ClipManager.exe";
        if (!File.Exists(Path.Combine(staging, "ClipManager.exe")))
        {
            throw new IOException("Das Update-Paket ist unvollständig (ClipManager.exe fehlt).");
        }

        var script = Path.Combine(root, "update.cmd");
        await File.WriteAllTextAsync(
            script,
            UpdateScript.Build(Environment.ProcessId, staging, App.AppDirectory, exeName),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            cancellationToken);

        StartScript(script);
    }

    private static void StartScript(string script)
    {
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"\"{script}\"\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        });
    }

    private static async Task DownloadAsync(string url, string path, long expectedSize, IProgress<double> progress, CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? expectedSize;
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var target = File.Create(path);
        var buffer = new byte[81920];
        long done = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            done += read;
            if (total > 0)
            {
                progress.Report((double)done / total);
            }
        }
    }
}
