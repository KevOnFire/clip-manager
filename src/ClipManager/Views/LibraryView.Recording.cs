using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using ClipManager.Core.Recording;
using ClipManager.ObsSetup;
using ClipManager.Recording;
using Microsoft.Win32;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace ClipManager.Views;

/// <summary>Knopf neben der Suche: zeigt, was Clippy gerade aufnimmt, und stellt im Menü darunter Monitor und Bild um.</summary>
public partial class LibraryView
{
    private const double RecordingMenuWidth = 372;

    private static readonly Brush RecordingRed = Frozen(0xFF, 0x4B, 0x4B);
    private static readonly Brush RecordingWaits = Frozen(0x9A, 0x92, 0xA0);
    private static readonly Brush RecordingWarns = Frozen(0xFF, 0xB0, 0x4A);

    private RecordingStatus? _recordingStatus;
    private RecordingLabel? _recordingLabel;
    private IReadOnlyList<MonitorChoice>? _monitors;
    private DateTime _recordingClosedAt;
    private bool _recordingJustClosed;

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    /// <summary>Angeschlossene Monitore. Gemerkt, bis Windows meldet, dass sich etwas geändert hat.</summary>
    private IReadOnlyList<MonitorChoice> ConnectedMonitors => _monitors ??= ObsInstall.Monitors();

    /// <summary>Der eingestellte Monitor, null = gerade nicht angeschlossen.</summary>
    private MonitorChoice? ChosenMonitor(RecordingVideo video) =>
        ConnectedMonitors.FirstOrDefault(m => video.MonitorId.Length == 0 ? m.Primary : m.Id == video.MonitorId);

    private void WatchRecordingPopup()
    {
        // Wie beim Kalender: Klick auf den Knopf bei offenem Menü macht es nur zu
        DependencyPropertyDescriptor.FromProperty(Popup.IsOpenProperty, typeof(Popup)).AddValueChanged(RecordingPopup, (_, _) =>
        {
            if (!RecordingPopup.IsOpen)
            {
                _recordingClosedAt = DateTime.UtcNow;
            }
        });
        RecordingButton.AddHandler(MouseLeftButtonDownEvent, new MouseButtonEventHandler((_, _) =>
            _recordingJustClosed = (DateTime.UtcNow - _recordingClosedAt).TotalMilliseconds < 150), handledEventsToo: true);

        ShowTabs.SizeChanged += (_, _) => FitSearchBox();
        SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            _monitors = null;
            UpdateRecordingButton();
            if (RecordingPopup.IsOpen)
            {
                ShowRecordingMenu();
            }
        });
    }

    /// <summary>Stand der eigenen Aufnahme (alle 2 s), null = Clippy nimmt nicht selbst auf.</summary>
    public void ShowRecording(RecordingStatus? status)
    {
        _recordingStatus = status;
        UpdateRecordingButton();
    }

    private void UpdateRecordingButton()
    {
        if (_recordingStatus is not { } status || OwnRecorder.Config is not { } config)
        {
            RecordingPopup.IsOpen = false;
            if (_recordingLabel is not null)
            {
                _recordingLabel = null;
                RecordingButton.Visibility = Visibility.Collapsed;
                FitSearchBox();
            }

            return;
        }

        var label = RecordingLabel.Of(status, config.Video.Source, ChosenMonitor(config.Video)?.Number);
        if (label == _recordingLabel)
        {
            return;
        }

        _recordingLabel = label;
        RecordingDot.Fill = label.IsProblem ? RecordingWarns : label.IsRecording ? RecordingRed : RecordingWaits;
        ShowIcon(RecordingIcon, label.Game.Length > 0 ? GameIcons.Get(label.Game) : null);
        RecordingSymbol.Visibility = RecordingIcon.Content is null ? Visibility.Visible : Visibility.Collapsed;
        RecordingSymbol.Symbol = label.Monitor.Length > 0 || label.IsProblem ? SymbolRegular.Desktop24 : SymbolRegular.Games24;
        RecordingText.Inlines.Clear();
        RecordingText.Inlines.Add(new Run(label.Title) { FontWeight = label.IsRecording ? FontWeights.SemiBold : FontWeights.Normal });
        if (label.Monitor.Length > 0)
        {
            RecordingText.Inlines.Add(new Run($" · {label.Monitor}"));
        }

        var words = label.Monitor.Length > 0 ? $"{label.Title}, {label.Monitor}" : label.Title;
        words = label.IsRecording ? Tr($"Nimmt gerade auf: {words}", $"Recording now: {words}") : words;
        RecordingButton.ToolTip = $"{words}\n{Tr("Klick: Monitor und Bild umstellen", "Click: change monitor and picture")}";
        AutomationProperties.SetName(RecordingButton, words);
        RecordingButton.Visibility = Visibility.Visible;
        FitSearchBox();
    }

    /// <summary>
    /// So viel Platz bleibt in der Leiste oben für den Text auf dem Aufnahme-Knopf. Unter 0 passen nicht einmal mehr alle Reiter,
    /// auch wenn auf dem Knopf nur Punkt und Symbol stehen.
    /// </summary>
    private double FreeInBar(double search)
    {
        // Logo mit Name, runde Knöpfe und Abstände (365) und der Aufnahme-Knopf ohne Text (95)
        var tabs = ShowTabs.Children.OfType<FrameworkElement>().Sum(t => t.DesiredSize.Width);
        return ActualWidth - tabs - search - 365 - 95;
    }

    // ---------- Menü ----------

    private void RecordingButton_Click(object sender, RoutedEventArgs e)
    {
        if (_recordingJustClosed)
        {
            _recordingJustClosed = false;
            return;
        }

        _monitors = null;
        UpdateRecordingButton();
        ShowRecordingMenu();
        RecordingPopup.HorizontalOffset = RecordingButton.ActualWidth - RecordingMenuWidth; // rechts bündig mit dem Knopf
        RecordingPopup.IsOpen = true;
        RecordingMenu.Focus(); // damit Esc und Tab hier ankommen
    }

    private void RecordingPopup_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            RecordingPopup.IsOpen = false;
            RecordingButton.Focus();
            e.Handled = true;
        }
    }

    private void ShowRecordingMenu()
    {
        if (OwnRecorder.Config is not { } config)
        {
            return;
        }

        var onlyGame = config.Video.Source == RecordingPicture.Game;
        ShowMonitorTiles(config, onlyGame);

        RecordingSources.Children.Clear();
        AddSource(config, RecordingPicture.Game, SymbolRegular.Games24, Tr("Nur das Spiel", "Game only"),
            Tr("Dein Desktop landet nie im Clip", "Your desktop never ends up in the clip"));
        AddSource(config, RecordingPicture.GameOrMonitor, SymbolRegular.DesktopFlow24, Tr("Spiel, sonst Desktop", "Game, otherwise desktop"),
            Tr("Ohne Spiel wird der Desktop aufgenommen", "Without a game, the desktop is recorded"));
        AddSource(config, RecordingPicture.Monitor, SymbolRegular.Desktop24, Tr("Ganzer Desktop", "Whole desktop"),
            Tr("Nimmt immer alles auf, was auf dem Monitor ist", "Always records everything on the monitor"));

        RecordingOnlyGame.Visibility = onlyGame ? Visibility.Collapsed : Visibility.Visible;
        RecordingOnlyGameSwitch.IsChecked = config.OnlyWithGame;
        RecordingNote.Text = onlyGame
            ? Tr("Hier ist der Monitor egal, Clippy nimmt nur das Spiel auf. Drückst du auf einen, wird daraus „Spiel, sonst Desktop“.",
                "The monitor doesn't matter here, Clippy only records the game. If you click one, this becomes “Game, otherwise desktop”.")
            : Tr("Wechselst du Monitor oder Bild, fängt die Aufnahme neu an. Was davor war, kannst du dann nicht mehr clippen.",
                "If you change the monitor or picture, the recording starts over. You can't clip what happened before that.");
    }

    private void ShowMonitorTiles(RecordingConfig config, bool onlyGame)
    {
        RecordingMonitors.Children.Clear();
        RecordingMonitors.Opacity = onlyGame ? 0.5 : 1;
        var chosen = ChosenMonitor(config.Video);
        foreach (var monitor in ConnectedMonitors.OrderBy(m => m.Left))
        {
            var text = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = monitor.Number, FontSize = 20, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            text.Children.Add(Small($"{monitor.Width}×{monitor.Height}"));
            if (monitor.Primary)
            {
                text.Children.Add(Small(Tr("Hauptmonitor", "Main monitor")));
            }

            // Breite ungefähr wie das echte Bild, damit man seine Monitore wiedererkennt (Ultrawide, Hochkant)
            var button = MenuButton(text, !onlyGame && monitor == chosen);
            button.Width = Math.Clamp(80.0 * monitor.Width / Math.Max(1, monitor.Height), 96, 170);
            button.Height = 80;
            button.Margin = new Thickness(4, 0, 4, 6);
            AutomationProperties.SetName(button, monitor.Name);
            button.Click += (_, _) =>
            {
                if (!onlyGame && monitor == ChosenMonitor(config.Video))
                {
                    return;
                }

                var before = ChosenMonitor(config.Video);
                config.SwitchMonitor(monitor.Primary ? "" : monitor.Id, before is null ? null : SizeOf(before), SizeOf(monitor));
                if (onlyGame)
                {
                    config.Video.Source = RecordingPicture.GameOrMonitor;
                }

                RecordingChanged();
            };
            RecordingMonitors.Children.Add(button);
        }

        static MonitorSize SizeOf(MonitorChoice m) => new(m.Id, m.Width, m.Height);

        static TextBlock Small(string text)
        {
            var block = new TextBlock { Text = text, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
            block.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            return block;
        }
    }

    private void AddSource(RecordingConfig config, string source, SymbolRegular symbol, string title, string hint)
    {
        var icon = new SymbolIcon { Symbol = symbol, FontSize = 18, Margin = new Thickness(0, 0, 11, 0), VerticalAlignment = VerticalAlignment.Center };
        var under = new TextBlock { Text = hint, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        under.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold });
        text.Children.Add(under);
        var row = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(text);

        var button = MenuButton(row, config.Video.Source == source);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Padding = new Thickness(10, 7, 10, 7);
        button.Margin = new Thickness(0, 0, 0, 2);
        AutomationProperties.SetName(button, title);
        button.Click += (_, _) =>
        {
            if (config.Video.Source != source)
            {
                config.Video.Source = source;
                RecordingChanged();
            }
        };
        RecordingSources.Children.Add(button);
    }

    private static Button MenuButton(object content, bool chosen)
    {
        var button = new Button { Content = content, Focusable = true };
        button.SetResourceReference(StyleProperty, "DateCell");
        if (chosen)
        {
            button.SetResourceReference(BackgroundProperty, "AccentSoftBrush");
            button.SetResourceReference(BorderBrushProperty, "AccentFrameBrush");
            AutomationProperties.SetItemStatus(button, Tr("ausgewählt", "selected"));
        }

        return button;
    }

    private void RecordingOnlyGame_Click(object sender, RoutedEventArgs e)
    {
        if (OwnRecorder.Config is { } config)
        {
            config.OnlyWithGame = RecordingOnlyGameSwitch.IsChecked == true;
            RecordingChanged();
        }
    }

    private void RecordingChanged()
    {
        OwnRecorder.Save();
        UpdateRecordingButton();
        ShowRecordingMenu();
        RecordingMenu.Focus(); // die gedrückte Kachel gibt es nicht mehr
    }
}
