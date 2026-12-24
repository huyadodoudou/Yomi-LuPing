namespace Yomi.Core;

/// <summary>
/// Quantizes video sample timing onto a fixed output-frame grid.
///
/// Capture arrival times are bursty (the compositor delivers frames in clumps),
/// and using raw deltas as sample durations makes playback visibly choppy even
/// when no frame is lost. Each frame here gets a duration that is a whole number
/// of output-frame intervals, and the grid tracks real time with at most half an
/// interval of error - the standard VFR-to-CFR conversion.
/// </summary>
public sealed class FrameGrid
{
    private readonly long _interval;
    private long _next;

    public FrameGrid(int fps)
    {
        _interval = 10_000_000L / Math.Clamp(fps, 1, 240);
    }

    public long Interval => _interval;

    /// <summary>Grid time of the next frame to be delivered.</summary>
    public long NextTime => _next;

    /// <summary>Returns the grid time and duration for the frame held until <paramref name="now"/>.</summary>
    public (long Time, long Duration) Advance(long now)
    {
        var n = Math.Max(1, (long)Math.Round((now - _next) / (double)_interval));
        var duration = n * _interval;
        var time = _next;
        _next += duration;
        return (time, duration);
    }
}

