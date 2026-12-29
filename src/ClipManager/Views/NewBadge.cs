using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ClipManager.Core.Settings;

namespace ClipManager.Views;

/// <summary>
/// Kleines „NEU“-Schild, sitzt oben rechts an einer neuen Einstellung (<see cref="Setting"/>) oder links am Bereich (<see cref="Page"/>).
/// Es sucht sich selbst, woran es hängt (Zeile, Knopf, Bereich, sonst die Karte), und geht weg, sobald man einmal darauf drückt.
/// Was neu ist, steht in <see cref="NewSettings"/>. Aussehen: SettingsStyles.xaml.
/// </summary>
public sealed class NewBadge : Control
{
    public static readonly DependencyProperty SettingProperty = Register(nameof(Setting));
    public static readonly DependencyProperty PageProperty = Register(nameof(Page));

    private static event Action? Pressed;

    private UIElement? _target;

    public NewBadge()
    {
        Visibility = Visibility.Collapsed;
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
    }

    public string Setting
    {
        get => (string)GetValue(SettingProperty);
        set => SetValue(SettingProperty, value);
    }

    public string Page
    {
        get => (string)GetValue(PageProperty);
        set => SetValue(PageProperty, value);
    }

    private bool IsNew => Page.Length > 0 ? NewSettings.IsPageNew(App.Settings, Page) : NewSettings.IsNew(App.Settings, Setting);

    private void Attach()
    {
        Detach();
        if (!IsNew)
        {
            Visibility = Visibility.Collapsed;
            return;
        }

        Visibility = Visibility.Visible;
        Pressed += Update;
        _target = FindTarget();
        _target?.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnMouse), true);
        _target?.AddHandler(PreviewKeyDownEvent, new KeyEventHandler(OnKey), true);
    }

    private void Detach()
    {
        Pressed -= Update;
        _target?.RemoveHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnMouse));
        _target?.RemoveHandler(PreviewKeyDownEvent, new KeyEventHandler(OnKey));
        _target = null;
    }

    private void Update()
    {
        if (!IsNew)
        {
            Visibility = Visibility.Collapsed;
            Detach();
        }
    }

    private void OnMouse(object sender, MouseButtonEventArgs e) => Press();

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Space or Key.Enter)
        {
            Press();
        }
    }

    private void Press()
    {
        if (Page.Length > 0 ? NewSettings.PressPage(App.Settings, Page) : NewSettings.Press(App.Settings, Setting))
        {
            App.SaveSettings();
            Pressed?.Invoke();
        }
    }

    private UIElement? FindTarget()
    {
        Border? card = null;
        for (var parent = VisualTreeHelper.GetParent(this); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is SettingRow or ListBoxItem or ButtonBase)
            {
                return (UIElement)parent;
            }

            card ??= parent as Border;
        }

        return card;
    }

    private static DependencyProperty Register(string name) =>
        DependencyProperty.Register(name, typeof(string), typeof(NewBadge), new PropertyMetadata(string.Empty));
}
