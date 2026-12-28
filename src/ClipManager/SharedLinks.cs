using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using ClipManager.Core;
using ClipManager.Core.Discord;
using ClipManager.Core.Share;

namespace ClipManager;

/// <summary>Hochgeladene Clips („Deine Links“): merken, kopieren, öffnen.</summary>
internal static class SharedLinks
{
    private static readonly Lazy<ClipUploader> LazyUploader = new(() => new ClipUploader(DiscordSender.CreateClient()));

    public static ClipUploader Uploader => LazyUploader.Value;

    /// <summary>Link dazugekommen, weg oder umgezogen (für die Symbole auf den Kacheln).</summary>
    public static event EventHandler? Changed;

    /// <summary>Alle Links, die noch gehen, neueste zuerst.</summary>
    public static IReadOnlyList<SharedLink> Current()
    {
        if (SharedLink.RemoveExpired(App.Settings.SharedLinks, DateTimeOffset.Now))
        {
            Save();
        }

        return App.Settings.SharedLinks;
    }

    /// <summary>Der neueste Link dieses Clips, der noch geht, sonst null.</summary>
    public static SharedLink? For(string clipPath) => SharedLink.For(Current(), clipPath);

    /// <summary>Clip heißt jetzt anders, sein Link bleibt dran.</summary>
    public static void MovePath(string oldPath, string newPath)
    {
        if (SharedLink.MovePath(App.Settings.SharedLinks, oldPath, newPath))
        {
            Save();
            Changed?.Invoke(null, EventArgs.Empty);
        }
    }

    public static SharedLink Add(string url, string clipPath, long bytes, int hours)
    {
        var link = new SharedLink
        {
            Url = url,
            Name = Path.GetFileNameWithoutExtension(clipPath),
            Path = clipPath,
            Bytes = bytes,
            Expires = hours == ClipUploader.Forever ? null : DateTimeOffset.Now.AddHours(hours),
        };
        App.Settings.SharedLinks.Insert(0, link);
        Save();
        Changed?.Invoke(null, EventArgs.Empty);
        return link;
    }

    /// <summary>Nur aus der Liste nehmen, online bleibt der Clip.</summary>
    public static void Remove(SharedLink link)
    {
        App.Settings.SharedLinks.Remove(link);
        Save();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    public static void Save()
    {
        try
        {
            App.SaveSettings();
        }
        catch (Exception ex)
        {
            Log.Error("Einstellungen konnten nicht gespeichert werden", ex);
        }
    }

    /// <summary>„geht bis 31.12. um 13:45 Uhr“ oder „geht für immer“.</summary>
    public static string LifeText(SharedLink link) =>
        link.Expires?.ToLocalTime() is { } end
            ? Tr($"geht bis {end.ToString("dd.MM. 'um' HH:mm", Translation.Culture)} Uhr", $"works until {end.ToString("MMM d, h:mm tt", Translation.Culture)}")
            : Tr("geht für immer", "works forever");

    public static string SizeText(double bytes)
    {
        var mb = bytes / (1024 * 1024);
        return mb.ToString(mb < 100 ? "0.0" : "0", Translation.Culture) + " MB";
    }

    /// <summary>False, wenn ein anderes Programm die Zwischenablage gerade festhält.</summary>
    public static bool Copy(SharedLink link)
    {
        try
        {
            Clipboard.SetText(link.Url);
            return true;
        }
        catch (Exception ex) when (ex is ExternalException)
        {
            Log.Error("Link konnte nicht kopiert werden", ex);
            return false;
        }
    }

    /// <summary>Text am Link-Symbol.</summary>
    public static string CopyText => Tr("Link kopieren", "Copy link");

    /// <summary>Kopiert den Link und gibt zurück, was danach kurz am Link-Symbol steht.</summary>
    public static string CopyWithText(SharedLink link) => Copy(link) ? Tr("Kopiert ✓", "Copied ✓") : Tr("Nochmal klicken", "Click again");

    public static void Open(SharedLink link)
    {
        if (!ClipUploader.IsLink(link.Url))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(link.Url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("Browser ließ sich nicht öffnen", ex);
        }
    }
}
