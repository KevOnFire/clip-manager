using ClipManager.Core.Editing;

namespace ClipManager.Editor;

/// <summary>Zeitlupe/Zeitraffer: Tempo-Stellen anlegen, ändern, löschen.</summary>
public partial class EditorView
{
    /// <summary>Neue Tempo-Stelle von start bis end (aus einem Menü nach dem Aufziehen eines Bereichs).</summary>
    private async Task NewSpeedAsync(TimeSpan start, TimeSpan end)
    {
        var choice = await SpeedDialog.ShowAsync(Tr($"Tempo ändern – {TimeText.Format(end - start)} ausgewählt",
            $"Change speed – {TimeText.Format(end - start)} selected"), end - start, null);
        if (choice.Apply)
        {
            _timeline?.SetSpeedRange(start, end, choice.Speed, choice.RampIn, choice.RampOut, choice.Smooth);
        }
    }

    /// <summary>Tempo-Stelle bei time ändern (Fenster mit den bisherigen Werten).</summary>
    private async Task EditSpeedAsync(TimeSpan time)
    {
        if (_timeline?.SpeedRangeAt(time) is not { } current)
        {
            return;
        }

        var choice = await SpeedDialog.ShowAsync(Tr("Tempo ändern", "Change speed"), current.Range.Duration, current);
        if (choice.Reset)
        {
            _timeline?.RemoveSpeedAt(time);
        }
        else if (choice.Apply)
        {
            _timeline?.ChangeSpeedAt(time, choice.Speed, choice.RampIn, choice.RampOut, choice.Smooth);
        }
    }

    /// <summary>Klick oder Rechtsklick auf eine Tempo-Stelle: ändern oder löschen.</summary>
    private void ShowSpeedMenu(TimeSpan time)
    {
        if (_timeline?.SpeedRangeAt(time) is not { } current)
        {
            return;
        }

        var name = current.IsSlow ? Tr("Zeitlupe", "Slow motion") : Tr("Zeitraffer", "Time-lapse");
        ShowMenu(
            (Tr($"{name} ändern ({SpeedRange.Format(current.Speed)}) …", $"Change {name.ToLowerInvariant()} ({SpeedRange.Format(current.Speed)}) …"), Wpf.Ui.Controls.SymbolRegular.TopSpeed24, () => _ = EditSpeedAsync(time)),
            (Tr($"{name} löschen", $"Delete {name.ToLowerInvariant()}"), Wpf.Ui.Controls.SymbolRegular.Delete24, () => _timeline?.RemoveSpeedAt(time)),
            (Tr("Ab hier abspielen", "Play from here"), Wpf.Ui.Controls.SymbolRegular.Play24, () =>
            {
                Seek(current.Range.Start);
                SetPlaying(true);
            }));
    }

    /// <summary>Menüeintrag "Tempo ändern …" für einen aufgezogenen Bereich.</summary>
    private (string, Wpf.Ui.Controls.SymbolRegular, Action) SpeedMenuItem(TimeSpan start, TimeSpan end) =>
        (Tr($"Zeitlupe / Zeitraffer ({TimeText.Format(end - start)}) …", $"Slow motion / time-lapse ({TimeText.Format(end - start)}) …"), Wpf.Ui.Controls.SymbolRegular.TopSpeed24, () => _ = NewSpeedAsync(start, end));
}
