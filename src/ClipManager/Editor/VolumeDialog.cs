using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using ClipManager.Core.Editing;
using UiMessageBox = Wpf.Ui.Controls.MessageBox;
using UiMessageBoxResult = Wpf.Ui.Controls.MessageBoxResult;

namespace ClipManager.Editor;

/// <summary>Was im Fenster "Lautstärke ändern" gewählt wurde.</summary>
internal enum VolumeChoice
{
    Cancel,
    Apply,
    Reset,

    /// <summary>Haken „Ganz stumm“: Stelle wird zu einer stummen Stelle.</summary>
    Mute,
}

/// <summary>
/// Fenster zum Einstellen einer Stelle: wie viel lauter/leiser (dB) und wie schnell rein- und rausgeblendet wird.
/// </summary>
internal static class VolumeDialog
{
    // Zuletzt gewählte Werte (für die nächste neue Stelle).
    private static double _lastDb = -12;
    private static double _lastFadeIn = DuckRange.FadeSeconds;
    private static double _lastFadeOut = DuckRange.FadeSeconds;

    public static async Task<(VolumeChoice Choice, double Db, double FadeIn, double FadeOut)> ShowAsync(string title, DuckRange? current, bool muted = false)
    {
        var db = current?.Db ?? _lastDb;
        var fadeIn = current?.FadeIn ?? _lastFadeIn;
        var fadeOut = current?.FadeOut ?? _lastFadeOut;

        var panel = new StackPanel { Width = 380 };
        var dbSlider = AddDbSlider(panel, db);
        panel.Children.Add(new TextBlock
        {
            Text = Tr("Minus = leiser, plus = lauter. −6 dB ist etwa halb so laut, −20 dB fast weg.",
                "Minus = quieter, plus = louder. −6 dB is about half as loud, −20 dB almost gone."),
            Opacity = 0.7,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 14),
        });

        // Schnellwahl
        var presets = new WrapPanel { Margin = new Thickness(0, -6, 0, 16) };
        foreach (var value in new[] { -20.0, -12, -6, 6 })
        {
            var button = new Button { Content = FormatDb(value), Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(10, 4, 10, 4) };
            button.Click += (_, _) => dbSlider.Value = value;
            presets.Children.Add(button);
        }

        panel.Children.Add(presets);

        // Ganz stumm (wie „Nur in … stumm schalten“), Kev 13.12.2026
        var mute = new CheckBox { Content = Tr("Ganz stumm schalten", "Mute completely"), Margin = new Thickness(0, -6, 0, 14), IsChecked = muted };
        panel.Children.Add(mute);

        var inSlider = AddSlider(panel, Tr("Übergang am Anfang", "Transition at the start"), 0, 3, 0.05, fadeIn, FormatSeconds);
        var outSlider = AddSlider(panel, Tr("Übergang am Ende", "Transition at the end"), 0, 3, 0.05, fadeOut, FormatSeconds);
        panel.Children.Add(new TextBlock
        {
            Text = Tr("So lange dauert es, bis die neue Lautstärke erreicht ist (und wieder zurück). 0 = sofort.",
                "This is how long it takes to reach the new volume (and to go back). 0 = instantly."),
            Opacity = 0.7,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        });

        var box = new UiMessageBox
        {
            Title = title,
            Content = panel,
            PrimaryButtonText = Tr("Übernehmen", "Apply"),
            CloseButtonText = Tr("Abbrechen", "Cancel"),
            SecondaryButtonText = Tr("Wieder normal", "Back to normal"),
            IsSecondaryButtonEnabled = current != null || muted,
        };

        void UpdateMute()
        {
            var on = mute.IsChecked == true;
            foreach (var child in panel.Children.OfType<UIElement>().Where(c => c != mute))
            {
                child.IsEnabled = !on;
                child.Opacity = on ? 0.45 : 1;
            }
        }

        mute.Checked += (_, _) => UpdateMute();
        mute.Unchecked += (_, _) => UpdateMute();
        UpdateMute();

        var result = await box.ShowDialogAsync();
        if (result == UiMessageBoxResult.Secondary)
        {
            return (VolumeChoice.Reset, 0, 0, 0);
        }

        if (result != UiMessageBoxResult.Primary)
        {
            return (VolumeChoice.Cancel, 0, 0, 0);
        }

        if (mute.IsChecked == true)
        {
            return (VolumeChoice.Mute, 0, 0, 0);
        }

        _lastDb = dbSlider.Value == 0 ? _lastDb : dbSlider.Value;
        _lastFadeIn = inSlider.Value;
        _lastFadeOut = outSlider.Value;
        return (VolumeChoice.Apply, dbSlider.Value, inSlider.Value, outSlider.Value);
    }

    /// <summary>Regler für dB, daneben ein Feld zum Eintippen (z.B. „-7,5“).</summary>
    private static Slider AddDbSlider(Panel panel, double value)
    {
        var input = new TextBox
        {
            Width = 64,
            TextAlignment = TextAlignment.Right,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(4, 2, 4, 2),
            ToolTip = Tr($"dB eintippen ({DuckRange.MinDb:0} bis +{DuckRange.MaxDb:0}), Enter = übernehmen",
                $"Type dB ({DuckRange.MinDb:0} to +{DuckRange.MaxDb:0}), Enter = apply"),
        };
        var unit = new TextBlock { Text = "dB", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(input);
        right.Children.Add(unit);
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(right, Dock.Right);
        header.Children.Add(right);
        header.Children.Add(new TextBlock { Text = Tr("Lautstärke", "Volume"), VerticalAlignment = VerticalAlignment.Center });

        var slider = new Slider
        {
            Minimum = DuckRange.MinDb,
            Maximum = DuckRange.MaxDb,
            TickFrequency = 0.1,
            IsSnapToTickEnabled = true,
            SmallChange = 1,
            LargeChange = 5,
            Value = Math.Clamp(value, DuckRange.MinDb, DuckRange.MaxDb),
            Margin = new Thickness(0, 0, 0, 10),
        };

        var typing = false;
        input.Text = FormatNumber(slider.Value);
        slider.ValueChanged += (_, e) =>
        {
            if (!typing)
            {
                input.Text = FormatNumber(e.NewValue);
            }
        };
        input.TextChanged += (_, _) =>
        {
            if (TryParseDb(input.Text, out var typed))
            {
                typing = true;
                slider.Value = Math.Clamp(typed, DuckRange.MinDb, DuckRange.MaxDb);
                typing = false;
            }
        };
        input.LostFocus += (_, _) => input.Text = FormatNumber(slider.Value);
        input.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                input.Text = FormatNumber(slider.Value);
                input.SelectAll();
            }
        };

        panel.Children.Add(header);
        panel.Children.Add(slider);
        return slider;
    }

    /// <summary>„-7,5“, „−12“, „+3 dB“ … als Zahl.</summary>
    private static bool TryParseDb(string text, out double value)
    {
        var t = text.Replace("dB", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace('−', '-')
            .Replace(',', '.')
            .Trim();
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }

    private static string FormatNumber(double db) =>
        (db > 0 ? "+" : string.Empty) + Math.Round(db, 1).ToString("0.#", Translation.Culture);

    private static Slider AddSlider(Panel panel, string label, double min, double max, double step, double value, Func<double, string> format)
    {
        var valueText = new TextBlock { FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right };
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(valueText, Dock.Right);
        header.Children.Add(valueText);
        header.Children.Add(new TextBlock { Text = label });

        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            TickFrequency = step,
            IsSnapToTickEnabled = true,
            SmallChange = step,
            LargeChange = step * 5,
            Value = Math.Clamp(value, min, max),
            Margin = new Thickness(0, 0, 0, 10),
        };
        valueText.Text = format(slider.Value);
        slider.ValueChanged += (_, e) => valueText.Text = format(e.NewValue);

        panel.Children.Add(header);
        panel.Children.Add(slider);
        return slider;
    }

    private static string FormatDb(double db) =>
        db == 0 ? "0 dB (normal)" : (db > 0 ? "+" : "−") + Math.Abs(db).ToString("0.#", CultureInfo.InvariantCulture) + " dB";

    private static string FormatSeconds(double s) =>
        s <= 0 ? Tr("sofort", "instant") : s.ToString("0.00", Translation.Culture) + " s";
}
