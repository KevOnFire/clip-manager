using System.IO;
using ClipManager.Core;
using ClipManager.Core.Editing;
using ClipManager.Editor;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace ClipManager.Audio;

/// <summary>
/// Für den Export mit VST-Plugins: rechnet den Ton genau wie die Vorschau (Plugins je Spur, Lautstärke, stumme und
/// leisere Stellen, gemischt, Plugins für alle Spuren) in eine WAV. FFmpeg schneidet und kodiert sie danach wie
/// eine normale Spur. Die Plugins sind eigene, frisch geladene Exemplare (die der Vorschau laufen weiter).
/// </summary>
public static class EffectRender
{
    /// <summary>
    /// Mischt [from, to) im Original in <paramref name="output"/> (32-Bit-Float, Stereo).
    /// Plugins auf dem UI-Thread laden, rechnen im Hintergrund, beenden wieder auf dem UI-Thread.
    /// </summary>
    public static async Task RenderAsync(
        EditTimeline timeline,
        IReadOnlyList<string> wavFiles,
        TimeSpan from,
        TimeSpan to,
        string output,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        var tracks = timeline.AudibleTracks.Where(t => t.Index < wavFiles.Count).Select(t => t.Index).ToList();
        var created = new List<EffectSlot>();
        try
        {
            EffectSlot[] Load(int track, string? rangeId = null)
            {
                var chain = new List<EffectSlot>();
                foreach (var effect in timeline.EffectsFor(track, rangeId).Where(e => e.Enabled))
                {
                    var plugin = VstHost.Instance.Create(effect, out var error)
                        ?? throw new InvalidOperationException(Tr($"Plugin „{effect.Name}“ ließ sich nicht laden: {error}",
                            $"Plugin “{effect.Name}” couldn't be loaded: {error}"));
                    var slot = new EffectSlot(effect.Id, effect.Name, plugin);
                    created.Add(slot);
                    chain.Add(slot);
                }

                return chain.ToArray();
            }

            var perTrack = tracks.ToDictionary(t => t, t => new TrackFx(
                Load(t),
                timeline.EffectRangesOf(t).Select(r => (new RangeChain(r.Id), Load(t, r.Id))).ToList()));
            IReadOnlyList<EffectSlot> master = Load(AudioEffect.AllTracks);
            await Task.Run(() => Render(timeline, wavFiles, tracks, perTrack, master, from, to, output, progress, ct), ct);
        }
        finally
        {
            foreach (var slot in created)
            {
                try
                {
                    slot.Plugin.Dispose();
                }
                catch (Exception ex)
                {
                    Log.Error($"VST-Plugin \"{slot.Name}\" ließ sich nach dem Export nicht beenden", ex);
                }
            }
        }
    }

    private static void Render(
        EditTimeline timeline,
        IReadOnlyList<string> wavFiles,
        IReadOnlyList<int> tracks,
        IReadOnlyDictionary<int, TrackFx> perTrack,
        IReadOnlyList<EffectSlot> master,
        TimeSpan from,
        TimeSpan to,
        string output,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        var format = WaveFormat.CreateIeeeFloatWaveFormat(VstHost.SampleRate, 2);
        var readers = new List<WaveFileReader>();
        TrackPlayer.SoundObjectsProvider? sounds = null;
        try
        {
            var mixer = new MixingSampleProvider(format) { ReadFully = true };
            foreach (var index in tracks)
            {
                var reader = new WaveFileReader(wavFiles[index]);
                readers.Add(reader);
                reader.CurrentTime = from < reader.TotalTime ? from : reader.TotalTime;
                // Gleiche Reihenfolge wie in der Vorschau: Stellen → Plugins → Lautstärke.
                var ranges = new TrackPlayer.TrackSampleProvider(reader.ToSampleProvider(), timeline, index, TrackPlayer.TrackStage.Ranges) { Position = from };
                var effects = new TrackEffects(ranges, timeline) { Position = from };
                effects.Set(perTrack[index]);
                var aligned = new LatencySkip(effects, effects.Latency);
                var track = new TrackPlayer.TrackSampleProvider(aligned, timeline, index, TrackPlayer.TrackStage.Level) { Position = from };
                mixer.AddMixerInput(track);
            }

            // Eigene Sounds (Objekte) mit in den Mix, wie in der Vorschau vor den Plugins für „Alle Spuren“. Sounds, die in
            // einer Zeitlupe normal weiterlaufen, mischt erst FFmpeg dazu (nach dem Tempo).
            sounds = new TrackPlayer.SoundObjectsProvider(timeline, format, () => timeline.Speeds) { Position = from };
            mixer.AddMixerInput(sounds);

            ISampleProvider mixed = new LatencySkip(new EffectChain(mixer) { Slots = master }, master.Sum(s => (long)s.Plugin.LatencySamples));
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            using var writer = new WaveFileWriter(output, format);
            var total = (long)Math.Round((to - from).TotalSeconds * format.SampleRate);
            var buffer = new float[VstHost.BlockSize * 4 * 2];
            long done = 0;
            while (done < total)
            {
                ct.ThrowIfCancellationRequested();
                var frames = (int)Math.Min(buffer.Length / 2, total - done);
                var span = buffer.AsSpan(0, frames * 2);
                var read = mixed.Read(span);
                if (read < span.Length)
                {
                    span[Math.Max(0, read)..].Clear();
                }

                writer.WriteSamples(buffer, 0, frames * 2);
                done += frames;
                progress?.Report((double)done / total);
            }
        }
        finally
        {
            foreach (var reader in readers)
            {
                reader.Dispose();
            }

            sounds?.Dispose();
        }
    }

    /// <summary>
    /// Wirft am Anfang so viele Bilder weg, wie die Plugins verzögern (damit der Ton zum Bild passt). Kommt hinter die
    /// Plugin-Kette; am Ende fehlt dafür ein Stück, das wird mit Stille aufgefüllt.
    /// </summary>
    private sealed class LatencySkip : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private long _skip;
        private float[]? _scratch;

        public LatencySkip(ISampleProvider source, long frames)
        {
            _source = source;
            _skip = Math.Max(0, frames);
        }

        public WaveFormat WaveFormat => _source.WaveFormat;

        public int Read(Span<float> buffer)
        {
            var channels = WaveFormat.Channels;
            while (_skip > 0)
            {
                _scratch ??= new float[VstHost.BlockSize * channels];
                var n = (int)Math.Min(_skip, VstHost.BlockSize);
                var got = _source.Read(_scratch.AsSpan(0, n * channels));
                if (got <= 0)
                {
                    _skip = 0;
                    break;
                }

                _skip -= got / channels;
            }

            return _source.Read(buffer);
        }
    }
}
