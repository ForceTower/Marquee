using System.Diagnostics;
using System.Globalization;

namespace Marquee.Playback.Mpv;

/// <summary>
/// mpv's clock, for audio Marquee plays itself (through Spatial Sound) alongside mpv's video. mpv
/// plays the same track to its null audio output and times the video against it as usual, so
/// <c>audio-pts</c>, the sample that silent output is playing now, is where the audio should be.
/// It's smooth (within about a millisecond of a straight line), stops while paused or buffering,
/// and covers seeks, speed changes and display-resample's corrections.
///
/// Polled on a thread of its own, so the audio output never waits on mpv's core; <see cref="Now"/>
/// extrapolates between polls.
/// </summary>
internal sealed class MpvClock : IDisposable
{
    private const int PollMs = 15;

    private readonly MpvPlayer _mpv;
    private readonly Thread _thread;
    private readonly object _lock = new();
    private volatile bool _stop;
    private long _ticks;
    private long _stamp;
    private bool _playing;
    private double _rate = 1;
    private int _generation;

    /// <summary>Jumps in mpv's audio clock, and stops mpv made by itself (buffering), for the log.</summary>
    public event Action<string>? Trace;

    public MpvClock(MpvPlayer mpv)
    {
        _mpv = mpv;
        _thread = new Thread(Poll) { IsBackground = true, Name = "mpv clock" };
        _thread.Start();
    }

    public VideoClock Now()
    {
        lock (_lock)
        {
            long ticks = _playing ? _ticks + (long)(Stopwatch.GetElapsedTime(_stamp).Ticks * _rate) : _ticks;
            return new VideoClock(ticks, _playing, _rate);
        }
    }

    /// <summary>
    /// mpv has just been paused for a seek: stop the clock now rather than at the next poll, and
    /// drop a poll that read mpv before the pause.
    /// </summary>
    public void Stop()
    {
        lock (_lock)
        {
            _generation++;
            _playing = false;
        }
    }

    private void Poll()
    {
        while (!_stop)
        {
            Sample();
            Thread.Sleep(PollMs);
        }
    }

    private void Sample()
    {
        int generation;
        lock (_lock)
        {
            generation = _generation;
        }

        // core-idle: paused, buffering, seeking or restarting.
        bool idle = _mpv.GetProperty("core-idle") != "no";
        double rate = (Number("speed") ?? 1) * (Number("audio-speed-correction") ?? 1);
        long before = Stopwatch.GetTimestamp();
        double? seconds = Number("audio-pts");
        long after = Stopwatch.GetTimestamp();
        string? note = null;
        lock (_lock)
        {
            if (generation != _generation)
            {
                return;
            }

            long stamp = before + (after - before) / 2;
            if (_playing && seconds is double now)
            {
                double expected = (_ticks + Stopwatch.GetElapsedTime(_stamp, stamp).Ticks * _rate) / TimeSpan.TicksPerSecond;
                double jump = (now - expected) * 1000;
                if (Math.Abs(jump) > 20)
                {
                    note = $"audio-pts jumped {jump:+0;-0} ms at {TimeSpan.FromSeconds(now):hh\\:mm\\:ss\\.fff} ({Stopwatch.GetElapsedTime(_stamp, stamp).TotalMilliseconds:0} ms since the last poll, call took {Stopwatch.GetElapsedTime(before, after).TotalMilliseconds:0.0} ms)";
                }
            }

            if (_playing && (idle || seconds is null))
            {
                note = $"mpv went idle ({(seconds is null ? "no audio-pts" : "core idle")})";
            }

            _rate = rate > 0 ? rate : 1;
            if (seconds is double s)
            {
                _ticks = (long)(s * TimeSpan.TicksPerSecond);
                _stamp = stamp;
                _playing = !idle;
            }
            else
            {
                _playing = false;
            }
        }

        if (note is not null && note.StartsWith("mpv went idle", StringComparison.Ordinal))
        {
            // A pause is the user's; only a stop mpv made by itself is worth a line.
            note = _mpv.GetProperty("pause") == "yes"
                ? null
                : $"{note}: paused-for-cache {_mpv.GetProperty("paused-for-cache")}, seeking {_mpv.GetProperty("seeking")}";
        }

        if (note is not null)
        {
            Trace?.Invoke(note);
        }
    }

    private double? Number(string property) =>
        double.TryParse(_mpv.GetProperty(property), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : null;

    /// <summary>Stops polling. Call before the <see cref="MpvPlayer"/> is disposed.</summary>
    public void Dispose()
    {
        _stop = true;
        _thread.Join(TimeSpan.FromSeconds(1));
    }
}
