using System.Text;

namespace ClipManager.Core.Obs;

/// <summary>
/// Einfache INI-Datei wie OBS sie schreibt (basic.ini, user.ini, global.ini). Behält Reihenfolge,
/// Kommentare und alle unbekannten Einträge, damit nichts von OBS verloren geht.
/// </summary>
public sealed class IniFile
{
    private sealed class Section
    {
        public required string Name { get; init; }
        public List<string> Lines { get; } = new();
    }

    // Zeilen vor der ersten [Sektion] (meist leer).
    private readonly List<string> _head = new();
    private readonly List<Section> _sections = new();

    public static IniFile Parse(string? text)
    {
        var ini = new IniFile();
        if (string.IsNullOrEmpty(text))
        {
            return ini;
        }

        if (text[0] == '﻿')
        {
            text = text[1..];
        }

        Section? current = null;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var trimmed = raw.Trim();
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                current = new Section { Name = trimmed[1..^1] };
                ini._sections.Add(current);
            }
            else if (current is null)
            {
                ini._head.Add(raw);
            }
            else
            {
                current.Lines.Add(raw);
            }
        }

        // Leere Zeilen am Ende jeder Sektion weg, beim Speichern kommt genau eine dazwischen.
        foreach (var section in ini._sections)
        {
            while (section.Lines.Count > 0 && section.Lines[^1].Trim().Length == 0)
            {
                section.Lines.RemoveAt(section.Lines.Count - 1);
            }
        }

        while (ini._head.Count > 0 && ini._head[^1].Trim().Length == 0)
        {
            ini._head.RemoveAt(ini._head.Count - 1);
        }

        return ini;
    }

    public static IniFile Load(string path) =>
        File.Exists(path) ? Parse(File.ReadAllText(path, Encoding.UTF8)) : new IniFile();

    public string? Get(string section, string key)
    {
        var s = Find(section);
        if (s is null)
        {
            return null;
        }

        foreach (var line in s.Lines)
        {
            if (KeyOf(line) is { } k && string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
            {
                var eq = line.IndexOf('=');
                return line[(eq + 1)..];
            }
        }

        return null;
    }

    public void Set(string section, string key, string value)
    {
        var s = Find(section);
        if (s is null)
        {
            s = new Section { Name = section };
            _sections.Add(s);
        }

        var entry = $"{key}={value}";
        for (var i = 0; i < s.Lines.Count; i++)
        {
            if (KeyOf(s.Lines[i]) is { } k && string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
            {
                s.Lines[i] = entry;
                return;
            }
        }

        s.Lines.Add(entry);
    }

    public void Set(string section, string key, bool value) => Set(section, key, value ? "true" : "false");

    public void Set(string section, string key, long value) => Set(section, key, value.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public override string ToString()
    {
        var sb = new StringBuilder();
        foreach (var line in _head)
        {
            sb.Append(line).Append("\r\n");
        }

        if (_head.Count > 0)
        {
            sb.Append("\r\n");
        }

        for (var i = 0; i < _sections.Count; i++)
        {
            if (i > 0)
            {
                sb.Append("\r\n");
            }

            sb.Append('[').Append(_sections[i].Name).Append("]\r\n");
            foreach (var line in _sections[i].Lines)
            {
                sb.Append(line).Append("\r\n");
            }
        }

        return sb.ToString();
    }

    /// <summary>Speichert als UTF-8 mit BOM (wie OBS) über eine Zwischendatei.</summary>
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".clippy-tmp";
        File.WriteAllText(tmp, ToString(), new UTF8Encoding(true));
        File.Move(tmp, path, true);
    }

    private Section? Find(string name) =>
        _sections.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    private static string? KeyOf(string line)
    {
        var eq = line.IndexOf('=');
        if (eq <= 0)
        {
            return null;
        }

        var key = line[..eq].Trim();
        return key.Length == 0 || key.StartsWith(';') || key.StartsWith('#') ? null : key;
    }
}
