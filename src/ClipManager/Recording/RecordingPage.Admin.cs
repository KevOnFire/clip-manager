using System.Windows;

namespace ClipManager.Recording;

/// <summary>„Mit Adminrechten aufnehmen“, für Spiele, die selbst als Administrator laufen.</summary>
public partial class RecordingPage
{
    private bool _settingAdmin;

    private void ShowAdmin()
    {
        var on = ToastMini.Load().RecordingAdmin;
        AdminSwitch.IsChecked = on;
        AdminSwitch.IsEnabled = !_settingAdmin && (AdminSetup.IsPossible || on);
        AdminAgainButton.Visibility = on && !_settingAdmin
            && (!AdminSetup.IsReady && !AdminSetup.RenewsItself || OwnRecorder.Status() is { IsRunning: true, IsAdmin: false }) ? Visibility.Visible : Visibility.Collapsed;
        AdminHint.Text = _settingAdmin ? Tr("Einen Moment …", "One moment …")
            : !AdminSetup.IsPossible && !on ? Tr("Geht auf diesem Windows-Konto nicht: Es hat keine Adminrechte, oder Programme haben sowieso schon alle Rechte.",
                "Not possible with this Windows account: it has no admin rights, or programs already have all rights anyway.")
            : AdminAgainButton.Visibility == Visibility.Visible ? Tr("Gerade nimmt Clippy ohne Adminrechte auf. Bestätige es einmal, dann geht es wieder mit. Spätere Updates laufen danach ohne Nachfrage.",
                "Clippy is currently recording without admin rights. Confirm once, then it works with them again. Later updates won't ask again.")
            : Tr("Nur nötig, wenn ein Spiel selbst als Administrator läuft, sonst kommt Clippy schlechter an sein Bild. Windows fragt nur beim Einschalten nach, nicht bei jedem Update. "
                + "Solange das an ist, lässt die Aufnahme VST-Plugins an deinen Quellen (z.B. am Mikro) weg, sonst hätten die auch Adminrechte. Limiter und Co. gehen weiter.",
                "Only needed if a game itself runs as administrator, otherwise Clippy has a harder time getting its picture. Windows only asks when you turn it on, not with every update. " +
                "While this is on, the recording leaves out VST plugins on your sources (e.g. on the mic), otherwise they'd have admin rights too. " +
                "Limiter and the like keep working.");
    }

    private void Admin_Click(object sender, RoutedEventArgs e) => _ = SetAdminAsync(AdminSwitch.IsChecked == true, again: false);

    private void AdminAgain_Click(object sender, RoutedEventArgs e) => _ = SetAdminAsync(true, again: true);

    private async Task SetAdminAsync(bool on, bool again)
    {
        if (_settingAdmin)
        {
            return;
        }

        _settingAdmin = true;
        ShowAdmin();
        _pressed = DateTime.UtcNow;
        string? problem;
        try
        {
            OwnRecorder.Flush();
            problem = await AdminSetup.SetAsync(on, again);
        }
        finally
        {
            _settingAdmin = false;
        }

        _pressed = DateTime.UtcNow;
        ShowAdmin();
        if (problem is not null)
        {
            await Dialogs.InfoAsync(Tr("Mit Adminrechten aufnehmen", "Record with admin rights"), problem);
        }
    }
}
