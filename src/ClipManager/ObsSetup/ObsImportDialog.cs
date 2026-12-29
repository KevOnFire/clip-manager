using System.Windows;
using System.Windows.Controls;
using ClipManager.Core.Obs;

namespace ClipManager.ObsSetup;

/// <summary>Eigenes Profil + eigene Szenensammlung aus OBS übernehmen, statt Clippys Profil anzulegen.</summary>
internal static class ObsImportDialog
{
    /// <summary>Ergebnis: Es wurde etwas übernommen.</summary>
    public static async Task<bool> RunAsync()
    {
        var root = ObsConfigWriter.DefaultConfigRoot;
        var profiles = ObsConfigReader.ListProfiles(root);
        var collections = ObsConfigReader.ListSceneCollections(root);
        if (profiles.Count == 0 || collections.Count == 0)
        {
            await new Wpf.Ui.Controls.MessageBox
            {
                Title = Tr("Aus OBS einlesen", "Read from OBS"),
                Content = Tr("In OBS wurde kein Profil oder keine Szenensammlung gefunden. Starte OBS einmal, oder lass Clippy OBS einrichten.",
                    "No profile or scene collection was found in OBS. Start OBS once, or let Clippy set up OBS."),
                CloseButtonText = "OK",
            }.ShowDialogAsync();
            return false;
        }

        // Vorauswahl: was gerade gemerkt ist, sonst was OBS gerade benutzt
        var saved = App.Settings.ObsSetup;
        var (curProfile, curScenes) = ObsConfigReader.CurrentSelection(root);
        var profileId = saved?.IsImported == true ? saved.ProfileDir : curProfile;
        var scenesId = saved?.IsImported == true ? saved.SceneCollectionFile : curScenes;

        var panel = new StackPanel { Width = 380 };
        panel.Children.Add(new TextBlock
        {
            Text = Tr("Clippy liest deine Einstellungen aus OBS und zeigt sie hier an. Die Spur-Namen kommen in Clippys Tonspuren, der Aufnahme-Ordner in die Clip-Ordner. In OBS selbst ändert sich nichts.",
                "Clippy reads your settings from OBS and shows them here. The track names go into Clippy's audio tracks, the recording folder into " +
                "the clip folders. Nothing changes in OBS itself."),
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
            Margin = new Thickness(0, 0, 0, 14),
        });
        panel.Children.Add(new TextBlock { Text = Tr("Profil", "Profile"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        var profileCombo = new ComboBox { ItemsSource = profiles, Margin = new Thickness(0, 0, 0, 12) };
        profileCombo.SelectedItem = profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(p.Name, profileId, StringComparison.OrdinalIgnoreCase)) ?? profiles[0];
        panel.Children.Add(profileCombo);
        panel.Children.Add(new TextBlock { Text = Tr("Szenensammlung", "Scene collection"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        var scenesCombo = new ComboBox { ItemsSource = collections };
        scenesCombo.SelectedItem = collections.FirstOrDefault(c => string.Equals(c.Id, scenesId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(c.Name, scenesId, StringComparison.OrdinalIgnoreCase)) ?? collections[0];
        panel.Children.Add(scenesCombo);

        var result = await new Wpf.Ui.Controls.MessageBox
        {
            Title = Tr("Aus OBS einlesen", "Read from OBS"),
            Content = panel,
            PrimaryButtonText = Tr("Einlesen", "Read"),
            CloseButtonText = Tr("Abbrechen", "Cancel"),
        }.ShowDialogAsync();
        if (result != Wpf.Ui.Controls.MessageBoxResult.Primary
            || profileCombo.SelectedItem is not ObsConfigReader.Entry profile
            || scenesCombo.SelectedItem is not ObsConfigReader.Entry scenes)
        {
            return false;
        }

        try
        {
            var obs = ObsInstall.Find();
            var start = saved ?? new ObsSetupOptions
            {
                ObsMajorVersion = obs?.MajorVersion ?? 31,
                AutostartWithWindows = ObsInstall.IsAutostartEnabled || ObsInstall.TaskExists(),
                StartInTray = obs is not null && ObsConfigWriter.IsTrayEnabled(root, obs.MajorVersion),
                RunAsAdmin = ObsInstall.TaskExists(),
            };
            var imported = ObsConfigReader.Import(root, profile.Id, scenes.Id, start);
            if (imported is null)
            {
                return false;
            }

            if (imported.ImportedTracks is { Count: > 0 } tracks)
            {
                ObsSetupPlan.ApplyToClippy(App.Settings, tracks, imported.ClipFolder);
            }
            else if (!string.IsNullOrWhiteSpace(imported.ClipFolder))
            {
                App.Settings.AddClipFolder(imported.ClipFolder);
            }

            App.Settings.ObsSetup = imported;
            App.Settings.RecordWithObs = true;
            App.SaveSettings();
            Log.Info("OBS eingelesen");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("OBS einlesen", ex);
            return false;
        }
    }
}
