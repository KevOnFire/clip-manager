using System.IO;
using System.Runtime.InteropServices;
using ClipManager.Core;
using ClipManager.Core.Media;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace ClipManager.Audio;

/// <summary>
/// Nimmt vom Mikro auf (Sprachaufnahme im Editor). Schreibt alles unverändert als float in eine Zwischendatei, daraus macht
/// <see cref="VoiceFile.FromCapture"/> danach die fertige Aufnahme. Läuft schon vor dem Losreden, damit der Anfang nicht fehlt.
/// </summary>
internal sealed class VoiceRecorder : IDisposable
{
    private readonly Lock _lock = new();
    private readonly MMDevice _device;
    private readonly WasapiRecorder _capture;
    private readonly FileStream _file;
    private readonly float[] _latest = new float[VoiceSpectrum.Window];
    private int _latestAt;
    private long _frames;
    private bool _stopped;

    /// <param name="mic">Gerät von Windows, „default“ = Standard-Mikrofon.</param>
    public VoiceRecorder(string mic, string file)
    {
        Path = file;
        using var devices = new MMDeviceEnumerator();
        _device = Find(devices, mic);
        try
        {
            _capture = new WasapiRecorderBuilder().WithDevice(_device).WithSharedMode().WithEventSync().WithBufferLength(50).Build();
            var format = _capture.WaveFormat;
            if (format.BitsPerSample is not (16 or 32))
            {
                throw new NotSupportedException($"Mikro-Format {format}");
            }

            Rate = format.SampleRate;
            Channels = format.Channels;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            _file = File.Create(file);
            _capture.DataAvailable += (buffer, _, _, _) => Add(buffer, format.BitsPerSample);
            _capture.RecordingStopped += (_, e) =>
            {
                if (e.Exception is { } error)
                {
                    Log.Error("Mikro hat aufgehört", error);
                    Failed = true;
                }
            };
            _capture.StartRecording();
        }
        catch
        {
            _capture?.Dispose();
            _file?.Dispose();
            _device.Dispose();
            throw;
        }
    }

    public string Path { get; }

    public int Rate { get; }

    public int Channels { get; }

    /// <summary>Das Mikro ist mittendrin weggefallen (abgesteckt).</summary>
    public volatile bool Failed;

    /// <summary>So viel ist schon aufgenommen (Samples pro Kanal).</summary>
    public long Frames
    {
        get
        {
            lock (_lock)
            {
                return _frames;
            }
        }
    }

    private static MMDevice Find(MMDeviceEnumerator devices, string mic)
    {
        if (mic != "default")
        {
            try
            {
                var device = devices.GetDevice(mic);
                if (device.State == DeviceState.Active)
                {
                    return device;
                }

                device.Dispose();
            }
            catch (Exception ex) when (ex is COMException or ArgumentException)
            {
                Log.Info("Gemerktes Mikro gibt es nicht mehr, nehme das Standard-Mikrofon");
            }
        }

        // Wie bei der Aufnahme: das Standardgerät für Gespräche
        return devices.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
    }

    private void Add(ReadOnlySpan<byte> bytes, int bits)
    {
        float[]? converted = null;
        if (bits == 16)
        {
            var shorts = MemoryMarshal.Cast<byte, short>(bytes);
            converted = new float[shorts.Length];
            for (var i = 0; i < shorts.Length; i++)
            {
                converted[i] = shorts[i] / 32768f;
            }
        }

        var samples = converted ?? MemoryMarshal.Cast<byte, float>(bytes);
        lock (_lock)
        {
            if (_stopped || _frames > (VoiceFile.MaxSeconds + 30) * Rate)
            {
                return;
            }

            try
            {
                _file.Write(MemoryMarshal.AsBytes(samples));
            }
            catch (IOException ex)
            {
                Log.Error("Sprachaufnahme konnte nicht geschrieben werden", ex);
                Failed = true;
                return;
            }

            for (var i = 0; i + Channels <= samples.Length; i += Channels)
            {
                // Für die Anzeige den lautesten Kanal, manche Mikros füllen nur einen
                var loudest = 0f;
                for (var c = 0; c < Channels; c++)
                {
                    if (Math.Abs(samples[i + c]) > Math.Abs(loudest))
                    {
                        loudest = samples[i + c];
                    }
                }

                _latest[_latestAt] = loudest;
                _latestAt = (_latestAt + 1) % _latest.Length;
                _frames++;
            }
        }
    }

    /// <summary>Die letzten Samples für den Visualizer, älteste zuerst.</summary>
    public void CopyLatest(float[] target)
    {
        lock (_lock)
        {
            _latest.AsSpan(_latestAt).CopyTo(target);
            _latest.AsSpan(0, _latestAt).CopyTo(target.AsSpan(_latest.Length - _latestAt));
        }
    }

    /// <summary>Aufhören und Mikro freigeben. Danach ist die Zwischendatei vollständig. Nicht auf dem UI-Thread, wartet kurz.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
        }

        // Jeder Schritt für sich: ist die Platte voll, muss das Mikro trotzdem frei werden
        Try(_capture.StopRecording);
        Try(_capture.Dispose);
        Try(_device.Dispose);
        Try(_file.Dispose);
    }

    private static void Try(Action step)
    {
        try
        {
            step();
        }
        catch (Exception ex)
        {
            Log.Error("Sprachaufnahme beenden", ex);
        }
    }
}
