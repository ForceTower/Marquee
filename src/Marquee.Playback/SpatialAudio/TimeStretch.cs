namespace Marquee.Playback.SpatialAudio;

/// <summary>
/// Plays an <see cref="AtmosStream"/> faster or slower without changing its pitch (WSOLA), for
/// playback speeds other than 1. The output is built from overlapping 40 ms segments of the input,
/// each taken from wherever within ±10 ms of its nominal place it best continues the previous one,
/// and crossfaded into it. The match is made on a mix of all elements and every element is cut at
/// the same place, so beds and objects stay in step with each other.
/// </summary>
internal sealed class TimeStretch
{
    private const int Segment = 1920;
    private const int Overlap = 480;
    private const int Search = 480;
    private const int Hop = Segment - Overlap;
    private const int Region = 2 * Search + Segment;

    private float[][] _region = [];
    private float[][] _out = [];
    private float[][] _tail = [];
    private readonly float[] _mono = new float[Region];
    private readonly float[] _tailMono = new float[Overlap];
    private int _outPos;
    private int _outLen;
    private bool _hasTail;
    private bool _started;
    private double _nominal;

    /// <summary>The next read starts afresh at the position it's given (after a jump or a change of speed).</summary>
    public void Reset() => _started = false;

    /// <summary>
    /// Fills <paramref name="frames"/> output samples per element, continuing from
    /// <paramref name="position"/> (absolute input sample) at <paramref name="ratio"/> input samples
    /// per output sample. The caller advances its position by frames × ratio, as the segments do.
    /// </summary>
    public void Read(AtmosStream stream, double position, int frames, double ratio, float[][] output, out bool underrun)
    {
        underrun = false;
        if (_region.Length != output.Length)
        {
            _region = output.Select(_ => new float[Region]).ToArray();
            _out = output.Select(_ => new float[Hop]).ToArray();
            _tail = output.Select(_ => new float[Overlap]).ToArray();
            _started = false;
        }

        if (!_started)
        {
            _nominal = position;
            _outPos = _outLen = 0;
            _hasTail = false;
            _started = true;
        }

        int written = 0;
        while (written < frames)
        {
            if (_outPos == _outLen)
            {
                underrun |= NextSegment(stream, ratio);
            }

            int count = Math.Min(frames - written, _outLen - _outPos);
            for (int e = 0; e < output.Length; e++)
            {
                Array.Copy(_out[e], _outPos, output[e], written, count);
            }

            _outPos += count;
            written += count;
        }
    }

    private bool NextSegment(AtmosStream stream, double ratio)
    {
        bool underrun = stream.Copy((long)Math.Round(_nominal) - Search, Region, _region);
        int at = _hasTail ? BestOffset() : Search;
        for (int e = 0; e < _region.Length; e++)
        {
            var source = _region[e];
            var target = _out[e];
            var tail = _tail[e];
            for (int k = 0; k < Overlap; k++)
            {
                float fade = _hasTail ? (k + 0.5f) / Overlap : 1;
                target[k] = tail[k] * (1 - fade) + source[at + k] * fade;
            }

            Array.Copy(source, at + Overlap, target, Overlap, Hop - Overlap);
            Array.Copy(source, at + Hop, tail, 0, Overlap);
        }

        _hasTail = true;
        _outPos = 0;
        _outLen = Hop;
        _nominal += Hop * ratio;
        return underrun;
    }

    /// <summary>Where in the region the next segment best continues the last one's tail (normalized cross-correlation).</summary>
    private int BestOffset()
    {
        Array.Clear(_mono);
        Array.Clear(_tailMono);
        for (int e = 0; e < _region.Length; e++)
        {
            var source = _region[e];
            var tail = _tail[e];
            for (int i = 0; i < 2 * Search + Overlap; i++)
            {
                _mono[i] += source[i];
            }

            for (int k = 0; k < Overlap; k++)
            {
                _tailMono[k] += tail[k];
            }
        }

        double energy = 0;
        for (int k = 0; k < Overlap; k++)
        {
            energy += _mono[k] * _mono[k];
        }

        int best = Search;
        double bestScore = double.NegativeInfinity;
        for (int d = 0; d <= 2 * Search; d++)
        {
            if (d > 0)
            {
                energy += _mono[d + Overlap - 1] * _mono[d + Overlap - 1] - _mono[d - 1] * _mono[d - 1];
            }

            double dot = 0;
            for (int k = 0; k < Overlap; k++)
            {
                dot += _tailMono[k] * _mono[d + k];
            }

            double score = dot / Math.Sqrt(Math.Max(energy, 1e-9));
            if (score > bestScore)
            {
                bestScore = score;
                best = d;
            }
        }

        // Silence, or nothing alike: the nominal place is as good as any.
        return bestScore > 0 ? best : Search;
    }
}
