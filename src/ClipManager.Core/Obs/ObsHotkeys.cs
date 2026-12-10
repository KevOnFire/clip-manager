namespace ClipManager.Core.Obs;

/// <summary>Eine Taste für OBS: interner OBS-Name und deutscher Anzeigename.</summary>
public sealed record ObsKey(string ObsName, string Label);

/// <summary>
/// Übersetzt Tasten aus dem Tasten-Feld des Assistenten (Namen wie WPFs <c>Key</c>/<c>MouseButton</c>,
/// z.B. „F9“, „D5“, „NumPad3“, „XButton1“) in OBS-Tastennamen („OBS_KEY_F9“ …).
/// </summary>
public static class ObsHotkeys
{
    public static ObsKey Default { get; } = new("OBS_KEY_F9", "F9");

    private static readonly Dictionary<string, ObsKey> Special = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Pause"] = new("OBS_KEY_PAUSE", "Pause"),
        ["Insert"] = new("OBS_KEY_INSERT", "Einfg"),
        ["Delete"] = new("OBS_KEY_DELETE", "Entf"),
        ["Home"] = new("OBS_KEY_HOME", "Pos1"),
        ["End"] = new("OBS_KEY_END", "Ende"),
        ["PageUp"] = new("OBS_KEY_PAGEUP", "Bild auf"),
        ["Prior"] = new("OBS_KEY_PAGEUP", "Bild auf"),
        ["PageDown"] = new("OBS_KEY_PAGEDOWN", "Bild ab"),
        ["Next"] = new("OBS_KEY_PAGEDOWN", "Bild ab"),
        ["Scroll"] = new("OBS_KEY_SCROLLLOCK", "Rollen"),
        ["Space"] = new("OBS_KEY_SPACE", "Leertaste"),
        ["Up"] = new("OBS_KEY_UP", "Pfeil hoch"),
        ["Down"] = new("OBS_KEY_DOWN", "Pfeil runter"),
        ["Left"] = new("OBS_KEY_LEFT", "Pfeil links"),
        ["Right"] = new("OBS_KEY_RIGHT", "Pfeil rechts"),
        ["Multiply"] = new("OBS_KEY_NUMASTERISK", "Num *"),
        ["Add"] = new("OBS_KEY_NUMPLUS", "Num +"),
        ["Subtract"] = new("OBS_KEY_NUMMINUS", "Num -"),
        ["Divide"] = new("OBS_KEY_NUMSLASH", "Num /"),
        ["Decimal"] = new("OBS_KEY_NUMPERIOD", "Num ,"),
        ["Tab"] = new("OBS_KEY_TAB", "Tab"),
        ["Return"] = new("OBS_KEY_RETURN", "Enter"),
        ["Back"] = new("OBS_KEY_BACKSPACE", "Rück"),
        ["Snapshot"] = new("OBS_KEY_PRINT", "Druck"),
        ["PrintScreen"] = new("OBS_KEY_PRINT", "Druck"),
        ["Capital"] = new("OBS_KEY_CAPSLOCK", "Feststell"),
        // Sondertasten (Namen in OBS nach US-Tastatur, Anzeige wie auf der deutschen; Clippy zeigt sonst das echte Zeichen)
        ["Oem1"] = new("OBS_KEY_SEMICOLON", "Ü"),
        ["OemSemicolon"] = new("OBS_KEY_SEMICOLON", "Ü"),
        ["Oem3"] = new("OBS_KEY_ASCIITILDE", "Ö"),
        ["OemTilde"] = new("OBS_KEY_ASCIITILDE", "Ö"),
        ["Oem7"] = new("OBS_KEY_APOSTROPHE", "Ä"),
        ["OemQuotes"] = new("OBS_KEY_APOSTROPHE", "Ä"),
        ["Oem4"] = new("OBS_KEY_BRACKETLEFT", "ß"),
        ["OemOpenBrackets"] = new("OBS_KEY_BRACKETLEFT", "ß"),
        ["Oem6"] = new("OBS_KEY_BRACKETRIGHT", "´"),
        ["OemCloseBrackets"] = new("OBS_KEY_BRACKETRIGHT", "´"),
        ["Oem5"] = new("OBS_KEY_BACKSLASH", "^"),
        ["OemPipe"] = new("OBS_KEY_BACKSLASH", "^"),
        ["Oem2"] = new("OBS_KEY_SLASH", "#"),
        ["OemQuestion"] = new("OBS_KEY_SLASH", "#"),
        ["Oem102"] = new("OBS_KEY_BACKSLASH_RT102", "<"),
        ["OemBackslash"] = new("OBS_KEY_BACKSLASH_RT102", "<"),
        ["OemPlus"] = new("OBS_KEY_PLUS", "+"),
        ["OemComma"] = new("OBS_KEY_COMMA", ","),
        ["OemMinus"] = new("OBS_KEY_MINUS", "-"),
        ["OemPeriod"] = new("OBS_KEY_PERIOD", "."),
        ["Middle"] = new("OBS_KEY_MOUSE3", "Mittlere Maustaste"),
        ["XButton1"] = new("OBS_KEY_MOUSE4", "Maustaste 4 (zurück)"),
        ["XButton2"] = new("OBS_KEY_MOUSE5", "Maustaste 5 (vor)"),
    };

    /// <summary>Taste zu einem WPF-Namen, null = geht nicht als Clip-Taste (z.B. nur Strg, Esc, Windows-Taste).</summary>
    public static ObsKey? FromWpf(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        if (Special.TryGetValue(name, out var key))
        {
            return key;
        }

        // F1 … F24
        if (name.Length is >= 2 and <= 3 && (name[0] is 'F' or 'f') && int.TryParse(name[1..], out var f) && f is >= 1 and <= 24)
        {
            return new($"OBS_KEY_F{f}", $"F{f}");
        }

        // Buchstaben A … Z
        if (name.Length == 1 && char.IsAsciiLetter(name[0]))
        {
            var c = char.ToUpperInvariant(name[0]);
            return new($"OBS_KEY_{c}", c.ToString());
        }

        // Ziffern oben (D0 … D9) und Ziffernblock (NumPad0 … NumPad9)
        if (name.Length == 2 && (name[0] is 'D' or 'd') && char.IsAsciiDigit(name[1]))
        {
            return new($"OBS_KEY_{name[1]}", name[1].ToString());
        }

        if (name.Length == 7 && name.StartsWith("NumPad", StringComparison.OrdinalIgnoreCase) && char.IsAsciiDigit(name[6]))
        {
            return new($"OBS_KEY_NUM{name[6]}", $"Num {name[6]}");
        }

        return null;
    }

    /// <summary>Anzeigename zu einem OBS-Namen (für gespeicherte Werte), sonst der OBS-Name ohne Vorsilbe.
    /// Clippy speichert lieber den echten Anzeigenamen mit (<see cref="ObsSetupOptions.HotkeyLabel"/>).</summary>
    public static string LabelOf(string obsName)
    {
        var known = Special.Values.FirstOrDefault(k => k.ObsName == obsName);
        if (known is not null)
        {
            return known.Label;
        }

        var raw = obsName.StartsWith("OBS_KEY_", StringComparison.Ordinal) ? obsName[8..] : obsName;
        return raw.StartsWith("NUM", StringComparison.Ordinal) && raw.Length == 4 ? $"Num {raw[3]}" : raw;
    }

    /// <summary>Ganze Tastenkombi zum Anzeigen, z.B. „Strg + Shift + F9“.</summary>
    public static string Describe(string label, bool ctrl, bool shift, bool alt) =>
        string.Join(" + ", new[] { ctrl ? "Strg" : null, shift ? "Shift" : null, alt ? "Alt" : null, label }.Where(p => p is not null));
}
