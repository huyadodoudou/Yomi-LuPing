using Lennox.NvEncSharp;
using Vortice.MediaFoundation;

namespace Yomi.Media;

public enum NvencCodec
{
    H264,
    Hevc,
    Av1,
}

public static class NvencCodecExtensions
{
    public static Guid ToCodecGuid(this NvencCodec codec) => codec switch
    {
        NvencCodec.Hevc => NvEncCodecGuids.Hevc,
        NvencCodec.Av1 => NvEncCodecGuids.Av1,
        _ => NvEncCodecGuids.H264,
    };

    /// <summary>Media Foundation subtype used inside MP4 for this codec.</summary>
    public static Guid ToMp4Subtype(this NvencCodec codec) => codec switch
    {
        NvencCodec.Hevc => new Guid("35363248-0000-0010-8000-00AA00389B71"), // 'H265'
        NvencCodec.Av1 => new Guid("61763769-0000-0010-8000-00AA00389B71"), // MFVideoFormat_AV1
        _ => VideoFormatGuids.H264,
    };

    public static string DisplayName(this NvencCodec codec) => codec switch
    {
        NvencCodec.Hevc => "HEVC (H.265)",
        NvencCodec.Av1 => "AV1",
        _ => "H.264",
    };
}

