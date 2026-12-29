using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace ClipManager.Views;

/// <summary>
/// Eine Zeile in den Einstellungen: links Name und ein kurzer Satz, rechts der Schalter oder Knopf (Inhalt).
/// Längere Erklärungen stecken hinter dem kleinen „i“ (<see cref="More"/>). Aussehen: SettingsStyles.xaml.
/// </summary>
public sealed class SettingRow : ContentControl
{
    public static readonly DependencyProperty TitleProperty = Register(nameof(Title));
    public static readonly DependencyProperty HintProperty = Register(nameof(Hint));
    public static readonly DependencyProperty MoreProperty = Register(nameof(More));
    public static readonly DependencyProperty NewProperty = Register(nameof(New));

    /// <summary>Erste Zeile einer Karte: ohne Strich darüber.</summary>
    public static readonly DependencyProperty IsFirstProperty =
        DependencyProperty.Register(nameof(IsFirst), typeof(bool), typeof(SettingRow), new PropertyMetadata(false));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Hint
    {
        get => (string)GetValue(HintProperty);
        set => SetValue(HintProperty, value);
    }

    public string More
    {
        get => (string)GetValue(MoreProperty);
        set => SetValue(MoreProperty, value);
    }

    /// <summary>Kennung aus <see cref="Core.Settings.NewSettings"/>: „NEU“-Schild am Schalter, bis man die Zeile einmal angeklickt hat.</summary>
    public string New
    {
        get => (string)GetValue(NewProperty);
        set => SetValue(NewProperty, value);
    }

    public bool IsFirst
    {
        get => (bool)GetValue(IsFirstProperty);
        set => SetValue(IsFirstProperty, value);
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (Content is ToggleButton toggle)
        {
            if (string.IsNullOrEmpty(AutomationProperties.GetName(toggle)))
            {
                AutomationProperties.SetName(toggle, Title);
            }

            // Wie bisher schaltet auch ein Klick auf den Text um
            if (GetTemplateChild("PART_Text") is FrameworkElement text)
            {
                text.Cursor = Cursors.Hand;
                text.MouseLeftButtonUp += (_, e) =>
                {
                    if (toggle.IsEnabled)
                    {
                        toggle.IsChecked = toggle.IsChecked != true;
                        e.Handled = true;
                    }
                };
            }
        }
    }

    private static DependencyProperty Register(string name) =>
        DependencyProperty.Register(name, typeof(string), typeof(SettingRow), new PropertyMetadata(string.Empty));
}

/// <summary>Kleines „i“: Klick zeigt eine längere Erklärung, Klick woanders schließt sie wieder. Ohne Text unsichtbar.</summary>
public sealed class InfoButton : Control
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(string), typeof(InfoButton), new PropertyMetadata(string.Empty));

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }
}

/// <summary>
/// Knopf für eine Erklärung, die sich beim nächsten Klick irgendwohin von selbst schließt (StaysOpen=False). Trifft dieser Klick
/// den Knopf, ist sie schon zu, wenn er ankommt, und ginge ohne diese Bremse gleich wieder auf.
/// </summary>
public sealed class InfoToggle : ToggleButton
{
    private long _closedAt = long.MinValue / 2;

    protected override void OnUnchecked(RoutedEventArgs e)
    {
        _closedAt = Environment.TickCount64;
        base.OnUnchecked(e);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Environment.TickCount64 - _closedAt < 200)
        {
            e.Handled = true;
            return;
        }

        base.OnMouseLeftButtonDown(e);
    }
}
