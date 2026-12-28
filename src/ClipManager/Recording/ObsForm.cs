using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using ClipManager.Core.Recording;
using Microsoft.Win32;

namespace ClipManager.Recording;

/// <summary>
/// Einstellseite, wie sie OBS für einen Filter, einen Encoder oder eine Quelle beschreibt: Regler, Listen, Schalter mit den Namen und Grenzen von
/// OBS. Welche es gibt, sagt die laufende Aufnahme, Clippy muss sie nicht einzeln kennen.
/// </summary>
internal sealed class ObsForm : StackPanel
{
    private readonly DispatcherTimer _askAgain = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly Dictionary<string, Action<JsonNode?>> _show = [];
    private string _kind = "", _id = "", _shape = "";
    private JsonObject _settings = [], _values = [];
    private bool _filling;
    private int _asked;

    public ObsForm()
    {
        _askAgain.Tick += async (_, _) =>
        {
            _askAgain.Stop();
            await AskAsync();
        };
        Unloaded += (_, _) => _askAgain.Stop();
    }

    /// <summary>Etwas wurde geändert und steht schon in den übergebenen Einstellungen.</summary>
    public event Action? Changed;

    /// <summary>Namen, die hier nicht auftauchen sollen, weil Clippy sie selbst regelt.</summary>
    public HashSet<string> Hidden { get; } = [];

    /// <summary>Steht hier etwas drin, tauchen nur diese Namen auf.</summary>
    public HashSet<string> Only { get; } = [];

    /// <summary>Text, wenn es nichts zum Einstellen gibt.</summary>
    public string EmptyText { get; set; } = Tr("Hier gibt es nichts zum Einstellen.", "There's nothing to adjust here.");

    /// <summary>Seite für diese Einstellungen zeigen. Änderungen landen direkt in <paramref name="settings"/>.</summary>
    public async Task ShowAsync(string kind, string id, JsonObject settings)
    {
        if (_kind != kind || _id != id)
        {
            Clear();
        }

        (_kind, _id, _settings) = (kind, id, settings);
        await AskAsync();
    }

    public void Clear()
    {
        _askAgain.Stop();
        _asked++;
        (_kind, _id, _shape) = ("", "", "");
        _show.Clear();
        Children.Clear();
    }

    private async Task AskAsync()
    {
        var number = ++_asked;
        var answer = OwnRecorder.Link is { } link
            ? await link.AskAsync("page", new JsonObject { ["kind"] = _kind, ["id"] = _id, ["settings"] = _settings.DeepClone() }) : null;
        if (number != _asked)
        {
            return; // inzwischen eine andere Seite offen
        }

        if (answer?["data"]?["properties"] is not JsonArray properties)
        {
            if (Children.Count == 0)
            {
                Children.Add(Hint(OwnRecorder.Link is { IsConnected: true } ? Tr("Das gibt es auf diesem PC nicht.", "Not available on this PC.") : Tr("Das lässt sich einstellen, sobald die Aufnahme läuft.",
                    "You can adjust this as soon as the recording is running.")));
            }

            return;
        }

        _values = answer["data"]!["values"] as JsonObject ?? [];
        var shape = Shape(properties);
        if (shape != _shape)
        {
            // Andere Felder als eben (z. B. nach dem Wechsel von Bitrate auf CQP)
            _shape = shape;
            _show.Clear();
            Children.Clear();
            Build(this, properties);
            if (Children.Count == 0 && EmptyText.Length > 0)
            {
                Children.Add(Hint(EmptyText));
            }
        }

        _filling = true;
        foreach (var (name, show) in _show)
        {
            show(_values[name]);
        }

        _filling = false;
    }

    private static string Shape(JsonArray properties) => properties.ToJsonString();

    private void Set(string name, JsonNode? value)
    {
        if (_filling || JsonNode.DeepEquals(_settings[name] ?? _values[name], value))
        {
            return;
        }

        _settings[name] = value;
        Changed?.Invoke();

        // Manches blendet anderes ein oder aus
        _askAgain.Stop();
        _askAgain.Start();
    }

    private void Build(Panel panel, JsonArray properties)
    {
        foreach (var property in properties.OfType<JsonObject>())
        {
            var name = ObsValue.Text(property["name"]) ?? "";
            var label = Clean(ObsValue.Text(property["label"]) ?? name);
            if (Hidden.Contains(name) || Only.Count > 0 && !Only.Contains(name))
            {
                continue;
            }

            FrameworkElement? row = ObsValue.Text(property["type"]) switch
            {
                "bool" => Switch(name, label),
                "int" or "float" => Number(name, label, property),
                "list" => List(name, label, property),
                "text" => TextRow(name, label, ObsValue.Flag(property["lines"]) == true),
                "path" => PathRow(name, label, ObsValue.Flag(property["folder"]) == true),
                "info" => label.Length > 0 ? Hint(label) : null,
                "group" => Group(name, label, property),
                _ => null,
            };
            if (row is null)
            {
                continue;
            }

            row.IsEnabled = ObsValue.Flag(property["enabled"]) != false;
            if (ObsValue.Text(property["help"]) is { } help)
            {
                row.ToolTip = Clean(help);
            }

            panel.Children.Add(row);
        }
    }

    private Wpf.Ui.Controls.ToggleSwitch Switch(string name, string label)
    {
        var box = new Wpf.Ui.Controls.ToggleSwitch { Content = label, Margin = new Thickness(0, 6, 0, 6) };
        box.Click += (_, _) => Set(name, box.IsChecked == true);
        _show[name] = value => box.IsChecked = ObsValue.Flag(value) == true;
        return box;
    }

    private Grid Number(string name, string label, JsonObject property)
    {
        double min = ObsValue.Number(property["min"]) ?? 0, max = ObsValue.Number(property["max"]) ?? 100, step = ObsValue.Number(property["step"]) ?? 1;
        var whole = ObsValue.Text(property["type"]) == "int";
        var box = new NumberBox(min, max, whole ? 0 : step < 0.1 ? 2 : 1, ObsValue.Text(property["suffix"])?.Trim() ?? "");
        JsonNode Node(double v) => whole ? JsonValue.Create((long)Math.Round(v)) : JsonValue.Create(Math.Round(v, 6));
        FrameworkElement field = box;
        if (ObsValue.Flag(property["slider"]) == true && max > min)
        {
            var slider = new Slider
            {
                Minimum = min, Maximum = max, SmallChange = step, LargeChange = Math.Max(step, (max - min) / 20), VerticalAlignment = VerticalAlignment.Center,
                IsMoveToPointEnabled = true,
            };
            System.Windows.Automation.AutomationProperties.SetName(slider, label);
            slider.ValueChanged += (_, e) =>
            {
                if (!_filling)
                {
                    var value = Math.Clamp(min + Math.Round((e.NewValue - min) / step) * step, min, max);
                    box.Value = value;
                    Set(name, Node(value));
                }
            };
            box.Edited += value =>
            {
                Set(name, Node(value));
                _filling = true;
                slider.Value = value;
                _filling = false;
            };
            _show[name] = value =>
            {
                var number = ObsValue.Number(value) ?? min;
                box.Value = number;
                if (!slider.IsMouseCaptureWithin)
                {
                    slider.Value = number;
                }
            };
            var both = new DockPanel();
            box.Width = 96;
            box.Margin = new Thickness(12, 0, 0, 0);
            DockPanel.SetDock(box, Dock.Right);
            both.Children.Add(box);
            both.Children.Add(slider);
            field = both;
        }
        else
        {
            box.HorizontalAlignment = HorizontalAlignment.Left;
            box.Width = 130;
            box.Edited += value => Set(name, Node(value));
            _show[name] = value => box.Value = ObsValue.Number(value) ?? min;
        }

        return Row(label, field);
    }

    private sealed record Choice(string Label, JsonNode? Value)
    {
        public override string ToString() => Label;
    }

    private Grid List(string name, string label, JsonObject property)
    {
        var editable = ObsValue.Flag(property["editable"]) == true;
        var choices = ((property["items"] as JsonArray)?.OfType<JsonObject>() ?? []).Where(i => ObsValue.Flag(i["disabled"]) != true)
            .Select(i => new Choice(Clean(ObsValue.Text(i["label"]) ?? ""), i["value"]?.DeepClone())).ToList();
        var combo = new ComboBox { MaxDropDownHeight = 420 };
        foreach (var choice in choices)
        {
            combo.Items.Add(choice);
        }

        System.Windows.Automation.AutomationProperties.SetName(combo, label);
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is Choice { Value: { } value })
            {
                Set(name, value.DeepClone());
            }
        };
        _show[name] = value =>
        {
            var match = choices.FirstOrDefault(c => JsonNode.DeepEquals(c.Value, value))
                ?? choices.FirstOrDefault(c => ObsValue.Number(c.Value) is { } n && n == ObsValue.Number(value));
            if (match is null && ObsValue.Text(value) is { Length: > 0 } text)
            {
                // Gibt es gerade nicht (Programm zu, Gerät abgesteckt), bleibt aber eingestellt
                var window = editable ? ObsWindow.Parse(text) : default;
                match = new Choice(window.Exe is { Length: > 0 } exe ? Tr($"{window.Title} ({exe}), gerade zu",
                    $"{window.Title} ({exe}), currently closed") : Tr($"{text} (gerade nicht da)",
                    $"{text} (not there right now)"), value!.DeepClone());
                choices.Add(match);
                combo.Items.Add(match);
            }

            combo.SelectedItem = match;
        };
        return Row(label, combo);
    }

    private Grid TextRow(string name, string label, bool lines)
    {
        var box = new Wpf.Ui.Controls.TextBox { AcceptsReturn = lines, MinHeight = lines ? 70 : 0, TextWrapping = lines ? TextWrapping.Wrap : TextWrapping.NoWrap };
        box.LostKeyboardFocus += (_, _) => Set(name, box.Text);
        _show[name] = value =>
        {
            if (!box.IsKeyboardFocused)
            {
                box.Text = ObsValue.Text(value) ?? "";
            }
        };
        return Row(label, box);
    }

    private Grid PathRow(string name, string label, bool folder)
    {
        var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var button = new Wpf.Ui.Controls.Button { Content = Tr("Auswählen …", "Choose …"), Margin = new Thickness(12, 0, 0, 0) };
        button.Click += (_, _) =>
        {
            string? path = null;
            if (folder)
            {
                var dialog = new OpenFolderDialog { Title = label };
                path = dialog.ShowDialog() == true ? dialog.FolderName : null;
            }
            else
            {
                var dialog = new OpenFileDialog { Title = label };
                path = dialog.ShowDialog() == true ? dialog.FileName : null;
            }

            if (path is not null)
            {
                Set(name, path.Replace('\\', '/'));
                text.Text = path;
            }
        };
        _show[name] = value => text.Text = ObsValue.Text(value) is { Length: > 0 } path ? path : Tr("nichts gewählt", "nothing selected");
        var row = new DockPanel();
        DockPanel.SetDock(button, Dock.Right);
        row.Children.Add(button);
        row.Children.Add(text);
        return Row(label, row);
    }

    private StackPanel Group(string name, string label, JsonObject property)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 8, 0, 4) };
        var inner = new StackPanel { Margin = new Thickness(14, 0, 0, 0) };
        if (ObsValue.Flag(property["checkable"]) == true)
        {
            panel.Children.Add(Switch(name, label));
            var show = _show[name];
            _show[name] = value =>
            {
                show(value);
                inner.IsEnabled = ObsValue.Flag(value) == true;
            };
        }
        else
        {
            panel.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        }

        Build(inner, property["items"] as JsonArray ?? []);
        panel.Children.Add(inner);
        return panel;
    }

    public static Grid Row(string label, FrameworkElement field)
    {
        var grid = new Grid { Margin = new Thickness(0, 5, 0, 5), MinHeight = 32 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MaxWidth = 230 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        var text = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        if (field is NumberBox)
        {
            // Die Vorlage von WPF-UI übernimmt die Ausrichtung in den Rahmen, links ausgerichtet würde das Feld nur so breit wie die Zahl
            field.HorizontalAlignment = HorizontalAlignment.Stretch;
            field = new Border { Child = field, HorizontalAlignment = HorizontalAlignment.Left };
        }

        field.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(field, 1);
        grid.Children.Add(text);
        grid.Children.Add(field);
        return grid;
    }

    private static TextBlock Hint(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 6) };
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        return block;
    }

    /// <summary>OBS schreibt manche Texte als HTML und hängt an andere einen Doppelpunkt.</summary>
    private static string Clean(string text)
    {
        text = System.Text.RegularExpressions.Regex.Replace(text.Replace('\u202F', '\u00A0').Replace("<br>", "\n").Replace("</p>", "\n"), "<[^>]+>", "");
        return System.Net.WebUtility.HtmlDecode(text).Trim().TrimEnd(':');
    }
}

/// <summary>Kleines Zahlenfeld mit Einheit. Übernimmt bei Enter oder beim Verlassen, Pfeil hoch/runter ändert um einen Schritt.</summary>
internal sealed class NumberBox : TextBox
{
    private readonly double _min, _max;
    private readonly int _digits;
    private readonly string _unit;
    private double _value;

    public NumberBox(double min, double max, int digits, string unit)
    {
        (_min, _max, _digits, _unit) = (min, max, digits, unit);
        TextAlignment = TextAlignment.Right;
        VerticalContentAlignment = VerticalAlignment.Center;
        SetResourceReference(StyleProperty, typeof(TextBox));
        LostKeyboardFocus += (_, _) => Take();
        GotKeyboardFocus += (_, _) => Dispatcher.BeginInvoke(SelectAll);
        PreviewKeyDown += (_, e) =>
        {
            var step = e.Key switch { Key.Up => 1, Key.Down => -1, _ => 0 };
            if (e.Key == Key.Enter)
            {
                Take();
                SelectAll();
                e.Handled = true;
            }
            else if (step != 0)
            {
                Take(_value + step * Math.Pow(10, -Math.Min(1, _digits)));
                e.Handled = true;
            }
        };
        Show();
    }

    public event Action<double>? Edited;

    public double Value
    {
        get => _value;
        set
        {
            _value = value;
            if (!IsKeyboardFocused)
            {
                Show();
            }
        }
    }

    private void Take()
    {
        var text = Text.Replace("−", "-").Replace(_unit.Length > 0 ? _unit : "\0", "").Replace(',', '.').Trim();
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value))
        {
            Take(value);
        }
        else
        {
            Show();
        }
    }

    private void Take(double value)
    {
        value = Math.Round(Math.Clamp(value, _min, _max), _digits);
        var changed = Math.Abs(value - _value) > 1e-9;
        _value = value;
        Show();
        if (changed)
        {
            Edited?.Invoke(value);
        }
    }

    private void Show() => Text = (_value.ToString(_digits == 0 ? "0" : _digits == 1 ? "0.#" : "0.##", Translation.Culture).Replace("-", "−") + " " + _unit).Trim();
}
