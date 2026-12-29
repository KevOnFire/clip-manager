using ClipManager.Core;
using ClipManager.Core.Media;
using NAudio.Wave;

namespace ClipManager.Audio;

/// <summary>Spielt eine Sprachaufnahme aus dem Speicher ab (zum Anhören, bevor sie im Clip ist).</summary>
internal sealed class VoicePlayer : IDisposable
{
    private readonly WaveOut _output;
    private readonly double _length;

    private VoicePlayer(float[] samples, float volume)
    {
        _length = samples.Length / (double)AudioTrackCache.SampleRate;
        _output = new WaveOut { BufferMilliseconds = 50, NumberOfBuffers = 3 };
        _output.Init(new Source(samples, volume));
        _output.Play();
    }

    /// <summary>Null, wenn es nicht geht (z.B. kein Audiogerät).</summary>
    public static VoicePlayer? TryPlay(float[] samples, float volume)
    {
        try
        {
            return new VoicePlayer(samples, volume);
        }
        catch (Exception ex)
        {
            Log.Error("Sprachaufnahme konnte nicht abgespielt werden", ex);
            return null;
        }
    }

    /// <summary>Was gerade aus dem Lautsprecher kommt (Sekunden).</summary>
    public double Position => _output.GetPosition() / (double)_output.OutputWaveFormat.AverageBytesPerSecond;

    public bool IsDone => Position >= _length;

    public void Dispose()
    {
        _output.Stop();
        _output.Dispose();
    }

    /// <summary>Danach kommt Stille, damit das Ende nicht abgehackt wird.</summary>
    private sealed class Source(float[] samples, float volume) : ISampleProvider
    {
        private int _at;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(AudioTrackCache.SampleRate, 2);

        public int Read(Span<float> buffer)
        {
            for (var i = 0; i + 1 < buffer.Length; i += 2)
            {
                buffer[i] = buffer[i + 1] = _at < samples.Length ? samples[_at++] * volume : 0;
            }

            return buffer.Length;
        }
    }
}
