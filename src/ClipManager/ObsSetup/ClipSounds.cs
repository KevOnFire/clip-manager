using System.IO;
using ClipManager.Core;
using ClipManager.Core.Obs;
using NAudio.Wave;

namespace ClipManager.ObsSetup;

/// <summary>Ein Ton zur Auswahl (Pfad null = eigene Datei wählen).</summary>
internal sealed record ClipSoundChoice(string? Path, string Name)
{
    public override string ToString() => Name;
}

/// <summary>Töne für den Clip-Ton: die mitgelieferten aus obs\toene, eine eigene Datei, und Anhören.</summary>
internal static class ClipSounds
{
    private static WaveOut? _output;
    private static AudioFileReader? _reader;

    /// <summary>Mitgelieferte Töne (Name ohne Nummer davor), dazu die aktuelle eigene Datei, falls es eine ist.</summary>
    public static List<ClipSoundChoice> List(string? current)
    {
        var folder = System.IO.Path.Combine(ObsScripts.DefaultTarget, "toene");
        var list = new List<ClipSoundChoice>();
        if (Directory.Exists(folder))
        {
            foreach (var file in Directory.GetFiles(folder, "*.wav").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var name = System.IO.Path.GetFileNameWithoutExtension(file);
                var space = name.IndexOf(' ');
                if (space > 0 && name[..space].All(char.IsDigit))
                {
                    name = name[(space + 1)..];
                }

                list.Add(new ClipSoundChoice(file, name));
            }
        }

        if (!string.IsNullOrWhiteSpace(current) && !list.Any(c => SamePath(c.Path, current)))
        {
            list.Add(new ClipSoundChoice(current, Tr("Eigene: ", "Custom: ") + System.IO.Path.GetFileName(current)));
        }

        list.Add(new ClipSoundChoice(null, Tr("Eigene Datei wählen …", "Choose your own file …")));
        return list;
    }

    public static bool SamePath(string? a, string? b) =>
        a is not null && b is not null
        && string.Equals(a.Replace('/', '\\'), b.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Ton einmal abspielen (ein laufender wird gestoppt).</summary>
    public static void Play(string? path, double volume = 1)
    {
        Stop();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return;
        }

        try
        {
            _reader = new AudioFileReader(path) { Volume = (float)volume };
            _output = new WaveOut();
            _output.Init(_reader);
            _output.Play();
        }
        catch (Exception ex)
        {
            Log.Error("Clip-Ton abspielen", ex);
            Stop();
        }
    }

    public static void Stop()
    {
        _output?.Dispose();
        _reader?.Dispose();
        _output = null;
        _reader = null;
    }
}
