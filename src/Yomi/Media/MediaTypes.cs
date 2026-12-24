using System.Runtime.InteropServices;
using Vortice.MediaFoundation;

namespace Yomi.Media;

/// <summary>Media Foundation media-type descriptors used by the recorder.</summary>
public static class MediaTypes
{
    public static IMFMediaType Nv12(int width, int height, int fps)
    {
        var mt = MediaFactory.MFCreateMediaType();
        mt.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        mt.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.NV12);
        MediaFactory.MFSetAttributeSize(mt, MediaTypeAttributeKeys.FrameSize, (uint)width, (uint)height);
        MediaFactory.MFSetAttributeRatio(mt, MediaTypeAttributeKeys.FrameRate, (uint)fps, 1);
        MediaFactory.MFSetAttributeRatio(mt, MediaTypeAttributeKeys.PixelAspectRatio, 1, 1);
        mt.Set(MediaTypeAttributeKeys.InterlaceMode, (uint)VideoInterlaceMode.Progressive);
        mt.Set(MediaTypeAttributeKeys.YuvMatrix, (uint)VideoTransferMatrix.Bt709);
        mt.Set(MediaTypeAttributeKeys.TransferFunction, (uint)VideoTransferFunction.Func709);
        mt.Set(MediaTypeAttributeKeys.VideoPrimaries, (uint)VideoPrimaries.Bt709);
        mt.Set(MediaTypeAttributeKeys.VideoNominalRange, 2u); // 16-235
        mt.Set(MediaTypeAttributeKeys.AllSamplesIndependent, 1u);
        return mt;
    }

    public static IMFMediaType H264EncoderOutput(int width, int height, int fps, int bitrate) =>
        EncodedVideo(VideoFormatGuids.H264, width, height, fps, bitrate);

    /// <summary>Media type describing an already-encoded video stream (muxer input).</summary>
    public static IMFMediaType EncodedVideo(Guid subtype, int width, int height, int fps, int bitrate,
        byte[]? sequenceHeader = null)
    {
        var mt = MediaFactory.MFCreateMediaType();
        mt.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        mt.Set(MediaTypeAttributeKeys.Subtype, subtype);
        MediaFactory.MFSetAttributeSize(mt, MediaTypeAttributeKeys.FrameSize, (uint)width, (uint)height);
        MediaFactory.MFSetAttributeRatio(mt, MediaTypeAttributeKeys.FrameRate, (uint)fps, 1);
        MediaFactory.MFSetAttributeRatio(mt, MediaTypeAttributeKeys.PixelAspectRatio, 1, 1);
        mt.Set(MediaTypeAttributeKeys.InterlaceMode, (uint)VideoInterlaceMode.Progressive);
        mt.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)bitrate);
        if (subtype == VideoFormatGuids.H264)
            mt.Set(MediaTypeAttributeKeys.Mpeg2Profile, 100u); // H.264 High profile
        mt.Set(MediaTypeAttributeKeys.MaxKeyframeSpacing, (uint)(fps * 2));
        if (sequenceHeader is { Length: > 0 })
            SetBlob(mt, MediaTypeAttributeKeys.MpegSequenceHeader, sequenceHeader);
        return mt;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetBlobDelegate(IntPtr self, ref Guid key, IntPtr buffer, uint size);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetBlobSizeDelegate(IntPtr self, ref Guid key, out uint size);

    /// <summary>Reads a blob attribute size (vtable slot 14 = IMFAttributes::GetBlobSize).</summary>
    public static uint GetBlobSize(IMFAttributes target, Guid key)
    {
        var vtable = Marshal.ReadIntPtr(target.NativePointer);
        var method = Marshal.ReadIntPtr(vtable, 14 * IntPtr.Size);
        var getBlobSize = (GetBlobSizeDelegate)Marshal.GetDelegateForFunctionPointer(method, typeof(GetBlobSizeDelegate));
        var hr = getBlobSize(target.NativePointer, ref key, out var size);
        Marshal.ThrowExceptionForHR(hr);
        return size;
    }

    /// <summary>
    /// Sets an attribute as a binary blob. The managed projection of this
    /// version does not expose IMFAttributes::SetBlob, so the native vtable
    /// entry (slot 26) is called directly.
    /// </summary>
    private static unsafe void SetBlob(IMFAttributes target, Guid key, byte[] data)
    {
        var vtable = *(IntPtr*)target.NativePointer;
        var method = *(IntPtr*)(vtable + 26 * IntPtr.Size);
        var setBlob = (SetBlobDelegate)Marshal.GetDelegateForFunctionPointer(method, typeof(SetBlobDelegate));
        fixed (byte* p = data)
        {
            var hr = setBlob(target.NativePointer, ref key, (IntPtr)p, (uint)data.Length);
            Marshal.ThrowExceptionForHR(hr);
        }
    }

    public static IMFMediaType AacOutput()
    {
        var mt = MediaFactory.MFCreateMediaType();
        mt.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
        mt.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Aac);
        mt.Set(MediaTypeAttributeKeys.AudioNumChannels, (uint)MfWriter.AudioChannels);
        mt.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)MfWriter.AudioSampleRate);
        mt.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, 16_000u); // 128 kbps
        mt.Set(MediaTypeAttributeKeys.AudioBitsPerSample, (uint)MfWriter.AudioBitsPerSample);
        mt.Set(MediaTypeAttributeKeys.AacPayloadType, 0u);
        mt.Set(MediaTypeAttributeKeys.AacAudioProfileLevelIndication, 0x29u); // AAC-LC
        return mt;
    }

    public static IMFMediaType PcmInput()
    {
        var mt = MediaFactory.MFCreateMediaType();
        mt.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
        mt.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Pcm);
        mt.Set(MediaTypeAttributeKeys.AudioNumChannels, (uint)MfWriter.AudioChannels);
        mt.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)MfWriter.AudioSampleRate);
        mt.Set(MediaTypeAttributeKeys.AudioBitsPerSample, (uint)MfWriter.AudioBitsPerSample);
        mt.Set(MediaTypeAttributeKeys.AudioBlockAlignment, (uint)MfWriter.AudioBlockAlign);
        mt.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)(MfWriter.AudioSampleRate * MfWriter.AudioBlockAlign));
        return mt;
    }
}

