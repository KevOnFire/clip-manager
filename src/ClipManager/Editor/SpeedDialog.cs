using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using ClipManager.Core.Editing;
using UiMessageBox = Wpf.Ui.Controls.MessageBox;
using UiMessageBoxResult = Wpf.Ui.Controls.MessageBoxResult;

namespace ClipManager.Editor;

/// <summary>Was im Fenster "Tempo ändern" gewählt wurde.</summary>
internal sealed record SpeedChoice(bool Apply, bool Reset, double Speed, double RampIn, double RampOut, bool Smooth)
{
    public static readonly SpeedChoice Cancel = new(false, false, 1, 0, 0, false);
}

/// <summary>
/// Fenster zum Einstellen einer Tempo-Stelle: Zeitlupe/Zeitraffer (0,1×–4×), weicher Übergang rein/raus,
/// flüssige Zeitlupe (Zwischenbilder). Der Ton bleibt in der Tonhöhe gleich.
/// </summary>
internal static class SpeedDialog
{
    // Zuletzt gewählte Werte (für die nächste neue Stelle).
    private static double _lastSpeed = 0.5;
    private static double _lastRampIn = SpeedRange.RampSeconds;
    private static double _lastRampOut = SpeedRange.RampSeconds;
    private static bool _lastSmooth;

    private static readonly double[] Presets = { 0.1, 0.25, 0.5, 0.75, 1.5, 2, 4 };

    /// <param name="length">Länge der Stelle im Original (für "dauert danach …").</param>
    public static async Task<SpeedChoice> ShowAsync(string title, TimeSpan length, SpeedRange? current)
    {
        var speed = current?.Speed ?? _lastSpeed;
        var panel = new StackPanel { Width = 400 };

        var big = new TextBlock { FontSize = 34, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 2) };
        var word = new TextBlock { Opacity = 0.75, Margin = new Thickness(0, 0, 0, 10) };
        panel.Children.Add(big);
        panel.Children.Add(word);

        // Regler gleichmäßig im Verhältnis (log2): 0,25× ist genauso weit von 0,5× weg wie 0,5× von 1×.
        var slider = new Slider
        {
            Minimum = Math.Log2(SpeedRange.MinSpeed),
            Maximum = Math.Log2(SpeedRange.MaxSpeed),
            SmallChange = 0.05,
            LargeChange = 0.5,
            Value = Math.Log2(speed),
            Margin = new Thickness(0, 0, 0, 8),
        };

        var presets = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var value in Presets)
        {
            var button = new Button { Content = SpeedRange.Format(value), Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 4, 10, 4) };
            button.Click += (_, _) => slider.Value = Math.Log2(value);
            presets.Children.Add(button);
        }

        panel.Children.Add(presets);
        panel.Children.Add(slider);

        var result = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) };
        panel.Children.Add(result);

        var inSlider = AddSlider(panel, Tr("Übergang am Anfang", "Transition at the start"), current?.RampIn ?? _lastRampIn);
        var outSlider = AddSlider(panel, Tr("Übergang am Ende", "Transition at the end"), current?.RampOut ?? _lastRampOut);
        panel.Children.Add(new TextBlock
        {
            Text = Tr("So lange dauert es, bis das neue Tempo erreicht ist (und wieder zurück). 0 = sofort.",
                "This is how long it takes to reach the new speed (and to go back). 0 = instantly."),
            Opacity = 0.7,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
        });

        var smooth = new CheckBox
        {
            Content = Tr("Flüssige Zeitlupe (Zwischenbilder berechnen)", "Smooth slow motion (calculate in-between frames)"),
            IsChecked = current?.Smooth ?? _lastSmooth,
        };
        panel.Children.Add(smooth);
        var smoothHint = new TextBlock
        {
            Text = Tr("Sonst ruckelt starke Zeitlupe etwas. Nur im Export zu sehen, der dauert damit länger.",
                "Otherwise strong slow motion stutters a bit. Only visible in the export, which takes longer with it."),
            Opacity = 0.7,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(28, 0, 0, 10),
        };
        panel.Children.Add(smoothHint);
        panel.Children.Add(new TextBlock
        {
            Text = Tr("Der Ton wird mit gestreckt, bleibt aber in der Tonhöhe gleich (keine Mickymaus-Stimme).",
                "The audio is stretched along but keeps its pitch (no chipmunk voice)."),
            Opacity = 0.7,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        });

        double Current() => Math.Round(Math.Clamp(Math.Pow(2, slider.Value), SpeedRange.MinSpeed, SpeedRange.MaxSpeed), 2);

        void Update()
        {
            var s = Current();
            big.Text = SpeedRange.Format(s);
            word.Text = s < 1
                ? Tr($"Zeitlupe, {(1 / s).ToString("0.#", Translation.Culture)}× so lang", $"Slow motion, {(1 / s).ToString("0.#", Translation.Culture)}× as long")
                : s > 1 ? Tr($"Zeitraffer, {s.ToString("0.##", Translation.Culture)}× so schnell", $"Time-lapse, {s.ToString("0.##", Translation.Culture)}× as fast") : "Normal";
            var after = TimeSpan.FromSeconds(length.TotalSeconds / s);
            result.Text = Tr($"Die Stelle dauert danach ca. {TimeText.Format(after)} statt {TimeText.Format(length)} (ohne Übergänge gerechnet).",
                $"The section will then last about {TimeText.Format(after)} instead of {TimeText.Format(length)} (without transitions).");
            smooth.IsEnabled = s < 1;
            smoothHint.Opacity = s < 1 ? 0.7 : 0.35;
        }

        slider.ValueChanged += (_, _) => Update();
        Update();

        var box = new UiMessageBox
        {
            Title = title,
            Content = panel,
            PrimaryButtonText = Tr("Übernehmen", "Apply"),
            CloseButtonText = Tr("Abbrechen", "Cancel"),
            SecondaryButtonText = Tr("Wieder normal", "Back to normal"),
            IsSecondaryButtonEnabled = current != null,
        };

        var answer = await box.ShowDialogAsync();
        if (answer == UiMessageBoxResult.Secondary)
        {
            return new SpeedChoice(false, true, 1, 0, 0, false);
        }

        if (answer != UiMessageBoxResult.Primary)
        {
            return SpeedChoice.Cancel;
        }

        var chosen = Current();
        if (Math.Abs(chosen - 1) > 0.001)
        {
            _lastSpeed = chosen;
        }

        _lastRampIn = inSlider.Value;
        _lastRampOut = outSlider.Value;
        _lastSmooth = smooth.IsChecked == true;
        return new SpeedChoice(true, false, chosen, inSlider.Value, outSlider.Value, smooth.IsChecked == true && chosen < 1);
    }

    private static Slider AddSlider(Panel panel, string label, double value)
    {
        var valueText = new TextBlock { FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right };
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(valueText, Dock.Right);
        header.Children.Add(valueText);
        header.Children.Add(new TextBlock { Text = label });

        var slider = new Slider
        {
            Minimum = 0,
            Maximum = SpeedRange.MaxRamp,
            TickFrequency = 0.05,
            IsSnapToTickEnabled = true,
            SmallChange = 0.05,
            LargeChange = 0.25,
            Value = Math.Clamp(value, 0, SpeedRange.MaxRamp),
            Margin = new Thickness(0, 0, 0, 10),
        };

        static string Format(double s) => s <= 0 ? Tr("sofort", "instant") : s.ToString("0.00", Translation.Culture) + " s";
        valueText.Text = Format(slider.Value);
        slider.ValueChanged += (_, e) => valueText.Text = Format(e.NewValue);
        panel.Children.Add(header);
        panel.Children.Add(slider);
        return slider;
    }
}
