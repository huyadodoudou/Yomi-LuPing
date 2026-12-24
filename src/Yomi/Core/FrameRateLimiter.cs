namespace Yomi.Core;

/// <summary>
/// Decides whether a captured frame should be kept for a target frame rate.
///
/// Simple "drop if the last frame was less than 1/fps ago" logic halves the
/// frame rate on jittery sources (a 60 Hz stream hovering around exactly
/// 16.67 ms loses every second frame). Instead this accumulates elapsed time
/// into a debt and spends one interval per accepted frame, so a 60 Hz source
/// at target 60 passes everything and a 144 Hz source is capped smoothly.
/// </summary>
public sealed class FrameRateLimiter
{
    private readonly long _interval;
    private long _lastTime = long.MinValue;
    private long _debt;

    public FrameRateLimiter(int fps)
    {
        _interval = 10_000_000L / Math.Clamp(fps, 1, 240);
    }

    /// <summary>Call once per captured frame with a 100-ns timestamp.</summary>
    public bool ShouldAccept(long time)
    {
        var elapsed = _lastTime == long.MinValue ? _interval : time - _lastTime;
        _lastTime = time;
        _debt += Math.Max(0, elapsed);
        if (_debt < _interval) return false;
        // Keep the leftover debt (that is what caps high-refresh sources), but
        // never keep more than one interval: a long stall must not produce a
        // burst of catch-up frames with near-identical timestamps.
        _debt = Math.Min(_debt - _interval, _interval - 1);
        return true;
    }
}

