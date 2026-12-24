namespace Yomi.Media;

/// <summary>One encoded video packet kept in the replay ring.</summary>
public sealed record VideoPacket(long Time, long Duration, bool Keyframe, byte[] Data);

/// <summary>One PCM chunk kept in the replay ring.</summary>
public sealed record AudioChunk(long Time, long Duration, byte[] Pcm);

/// <summary>Annex-B NAL unit scanning helpers.</summary>
public static class NalScan
{
    private static bool Contains(ReadOnlySpan<byte> data, int nalType, bool hevc)
    {
        for (var i = 0; i + 4 < data.Length; i++)
        {
            int header;
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1) header = i + 3;
            else if (i + 5 < data.Length && data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 0 && data[i + 3] == 1) header = i + 4;
            else continue;
            var type = hevc ? (data[header] >> 1) & 0x3F : data[header] & 0x1F;
            if (type == nalType) return true;
        }
        return false;
    }

    public static bool H264Contains(ReadOnlySpan<byte> data, int nalType) => Contains(data, nalType, hevc: false);
    public static bool HevcContains(ReadOnlySpan<byte> data, int nalType) => Contains(data, nalType, hevc: true);
}


/// <summary>
/// Bounded ring of encoded packets for instant replay ("save the last N seconds").
/// Packets are trimmed by duration and by total bytes; a snapshot always starts
/// at a keyframe so the saved clip is decodable from its first frame.
/// </summary>
public sealed class PacketRing
{
    private readonly object _gate = new();
    private readonly Queue<VideoPacket> _video = new();
    private readonly Queue<AudioChunk> _audio = new();
    private readonly long _maxDuration;
    private readonly long _maxBytes;
    private long _videoBytes;
    private long _lastVideoTime = long.MinValue;
    private long _lastAudioTime = long.MinValue;

    public PacketRing(int seconds, int maxBytes)
    {
        _maxDuration = Math.Max(1, seconds) * 10_000_000L;
        _maxBytes = Math.Max(64 * 1024 * 1024, maxBytes);
    }

    public int Count
    {
        get { lock (_gate) return _video.Count; }
    }

    public void AddVideo(VideoPacket packet)
    {
        lock (_gate)
        {
            _video.Enqueue(packet);
            _videoBytes += packet.Data.Length;
            _lastVideoTime = packet.Time;

            // Keep a few extra seconds so a keyframe at or before the target
            // window always exists (the saved clip is never shorter than N).
            while (_video.Count > 0 &&
                   (_video.Peek().Time < _lastVideoTime - _maxDuration - 30_000_000L || _videoBytes > _maxBytes))
            {
                var removed = _video.Dequeue();
                _videoBytes -= removed.Data.Length;
            }
        }
    }

    public void AddAudio(AudioChunk chunk)
    {
        lock (_gate)
        {
            _audio.Enqueue(chunk);
            _lastAudioTime = chunk.Time;
            var audioWindow = _maxDuration + 2_000_000; // keep a bit extra for alignment
            while (_audio.Count > 0 && _audio.Peek().Time < _lastAudioTime - audioWindow)
                _audio.Dequeue();
        }
    }

    /// <summary>
    /// Copies the tail of the buffer as a clip starting at a keyframe.
    /// Returns null when no keyframe is buffered yet.
    /// </summary>
    public (List<VideoPacket> Video, List<AudioChunk> Audio, long Start)? Snapshot()
    {
        lock (_gate)
        {
            if (_video.Count == 0) return null;
            var packets = _video.ToArray();
            var target = _lastVideoTime - _maxDuration;

            // Start at the last keyframe at or before the target time, so the
            // clip is at least the requested duration; fall back to the first.
            var startIndex = -1;
            for (var i = 0; i < packets.Length; i++)
            {
                if (packets[i].Keyframe && packets[i].Time <= target) startIndex = i;
                if (packets[i].Time > target) break;
            }
            if (startIndex < 0)
            {
                for (var i = 0; i < packets.Length; i++)
                {
                    if (packets[i].Keyframe)
                    {
                        startIndex = i;
                        break;
                    }
                }
            }
            if (startIndex < 0) return null;

            var start = packets[startIndex].Time;
            var video = new List<VideoPacket>(packets.Length - startIndex);
            for (var i = startIndex; i < packets.Length; i++) video.Add(packets[i]);
            var audio = _audio.Where(a => a.Time >= start).ToList();
            return (video, audio, start);
        }
    }
}

