using System.Runtime.InteropServices;
using System.Text;
using Yomi.Media;
using Vortice.MediaFoundation;

namespace Yomi.Core;

/// <summary>
/// Reads a recorded MP4 back through Media Foundation and reports timing of
/// every stream. Used to tell "choppy because of our timestamps" from "choppy
/// because the game ran slow", and to measure audio/video desync.
/// </summary>
public static class MediaInspector
{
    private const int EofFlag = 0x2;
    private const int AnyStream = -2;

    private sealed class StreamStats
    {
        public int Index;
        public Guid Major;
        public Guid Subtype;
        public List<long> Times = new();
        public List<long> Durations = new();

        public long First => Times.Count > 0 ? Times[0] : 0;
        public long Last => Times.Count > 0 ? Times[^1] : 0;
        public long End => Last + (Durations.Count > 0 ? Durations[^1] : 0);
    }

    public static int Run(string file, string logPath)
    {
        File.WriteAllText(logPath, Inspect(file));
        return 0;
    }

    /// <summary>Returns a human-readable timing report for the file.</summary>
    public static string Inspect(string file)
    {
        var sb = new StringBuilder();
        MfWriter.Startup();
        try
        {
            using var reader = MediaFactory.MFCreateSourceReaderFromURL(file, null);
            reader.SetStreamSelection(-2, false); // MF_SOURCE_READER_ALL_STREAMS

            var streams = new Dictionary<int, StreamStats>();
            for (var i = 0; i < 16; i++)
            {
                try
                {
                    using var native = reader.GetNativeMediaType(i, 0);
                    var stats = new StreamStats
                    {
                        Index = i,
                        Major = native.MajorType,
                        Subtype = native.Get<Guid>(MediaTypeAttributeKeys.Subtype),
                    };
                    var isVideo = stats.Major == MediaTypeGuids.Video;
                    var isAudio = stats.Major == MediaTypeGuids.Audio;
                    if (!isVideo && !isAudio) continue;
                    streams[i] = stats;
                    reader.SetStreamSelection(i, true);
                }
                catch
                {
                    break;
                }
            }

            sb.AppendLine($"file: {file}");
            foreach (var s in streams.Values)
                sb.AppendLine($"stream {s.Index}: {(s.Major == MediaTypeGuids.Video ? "video" : "audio")} {s.Subtype}");

            var ended = new HashSet<int>();
            for (var i = 0; i < 500_000; i++)
            {
                reader.ReadSample(AnyStream, 0, out var index, out var flags, out var time, out var sample);
                using (sample)
                {
                    if (index < 0) break;
                    if ((flags & EofFlag) != 0)
                    {
                        // One stream ended - keep reading the others.
                        ended.Add(index);
                        if (ended.Count >= streams.Count) break;
                        continue;
                    }
                    if (sample is null || !streams.TryGetValue(index, out var stats)) continue;
                    stats.Times.Add(time);
                    stats.Durations.Add(sample.SampleDuration);
                }
            }

            foreach (var s in streams.Values)
            {
                var kind = s.Major == MediaTypeGuids.Video ? "video" : "audio";
                sb.AppendLine($"{kind}: samples={s.Times.Count} first={Ms(s.First)}ms end={Ms(s.End)}ms");
                if (s.Times.Count > 1)
                {
                    var gaps = 0;
                    long maxGap = 0;
                    for (var i = 1; i < s.Times.Count; i++)
                    {
                        var d = s.Times[i] - s.Times[i - 1];
                        if (d > 2_500_000) gaps++; // > 250 ms hole
                        maxGap = Math.Max(maxGap, d);
                    }
                    sb.AppendLine($"  gaps>250ms={gaps} maxDelta={Ms(maxGap)}ms");
                }
            }

            var video = streams.Values.FirstOrDefault(s => s.Major == MediaTypeGuids.Video && s.Times.Count > 0);
            var audio = streams.Values.FirstOrDefault(s => s.Major == MediaTypeGuids.Audio && s.Times.Count > 0);
            if (video is not null && audio is not null)
            {
                sb.AppendLine($"A/V offset at start: {Ms(audio.First - video.First)}ms (positive = audio late)");
                sb.AppendLine($"A/V offset at end:   {Ms(audio.End - video.End)}ms");
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine("inspect failed: " + ex);
        }
        finally
        {
            try { MfWriter.Shutdown(); } catch { }
        }
        return sb.ToString();
    }

    private static double Ms(long value) => value / 10_000.0;
}

