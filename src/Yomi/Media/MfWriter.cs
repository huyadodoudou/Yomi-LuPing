using System.Runtime.InteropServices;
using Yomi.Core;
using Yomi.Graphics;
using SharpGen.Runtime;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;

namespace Yomi.Media;

/// <summary>
/// Wraps a Media Foundation SinkWriter that muxes H.264/AAC into MP4.
/// Three modes:
///  - GPU:      the SinkWriter inserts a hardware encoder, fed with DXGI surface
///              buffers (the NV12 texture never leaves the GPU);
///  - CPU:      the SinkWriter inserts the software encoder, fed with memory samples;
///  - mux-only: video is already encoded by <see cref="HardwareH264Encoder"/> and
///              the SinkWriter just writes the MP4 container.
/// </summary>
public sealed class MfWriter : IDisposable
{
    private readonly IMFSinkWriter _writer;
    private readonly int _videoStream;
    /// <summary>Audio sink streams: [0] = game (or the mixed track), [1] = microphone.</summary>
    private readonly int[] _audioStreams = Array.Empty<int>();
    private readonly object _gate = new();
    private bool _finished;
    private bool _aborted;

    public const int AudioSampleRate = 48000;
    public const int AudioChannels = 2;
    public const int AudioBitsPerSample = 16;
    public const int AudioBlockAlign = AudioChannels * AudioBitsPerSample / 8;

    public static void Startup() => MediaFactory.MFStartup(false).CheckError();
    public static void Shutdown() => MediaFactory.MFShutdown();

    public MfWriter(string path, IMDDXGIDeviceManagerHolder? deviceManager,
        int width, int height, int fps, int bitrateBps, bool withAudio,
        bool useCpuSamples = false, IMFMediaType? encodedVideoType = null, bool fragmented = true,
        bool separateAudio = false)
    {
        using var attrs = MediaFactory.MFCreateAttributes(4);
        if (encodedVideoType is null && !useCpuSamples && deviceManager is not null)
        {
            attrs.Set(SinkWriterAttributeKeys.D3DManager, (IUnknown)deviceManager.Manager);
            attrs.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, 1u);
        }
        attrs.Set(SinkWriterAttributeKeys.LowLatency, 1u);
        // The muxing work queue runs in the "Capture" MMCSS class too.
        try { attrs.Set(SinkWriterAttributeKeys.ReadwriteMmcssClass, "Capture"); } catch { }

        // Prefer fragmented MP4: the file stays playable even if the app or the
        // game crashes mid-recording. Fall back to plain MP4 if unsupported.
        if (fragmented)
        {
            try
            {
                attrs.Set(TranscodeAttributeKeys.TranscodeContainertype, TranscodeContainerTypeGuids.Fmpeg4);
                _writer = MediaFactory.MFCreateSinkWriterFromURL(path, null, attrs);
                Logger.Info("Container: fragmented MP4 (crash-safe)");
            }
            catch (Exception ex)
            {
                Logger.Warn($"Fragmented MP4 not available ({ex.Message}); using plain MP4");
                attrs.DeleteItem(TranscodeAttributeKeys.TranscodeContainertype);
                _writer = MediaFactory.MFCreateSinkWriterFromURL(path, null, attrs);
            }
        }
        else
        {
            _writer = MediaFactory.MFCreateSinkWriterFromURL(path, null, attrs);
            Logger.Info("Container: plain MP4 (best editor compatibility)");
        }

        if (encodedVideoType is not null)
        {
            // Already-encoded input: the SinkWriter only remuxes.
            _videoStream = _writer.AddStream(encodedVideoType);
            _writer.SetInputMediaType(_videoStream, encodedVideoType, null);
        }
        else
        {
            using var videoOut = MediaTypes.H264EncoderOutput(width, height, fps, bitrateBps);
            _videoStream = _writer.AddStream(videoOut);
            using var videoIn = MediaTypes.Nv12(width, height, fps);
            _writer.SetInputMediaType(_videoStream, videoIn, null);
        }

        if (withAudio)
        {
            // Two tracks share one PCM input format and therefore one timeline:
            // track 0 is stamped exactly like track 1, so nothing drifts apart.
            var tracks = separateAudio ? 2 : 1;
            _audioStreams = new int[tracks];
            using var audioOut = MediaTypes.AacOutput();
            using var audioIn = MediaTypes.PcmInput();
            for (var i = 0; i < tracks; i++)
            {
                _audioStreams[i] = _writer.AddStream(audioOut);
                _writer.SetInputMediaType(_audioStreams[i], audioIn, null);
            }
            if (tracks > 1) Logger.Info("Audio: 2 AAC tracks (track 0 = game, track 1 = mic)");
        }

        _writer.BeginWriting();
        if (encodedVideoType is not null)
        {
            try
            {
                var blobSize = MediaTypes.GetBlobSize(encodedVideoType, MediaTypeAttributeKeys.MpegSequenceHeader);
                Logger.Info($"Muxer input sequence header: {blobSize} bytes");
            }
            catch { Logger.Info("Muxer input sequence header: <none>"); }
        }
        var mode = encodedVideoType is not null ? "mux-only" : useCpuSamples ? "cpu-samples" : "gpu-zero-copy";
        Logger.Info($"SinkWriter opened '{path}' ({width}x{height}@{fps}, {bitrateBps / 1_000_000} Mbps, audio={withAudio}, mode={mode})");
    }

    /// <summary>Diagnostic: friendly name of the encoder the SinkWriter actually inserted.</summary>
    public string? GetVideoEncoderName()
    {
        try
        {
            var ptr = _writer.GetServiceForStream(_videoStream, Guid.Empty, typeof(IMFTransform).GUID);
            if (ptr == IntPtr.Zero) return null;
            using var transform = new IMFTransform(ptr);
            using var attrs = transform.Attributes;
            return attrs?.GetString(TransformAttributeKeys.MftFriendlyNameAttribute);
        }
        catch (Exception ex)
        {
            return "error: " + ex.Message;
        }
    }

    /// <summary>Builds a GPU-backed sample from the NV12 texture (zero copy).</summary>
    public static IMFSample CreateVideoSample(ID3D11Texture2D nv12, long sampleTime, long duration)
    {
        var buffer = MediaFactory.MFCreateDXGISurfaceBuffer(typeof(ID3D11Texture2D).GUID, nv12, 0, false);
        var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        buffer.Dispose();
        sample.SampleTime = sampleTime;
        sample.SampleDuration = duration;
        return sample;
    }

    /// <summary>Builds a CPU memory sample (fallback when no hardware encoder is usable).</summary>
    public static IMFSample CreateCpuVideoSample(byte[] nv12, int length, long sampleTime, long duration)
    {
        using var buffer = MediaFactory.MFCreateMemoryBuffer(length);
        buffer.Lock(out var ptr, out _, out _);
        Marshal.Copy(nv12, 0, ptr, length);
        buffer.Unlock();
        buffer.CurrentLength = length;

        var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        sample.SampleTime = sampleTime;
        sample.SampleDuration = duration;
        return sample;
    }

    public void WriteVideo(IMFSample sample)
    {
        lock (_gate)
        {
            if (_finished) return;
            _writer.WriteSample(_videoStream, sample);
        }
    }

    /// <summary>Writes to audio track 0 (the mixed track, or the game track when split).</summary>
    public void WriteAudio(byte[] pcm, int count, long sampleTime, long duration) =>
        WriteAudio(0, pcm, count, sampleTime, duration);

    /// <summary>
    /// Writes one PCM chunk to <paramref name="track"/>: 0 = game (or mixed),
    /// 1 = microphone. Only present when the writer was opened with two tracks.
    /// </summary>
    public void WriteAudio(int track, byte[] pcm, int count, long sampleTime, long duration)
    {
        if ((uint)track >= (uint)_audioStreams.Length || count <= 0) return;
        var stream = _audioStreams[track];
        lock (_gate)
        {
            if (_finished) return;
            using var buffer = MediaFactory.MFCreateMemoryBuffer(count);
            buffer.Lock(out var ptr, out _, out _);
            Marshal.Copy(pcm, 0, ptr, count);
            buffer.Unlock();
            buffer.CurrentLength = count;

            using var sample = MediaFactory.MFCreateSample();
            sample.AddBuffer(buffer);
            sample.SampleTime = sampleTime;
            sample.SampleDuration = duration;
            _writer.WriteSample(stream, sample);
        }
    }

    public void Finish()
    {
        lock (_gate)
        {
            if (_finished) return;
            _finished = true;
            _writer.Finalize();
        }
    }

    /// <summary>Closes the file without finalizing it (probe / error paths).</summary>
    public void Abort()
    {
        lock (_gate)
        {
            if (_finished) return;
            _finished = true;
            _aborted = true;
        }
        _writer.Dispose();
    }

    public void Dispose()
    {
        if (_aborted) return;
        try { Finish(); } catch (Exception ex) { Logger.Error("SinkWriter finalize failed", ex); }
        _writer.Dispose();
    }

    // ---- encoder discovery --------------------------------------------------

    public static List<IMFActivate> GetH264EncoderActivates(bool hardwareOnly)
    {
        var flags = hardwareOnly
            ? (uint)(EnumFlag.EnumFlagHardware | EnumFlag.EnumFlagSortandfilter)
            : (uint)EnumFlag.EnumFlagSortandfilter;
        var inputType = new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Video, GuidSubtype = VideoFormatGuids.NV12 };
        var outputType = new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Video, GuidSubtype = VideoFormatGuids.H264 };
        MediaFactory.MFTEnumEx(TransformCategoryGuids.VideoEncoder, flags, inputType, outputType,
            out var activates, out var count);

        var result = new List<IMFActivate>((int)count);
        try
        {
            for (var i = 0; i < count; i++)
            {
                var ptr = Marshal.ReadIntPtr(activates, i * IntPtr.Size);
                if (ptr != IntPtr.Zero) result.Add(new IMFActivate(ptr));
            }
        }
        finally
        {
            if (activates != IntPtr.Zero) Marshal.FreeCoTaskMem(activates);
        }
        return result;
    }

    /// <summary>Friendly names of available H.264 encoder MFTs, for diagnostics.</summary>
    public static List<string> GetH264Encoders(bool hardwareOnly)
    {
        var activates = GetH264EncoderActivates(hardwareOnly);
        var names = new List<string>(activates.Count);
        try
        {
            foreach (var activate in activates)
            {
                try { names.Add(activate.GetString(TransformAttributeKeys.MftFriendlyNameAttribute)); }
                catch { names.Add("<unnamed encoder>"); }
            }
        }
        finally
        {
            foreach (var a in activates) a.Dispose();
        }
        return names;
    }
}

