using System.Runtime.InteropServices;
using Yomi.Graphics;
using Yomi.Media;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;

namespace Yomi.Core;

public sealed class CodecSupport
{
    public bool NvencAvailable;
    public List<NvencCodec> Encodable = new();
    public HashSet<NvencCodec> Muxable = new();
    public HashSet<NvencCodec> Decodable = new();

    /// <summary>Most efficient codec that can be encoded, muxed and played back here.</summary>
    public NvencCodec Best
    {
        get
        {
            foreach (var codec in new[] { NvencCodec.Av1, NvencCodec.Hevc, NvencCodec.H264 })
                if (Encodable.Contains(codec) && Muxable.Contains(codec) && Decodable.Contains(codec))
                    return codec;
            return NvencCodec.H264;
        }
    }

    public override string ToString() =>
        $"nvenc={NvencAvailable} encodable=[{string.Join(",", Encodable)}] " +
        $"muxable=[{string.Join(",", Muxable)}] decodable=[{string.Join(",", Decodable)}] best={Best}";
}

/// <summary>
/// Detects which codecs this machine can actually use: NVENC for encoding,
/// the MP4 muxer for writing, and Media Foundation decoders for playback.
/// Everything is probe-gated so unsupported codecs are never offered.
/// </summary>
public static class CodecProbe
{
    public static CodecSupport? Cached { get; private set; }

    public static void RunInBackground(Action<CodecSupport>? completed = null)
    {
        Task.Run(() =>
        {
            try
            {
                var support = Probe();
                Cached = support;
                Logger.Info("Codec probe: " + support);
                completed?.Invoke(support);
            }
            catch (Exception ex)
            {
                Logger.Warn("Codec probe failed: " + ex.Message);
            }
        });
    }

    public static CodecSupport Probe()
    {
        var support = new CodecSupport();
        foreach (var codec in new[] { NvencCodec.H264, NvencCodec.Hevc, NvencCodec.Av1 })
            if (HasDecoder(codec.ToMp4Subtype()))
                support.Decodable.Add(codec);

        try
        {
            using var d3d = D3DContext.Create();
            support.Encodable = NvencEncoder.GetSupportedCodecs(d3d);
            support.NvencAvailable = support.Encodable.Count > 0;
            // A codec counts as usable only if a real frame survives the whole
            // encode -> mux path; type negotiation alone has proven insufficient.
            foreach (var codec in support.Encodable)
                if (TryEncodeMux(d3d, codec))
                    support.Muxable.Add(codec);
        }
        catch (Exception ex)
        {
            Logger.Warn("NVENC probe failed: " + ex.Message);
        }
        return support;
    }

    /// <summary>End-to-end probe: encode a few frames and mux them into MP4.</summary>
    public static bool TryEncodeMux(D3DContext d3d, NvencCodec codec)
    {
        const int width = 1280, height = 720, fps = 60, bitrate = 8_000_000;
        var file = Path.Combine(Path.GetTempPath(), $"yomi-probe-{Guid.NewGuid():N}.mp4");
        NvencEncoder? encoder = null;
        MfWriter? writer = null;
        try
        {
            encoder = NvencEncoder.TryCreate(d3d, width, height, fps, bitrate, codec, out var actual);
            if (encoder is null) return false;

            writer = new MfWriter(file, null, width, height, fps, bitrate, withAudio: false,
                encodedVideoType: MediaTypes.EncodedVideo(actual.ToMp4Subtype(), width, height, fps, bitrate,
                    encoder.SequenceHeader));
            var mux = writer;
            encoder.OutputSample += s => mux.WriteVideo(s);

            using var conv = new Nv12Converter(d3d.Device, d3d.Context);
            conv.EnsureSize(width, height);
            var pixels = new uint[width * height];
            for (var i = 0; i < pixels.Length; i++)
                pixels[i] = 0xFF000000u | ((uint)(i % width) << 16) | (uint)(i / width);
            using var source = d3d.Device.CreateTexture2D<uint>(pixels, Vortice.DXGI.Format.B8G8R8A8_UNorm,
                width, height, 1, 1, BindFlags.ShaderResource, ResourceOptionFlags.None,
                ResourceUsage.Default, CpuAccessFlags.None);
            conv.Convert(source);
            for (var i = 0; i < 3; i++)
                encoder.Encode(conv.Nv12, i * 10_000_000L / fps, 10_000_000L / fps);

            writer.Finish();
            writer.Dispose();
            writer = null;
            return new FileInfo(file).Length > 500;
        }
        catch (Exception ex)
        {
            Logger.Info($"Probe {codec} encode+mux failed: {ex.Message}");
            return false;
        }
        finally
        {
            try { writer?.Abort(); } catch { }
            try { writer?.Dispose(); } catch { }
            try { encoder?.Dispose(); } catch { }
            try { File.Delete(file); } catch { }
        }
    }

    /// <summary>Resolves the configured codec preference against the probe result.</summary>
    public static NvencCodec EffectiveCodec(string? configCodec)
    {
        var support = Cached;
        if (support is null || !support.NvencAvailable) return NvencCodec.H264;

        var requested = configCodec?.Trim().ToLowerInvariant() switch
        {
            "hevc" => NvencCodec.Hevc,
            "av1" => NvencCodec.Av1,
            "h264" => NvencCodec.H264,
            _ => (NvencCodec?)null, // auto
        };
        if (requested is null) return support.Best;

        var codec = requested.Value;
        return support.Encodable.Contains(codec) && support.Muxable.Contains(codec) ? codec : NvencCodec.H264;
    }

    /// <summary>Checks whether the MP4 muxer accepts this codec's stream type.</summary>
    public static bool CanMux(NvencCodec codec)
    {
        var file = Path.Combine(Path.GetTempPath(), $"yomi-probe-{Guid.NewGuid():N}.mp4");
        try
        {
            using var writer = new MfWriter(file, null, 1920, 1080, 60, 20_000_000, withAudio: false,
                encodedVideoType: MediaTypes.EncodedVideo(codec.ToMp4Subtype(), 1920, 1080, 60, 20_000_000));
            writer.Abort();
            return true;
        }
        catch (Exception ex)
        {
            Logger.Info($"MP4 muxer does not accept {codec}: {ex.Message}");
            return false;
        }
        finally
        {
            try { File.Delete(file); } catch { }
        }
    }

    private static bool HasDecoder(Guid encodedSubtype)
    {
        var inType = new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Video, GuidSubtype = encodedSubtype };
        var outType = new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Video, GuidSubtype = VideoFormatGuids.NV12 };
        MediaFactory.MFTEnumEx(TransformCategoryGuids.VideoDecoder,
            (uint)(EnumFlag.EnumFlagSyncmft | EnumFlag.EnumFlagHardware | EnumFlag.EnumFlagSortandfilter),
            inType, outType, out var activates, out var count);
        try
        {
            for (var i = 0; i < count; i++)
            {
                var ptr = Marshal.ReadIntPtr(activates, i * IntPtr.Size);
                if (ptr != IntPtr.Zero) Marshal.Release(ptr);
            }
        }
        finally
        {
            if (activates != IntPtr.Zero) Marshal.FreeCoTaskMem(activates);
        }
        return count > 0;
    }
}

