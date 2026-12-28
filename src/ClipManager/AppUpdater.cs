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
    /// <summary>Für Downloads (Updates, KI-Modelle).</summary>
    internal static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(15) };

    public static Version CurrentVersion =>
        Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0, 0);

    public static string CurrentVersionText =>
        CurrentVersion.ToString(3) + (IsBetaBuild ? " Beta" + (BetaPrs is { } prs ? " " + prs : "") : "");

    /// <summary>PR-Nummern dieser Beta („#63“ bzw. „#63 + #64“), vom Workflow als Assembly-Metadaten „BetaPrs“ mitgegeben.</summary>
    public static string? BetaPrs =>
        BetaChoice.PrLabel(Assembly.GetEntryAssembly()?.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "BetaPrs")?.Value);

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
            var checker = new UpdateChecker(Http) { Token = GetToken() };
            var releases = await checker.GetReleasesAsync(cancellationToken);
            LastError = checker.LastError;
            return releases;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            LastError = Tr("Keine Verbindung zu GitHub. Bist du online?", "Can't reach GitHub. Are you online?");
            return Array.Empty<ReleaseInfo>();
        }
    }

    /// <summary>
    /// Gibt die Version zurück, die der Update-Knopf anbieten soll, oder null (auch wenn offline).
    /// Mit Beta-Auswahl (Häkchen in den Einstellungen) die Version, die zur Auswahl passt – auch wenn ihre
    /// Nummer kleiner ist. Für mehrere Betas wird bei Bedarf eine Kombi bei GitHub bestellt (<see cref="KombiBuilding"/>).
    /// </summary>
    public static async Task<ReleaseInfo?> CheckAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var settings = App.Settings;
            if (settings.BetaUpdates && settings.BetaSelection != null)
            {
                return await CheckSelectionAsync(settings.BetaSelection, cancellationToken);
            }

            BetaStatus = null;
            KombiBuilding = false;
            var checker = new UpdateChecker(Http) { Token = GetToken() };
            var release = await checker.GetLatestAsync(settings.BetaUpdates, cancellationToken);
            LastError = checker.LastError;
            return release != null && UpdateChecker.IsNewer(release.Version, CurrentVersion) ? release : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            LastError = Tr("Keine Verbindung zu GitHub. Bist du online?", "Can't reach GitHub. Are you online?");
            return null;
        }
    }

    // ---------- Beta-Auswahl (Häkchen) ----------

    /// <summary>Kurzer Stand der Beta-Auswahl für die Einstellungen (z. B. „GitHub baut deine Kombi …“), sonst null.</summary>
    public static string? BetaStatus { get; private set; }

    /// <summary>Wartet gerade auf eine Kombi, die GitHub baut (Hauptfenster fragt dann regelmäßig nach).</summary>
    public static bool KombiBuilding { get; private set; }

    /// <summary>Mehrere Betas angehakt, aber kein GitHub-Schlüssel da.</summary>
    public static bool KombiNeedsToken { get; private set; }

    /// <summary>Letzte Rechnung zur Auswahl (für die Anzeige, z. B. welche PRs in der Kombi fehlen).</summary>
    public static BetaPlan? LastPlan { get; private set; }

    /// <summary>Stand der Beta-Auswahl hat sich geändert (Einstellungen zeigen ihn an).</summary>
    public static event EventHandler? BetaStatusChanged;

    private static void SetBetaStatus(string? text, bool building = false, bool needsToken = false)
    {
        BetaStatus = text;
        KombiBuilding = building;
        KombiNeedsToken = needsToken;
        BetaStatusChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Ist das die Version, die gerade läuft?</summary>
    public static bool IsCurrent(ReleaseInfo release) =>
        UpdateChecker.Normalize(release.Version) == UpdateChecker.Normalize(CurrentVersion) && release.IsBeta == IsBetaBuild;

    public static GitHubBetas Betas(string? token = null) => new(Http, token ?? GetToken());

    private static async Task<ReleaseInfo?> CheckSelectionAsync(IReadOnlyCollection<int> selection, CancellationToken cancellationToken)
    {
        var checker = new UpdateChecker(Http) { Token = GetToken() };
        var releases = await checker.GetReleasesAsync(cancellationToken);
        var betas = Betas();
        var prs = await betas.GetOpenPullRequestsAsync(cancellationToken);
        LastError = checker.LastError ?? betas.LastError;
        if (releases.Count == 0 || prs == null)
        {
            return null;
        }

        var plan = BetaChoice.Plan(releases, selection, prs);
        LastPlan = plan;
        switch (plan.Kind)
        {
            case BetaPlanKind.Waiting:
                SetBetaStatus(Tr($"Die Beta von PR #{plan.Prs[0].Number} wird gerade noch gebaut. Schau in ein paar Minuten nochmal.",
                    $"The beta of PR #{plan.Prs[0].Number} is still being built. Check again in a few minutes."));
                return null;
            case BetaPlanKind.NeedsBuild:
                await RequestKombiAsync(plan, force: false, cancellationToken);
                return null;
            default:
                SetBetaStatus(null);
                return plan.Release != null && BetaChoice.ShouldOffer(plan.Release, CurrentVersion, IsBetaBuild) ? plan.Release : null;
        }
    }

    /// <summary>
    /// Bestellt bei GitHub die Kombi für <paramref name="plan"/> (nur einmal pro Stand, außer <paramref name="force"/>).
    /// Ohne Schlüssel passiert nichts, dann steht <see cref="KombiNeedsToken"/>.
    /// </summary>
    public static async Task<bool> RequestKombiAsync(BetaPlan plan, bool force, CancellationToken cancellationToken = default)
    {
        var settings = App.Settings;
        var numbers = string.Join(" + ", plan.Prs.Select(p => $"#{p.Number}"));
        if (GetToken() == null)
        {
            SetBetaStatus(Tr("Für mehrere Betas zusammen braucht Clippy einmal einen Schlüssel von GitHub.",
                "To combine several betas, Clippy needs a key from GitHub once."), needsToken: true);
            return false;
        }

        var now = DateTimeOffset.Now;
        if (!force && !BetaChoice.ShouldRequest(plan.Signature, settings.KombiRequestSignature, settings.KombiRequestedAt, now, TimeSpan.FromMinutes(45)))
        {
            SetBetaStatus(Tr($"GitHub baut deine Kombi (PR {numbers}) …", $"GitHub is building your combo (PR {numbers}) …"), building: true);
            return true;
        }

        var betas = Betas();
        if (!await betas.RequestKombiAsync(plan.Prs.Select(p => p.Number), cancellationToken))
        {
            SetBetaStatus(Tr($"Kombi konnte nicht bestellt werden: {betas.LastError}", $"The combo couldn't be ordered: {betas.LastError}"));
            return false;
        }

        settings.KombiRequestSignature = plan.Signature;
        settings.KombiRequestedAt = now;
        App.SaveSettings();
        Core.Log.Info($"Kombi-Beta bestellt: {plan.Signature}");
        SetBetaStatus(Tr($"GitHub baut deine Kombi (PR {numbers}) …", $"GitHub is building your combo (PR {numbers}) …"), building: true);
        return true;
    }

    /// <summary>Fragt, ob der bestellte Kombi-Build fehlgeschlagen ist (dann Hinweis statt weiter warten).</summary>
    public static async Task<bool> KombiFailedAsync(CancellationToken cancellationToken = default)
    {
        if (App.Settings.KombiRequestedAt is not { } since || GetToken() == null)
        {
            return false;
        }

        var run = await Betas().GetKombiRunAsync(since, cancellationToken);
        if (run?.Failed != true)
        {
            return false;
        }

        // Nicht gleich wieder bestellen: erst wenn sich an einem PR etwas ändert
        SetBetaStatus(Tr("GitHub konnte die Kombi nicht bauen (Tests oder Bauen fehlgeschlagen). Sag Claude Bescheid.",
            "GitHub couldn't build the combo (tests or build failed). Let Claude know."));
        return true;
    }

    // ---------- GitHub-Schlüssel (verschlüsselt mit Windows-DPAPI, nur für diesen Benutzer lesbar) ----------

    public static string? GetToken()
    {
        var stored = App.Settings.GitHubTokenProtected;
        if (string.IsNullOrWhiteSpace(stored))
        {
            return null;
        }

        try
        {
            var bytes = System.Security.Cryptography.ProtectedData.Unprotect(
                Convert.FromBase64String(stored), null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (Exception ex) when (ex is FormatException or System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    public static void SetToken(string? token)
    {
        App.Settings.GitHubTokenProtected = string.IsNullOrWhiteSpace(token)
            ? null
            : Convert.ToBase64String(System.Security.Cryptography.ProtectedData.Protect(
                Encoding.UTF8.GetBytes(token.Trim()), null, System.Security.Cryptography.DataProtectionScope.CurrentUser));
        App.SaveSettings();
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
                    UpdateScript.BuildSetup(Environment.ProcessId, setupPath, Path.GetFileName(Environment.ProcessPath) ?? "ClipManager.exe"),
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
            throw new IOException(Tr("Das Update-Paket ist unvollständig (ClipManager.exe fehlt).",
                "The update package is incomplete (ClipManager.exe is missing)."));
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
