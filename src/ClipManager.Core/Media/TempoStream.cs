using SoundTouch;

namespace ClipManager.Core.Media;

/// <summary>
/// Spielt Ton mit wechselndem Tempo ab, ohne die Tonhöhe zu ändern (SoundTouch, wie atempo im Export).
/// Liest Samples aus einer Quelle (Zeit im Original) und fragt für jedes kleine Stück das Tempo ab.
/// Merkt sich, welche Stelle im Original zu welchem ausgegebenen Sample gehört (für die Abspielposition).
/// Ohne Tempo-Änderung (Tempo überall 1) wird der Ton unverändert durchgereicht.
/// </summary>
public sealed class TempoStream
{
    /// <summary>So viele Samples pro Kanal werden auf einmal mit einem Tempo verarbeitet (~20 ms).</summary>
    public const int BlockFrames = 1024;

    private readonly Func<float[], int, int, int> _readSource;
    private readonly Func<double, double> _speedAt;
    private readonly int _channels;
    private readonly double _rate;
    private readonly SoundTouchProcessor _processor;
    private readonly float[] _block;
    private readonly List<(long OutFrame, double Source, double Speed)> _marks = new();
    private long _sourceFrames;
    private long _outFrames;
    private double _start;
    private bool _stretching;

    // Stelle im Original, die das nächste ausgegebene Sample zeigt. Läuft nur vorwärts: pro Sample um
    // Tempo/Samplerate weiter (früher aus dem Füllstand des Streckers geschätzt, das sprang hin und her).
    private double _outSource;
    private bool _flushed;

    /// <param name="readSource">Liest Samples (verschachtelt) aus der Quelle: (Puffer, Versatz, Anzahl) → gelesen.</param>
    /// <param name="speedAt">Tempo bei einer Stelle im Original (Sekunden), 1 = normal.</param>
    public TempoStream(Func<float[], int, int, int> readSource, Func<double, double> speedAt, int sampleRate, int channels)
    {
        _readSource = readSource;
        _speedAt = speedAt;
        _channels = channels;
        _rate = sampleRate;
        _processor = new SoundTouchProcessor { SampleRate = sampleRate, Channels = channels };
        _block = new float[BlockFrames * channels];
    }

    /// <summary>Neu anfangen bei einer Stelle im Original (nach einem Sprung).</summary>
    public void Reset(double sourceSeconds)
    {
        _processor.Clear();
        _start = sourceSeconds;
        _sourceFrames = 0;
        _outFrames = 0;
        _stretching = false;
        _flushed = false;
        _outSource = sourceSeconds;
        lock (_marks)
        {
            _marks.Clear();
            _marks.Add((0, sourceSeconds, 1));
        }
    }

    /// <summary>Stelle im Original, die das ausgegebene Sample Nummer <paramref name="outFrame"/> (seit Reset) zeigt.</summary>
    public double SourceAt(long outFrame)
    {
        lock (_marks)
        {
            if (_marks.Count == 0)
            {
                return _start + outFrame / _rate;
            }

            var mark = _marks[0];
            var drop = 0;
            double? next = null;
            for (var i = 0; i < _marks.Count; i++)
            {
                if (_marks[i].OutFrame > outFrame)
                {
                    next = _marks[i].Source;
                    break;
                }

                mark = _marks[i];
                drop = i;
            }

            // Alte Marken braucht keiner mehr (die Position läuft nur vorwärts).
            if (drop > 64)
            {
                _marks.RemoveRange(0, drop - 1);
            }

            // Nie über die nächste Marke hinaus: so läuft die Position gleichmäßig vorwärts, ohne Rücksprünge.
            var at = mark.Source + (outFrame - mark.OutFrame) / _rate * mark.Speed;
            return next is { } limit ? Math.Min(at, limit) : at;
        }
    }

    /// <summary>
    /// Stelle im Original, die das nächste gelesene Sample zeigt. Für Ton, der erst hinter dem Strecker dazukommt
    /// (Sounds, die ihr Tempo behalten).
    /// </summary>
    public double NextSource => _outSource;

    private double SourceSeconds => _start + _sourceFrames / _rate;

    /// <summary>Liest <paramref name="count"/> Samples (verschachtelt). Am Ende der Quelle weniger.</summary>
    public int Read(float[] buffer, int offset, int count)
    {
        var frames = count / _channels;
        var written = 0;
        while (written < frames)
        {
            var speed = _speedAt(SourceSeconds);
            if (!_stretching && Math.Abs(speed - 1) < 0.0001)
            {
                // Normales Tempo: direkt durchreichen, aber nur bis kurz vor einer möglichen Änderung.
                var n = FramesAtSpeed(Math.Min(frames - written, BlockFrames), 1, 1.0001);
                var read = _readSource(buffer, offset + written * _channels, n * _channels) / _channels;
                if (read <= 0)
                {
                    break;
                }

                // Ohne Strecker gibt es keine Verzögerung: Ausgabe = gerade gelesene Stelle.
                _outSource = SourceSeconds;
                Mark(_outFrames, _outSource, 1);
                _sourceFrames += read;
                _outSource = SourceSeconds;
                _outFrames += read;
                written += read;
                continue;
            }

            if (_processor.AvailableSamples > 0)
            {
                var span = new Span<float>(buffer, offset + written * _channels, (frames - written) * _channels);
                // Kleine Stücke, damit die Stelle am Ende eines Zeitraffers nicht mit dessen Tempo darüber hinausläuft.
                var got = _processor.ReceiveSamples(span, Math.Min(frames - written, 128));
                if (got > 0)
                {
                    // Pro ausgegebenem Sample rückt die Stelle im Original um das Tempo an dieser Stelle weiter,
                    // aber nie über das hinaus, was schon gelesen wurde.
                    var current = Math.Clamp(_speedAt(_outSource), 0.01, 100);
                    Mark(_outFrames, _outSource, current);
                    _outSource = Math.Min(_outSource + got * current / _rate, SourceSeconds);
                    _outFrames += got;
                    written += got;
                    continue;
                }
            }

            if (Math.Abs(speed - 1) < 0.0001 && _processor.UnprocessedSampleCount == 0 && _processor.AvailableSamples == 0)
            {
                _stretching = false;
                continue;
            }

            // Nächstes Stück mit seinem Tempo in den Strecker.
            var blockFrames = FramesAtSpeed(BlockFrames, speed, 1.5);
            var readBlock = _readSource(_block, 0, blockFrames * _channels) / _channels;
            if (readBlock <= 0)
            {
                // Quelle zu Ende: einmal den Rest aus dem Strecker holen, danach ist Schluss.
                if (_flushed)
                {
                    break;
                }

                _flushed = true;
                _processor.Flush();
                continue;
            }

            _stretching = Math.Abs(speed - 1) >= 0.0001 || _processor.UnprocessedSampleCount > 0 || _processor.AvailableSamples > 0;
            if (Math.Abs(_processor.Tempo - speed) > 0.0001)
            {
                _processor.Tempo = speed;
            }
            _processor.PutSamples(new ReadOnlySpan<float>(_block, 0, readBlock * _channels), readBlock);
            _sourceFrames += readBlock;
        }

        return written * _channels;
    }

    /// <summary>
    /// Wie viele Samples ab hier mit diesem Tempo gehen: kürzer, wenn sich das Tempo vorher um mehr als
    /// <paramref name="ratio"/> ändert. Sonst liefe z.B. der Anfang einer 0,1×-Zeitlupe noch normal schnell durch.
    /// </summary>
    private int FramesAtSpeed(int frames, double speed, double ratio)
    {
        while (frames > 16)
        {
            var next = _speedAt(SourceSeconds + (frames - 1) / _rate);
            if (Math.Max(next, speed) / Math.Min(next, speed) < ratio)
            {
                break;
            }

            frames /= 2;
        }

        return frames;
    }

    private void Mark(long outFrame, double source, double speed)
    {
        lock (_marks)
        {
            if (_marks.Count > 0)
            {
                var last = _marks[^1];
                var expected = last.Source + (outFrame - last.OutFrame) / _rate * last.Speed;
                if (Math.Abs(last.Speed - speed) < 0.0001 && Math.Abs(expected - source) < 0.002)
                {
                    return;
                }
            }

            _marks.Add((outFrame, source, speed));
        }
    }
}
