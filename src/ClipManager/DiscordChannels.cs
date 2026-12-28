using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using ClipManager.Core;
using ClipManager.Core.Discord;
using ClipManager.Editor;
using Microsoft.Win32;

namespace ClipManager;

/// <summary>Eingerichtete Discord-Channels: Links ver- und entschlüsseln, speichern, auswählen.</summary>
internal static class DiscordChannels
{
    /// <summary>So heißt der Absender im Channel: eigener Name aus den Einstellungen, sonst „Clippy“.</summary>
    public static string SenderName => DiscordSender.SenderName(App.Settings.DiscordName, "Clippy");

    public const string SenderPicture = "https://raw.githubusercontent.com/KevOnFire/clip-manager/main/src/ClipManager/Assets/clippy.png";

    private static readonly Lazy<HttpClient> Http = new(DiscordSender.CreateClient);

    public static DiscordSender Sender { get; } = new(Http.Value);

    public static IReadOnlyList<DiscordChannel> All => App.Settings.DiscordChannels;

    /// <summary>Zuletzt benutzter Channel, sonst der erste (null = keiner eingerichtet).</summary>
    public static DiscordChannel? Preferred => All.FirstOrDefault(c => c.Id == App.Settings.LastDiscordChannel) ?? All.FirstOrDefault();

    /// <summary>Link eines Channels, null wenn er sich nicht entschlüsseln lässt (z.B. Einstellungen von einem anderen PC).</summary>
    public static DiscordWebhook? WebhookOf(DiscordChannel channel)
    {
        if (string.IsNullOrEmpty(channel.WebhookProtected))
        {
            return null;
        }

        try
        {
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(channel.WebhookProtected), null, DataProtectionScope.CurrentUser);
            return DiscordWebhook.TryParse(Encoding.UTF8.GetString(bytes), out var webhook) ? webhook : null;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return null;
        }
    }

    public static void SetWebhook(DiscordChannel channel, DiscordWebhook webhook) =>
        channel.WebhookProtected = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(webhook.Url), null, DataProtectionScope.CurrentUser));

    /// <summary>Fenster „Channel hinzufügen“. Gibt den neuen Channel zurück, null bei Abbrechen.</summary>
    public static DiscordChannel? Add(Window? owner) => Edit(null, owner);

    /// <summary>Fenster zum Einrichten oder Bearbeiten eines Channels.</summary>
    public static DiscordChannel? Edit(DiscordChannel? channel, Window? owner)
    {
        var window = new DiscordSetupWindow(channel) { Owner = owner };
        return window.ShowDialog() == true ? window.Channel : null;
    }

    /// <summary>Entfernt den Channel nach Nachfrage aus Clippy (in Discord bleibt alles).</summary>
    public static async Task<bool> RemoveAsync(DiscordChannel channel)
    {
        if (!await Dialogs.ConfirmAsync(
                Tr($"{channel.Label} entfernen?", $"Remove {channel.Label}?"),
                Tr("Clippy vergisst den Link zu diesem Channel. Schon gesendete Clips bleiben in Discord.",
                    "Clippy forgets the link to this channel. Clips you've already sent stay in Discord."),
                Tr("Entfernen", "Remove")))
        {
            return false;
        }

        App.Settings.DiscordChannels.Remove(channel);
        Save();
        return true;
    }

    public static void Remember(DiscordChannel channel)
    {
        App.Settings.LastDiscordChannel = channel.Id;
        Save();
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

    /// <summary>Öffnet eine gesendete Nachricht im Discord-Programm, ohne Programm im Browser.</summary>
    public static void Open(string link)
    {
        const string web = "https://discord.com/";
        try
        {
            using var app = Registry.ClassesRoot.OpenSubKey(@"discord\shell\open\command");
            var target = app != null && link.StartsWith(web, StringComparison.Ordinal) ? "discord://-/" + link[web.Length..] : link;
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("Discord ließ sich nicht öffnen", ex);
        }
    }
}
