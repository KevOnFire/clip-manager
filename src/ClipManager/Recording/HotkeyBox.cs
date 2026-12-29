using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows.Input;
using ClipManager.Core.Obs;
using ClipManager.Core.Recording;
using Wpf.Ui.Controls;

namespace ClipManager.Recording;

/// <summary>
/// Taste einstellen: anklicken, Taste drücken (auch mit Strg/Shift/Alt oder eine Maustaste), fertig. Rechtsklick oder Esc bricht ab, Entf nimmt
/// die Taste weg. Solange es wartet, reagiert die Aufnahme auf keine Taste, sonst gäbe es dabei einen Clip.
/// </summary>
internal sealed partial class HotkeyBox : Button
{
    private RecordingHotkey? _hotkey;
    private bool _waiting;

    public HotkeyBox()
    {
        SetResourceReference(StyleProperty, typeof(Button));
        MinWidth = 220;
        Icon = new SymbolIcon(SymbolRegular.Keyboard24);
        Click += (_, _) => Wait(true);
        LostKeyboardFocus += (_, _) => Wait(false);
        Unloaded += (_, _) => Wait(false);
        ShowKey();
    }

    /// <summary>Wartet gerade auf eine Taste, dann gehört ihm jede (auch F1).</summary>
    public bool IsWaiting => _waiting;

    public event Action<RecordingHotkey?>? Edited;

    /// <summary>Belegt eine andere Funktion diese Taste schon? Dann nennt es deren Namen, und das Feld wartet auf eine andere Taste.</summary>
    public Func<RecordingHotkey, string?>? UsedBy { get; set; }

    public RecordingHotkey? Hotkey
    {
        get => _hotkey;
        set
        {
            _hotkey = value;
            ShowKey();
        }
    }

    private void ShowKey()
    {
        Content = _waiting ? Tr("Drück jetzt deine Taste …", "Press your key now …") : _hotkey is { Key.Length: > 0 } key ? key.Text : Tr("Keine Taste", "No key");
        Appearance = _waiting ? ControlAppearance.Primary : ControlAppearance.Secondary;
    }

    private void Wait(bool on)
    {
        if (_waiting == on)
        {
            return;
        }

        _waiting = on;
        ShowKey();
        _ = OwnRecorder.Link?.SendAsync("hotkeys", new JsonObject { ["on"] = !on });
    }

    private void Take(RecordingHotkey? hotkey)
    {
        if (hotkey is not null && UsedBy?.Invoke(hotkey) is { } other)
        {
            Content = Tr($"Ist schon die {other}, nimm eine andere", $"Already the {other}, pick another one");
            return;
        }

        _hotkey = hotkey;
        Wait(false);
        Edited?.Invoke(hotkey);
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        if (!_waiting)
        {
            base.OnPreviewMouseDown(e);
            return;
        }

        e.Handled = true;
        if (e.ChangedButton is MouseButton.Left or MouseButton.Right)
        {
            Wait(false);
        }
        else if (ObsHotkeys.FromWpf(e.ChangedButton.ToString()) is { } key)
        {
            Take(New(key));
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (!_waiting)
        {
            base.OnPreviewKeyDown(e);
            return;
        }

        // Auch Alt und F10, die Windows sonst fürs Menü nimmt
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (key)
        {
            case Key.Escape:
                Wait(false);
                break;
            case Key.Delete when Keyboard.Modifiers == ModifierKeys.None:
                Take(null);
                break;
            case Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt:
                var m = Keyboard.Modifiers;
                Content = ObsHotkeys.Describe("…", m.HasFlag(ModifierKeys.Control), m.HasFlag(ModifierKeys.Shift), m.HasFlag(ModifierKeys.Alt));
                break;
            default:
                if (ObsHotkeys.FromWpf(key.ToString()) is { } known)
                {
                    Take(New(known with { Label = Label(key) ?? known.Label }));
                }
                else
                {
                    Content = Tr("Die Taste geht nicht, nimm eine andere", "That key doesn't work, use another one");
                }

                break;
        }
    }

    private static RecordingHotkey New(ObsKey key)
    {
        var m = Keyboard.Modifiers;
        return new RecordingHotkey
        {
            Key = key.ObsName, Label = key.Label, Ctrl = m.HasFlag(ModifierKeys.Control), Shift = m.HasFlag(ModifierKeys.Shift), Alt = m.HasFlag(ModifierKeys.Alt),
        };
    }

    /// <summary>Bei Sondertasten das Zeichen, das auf dieser Tastatur wirklich draufsteht (z. B. Ü).</summary>
    private static string? Label(Key key)
    {
        if (!key.ToString().StartsWith("Oem", StringComparison.Ordinal))
        {
            return null;
        }

        var character = MapVirtualKeyW((uint)KeyInterop.VirtualKeyFromKey(key), 2) & 0x7FFF;
        return character > 32 ? char.ToUpper((char)character).ToString() : null;
    }

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint code, uint type);
}
