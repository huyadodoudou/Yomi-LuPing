using Lennox.NvEncSharp;
using Yomi.Core;
using Yomi.Graphics;
using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;

namespace Yomi.Media;

/// <summary>
/// Hardware H.264 encoding through NVIDIA's NVENC API directly (nvEncodeAPI64.dll).
///
/// We bypass the NVIDIA Media Foundation encoder MFT on purpose: it is a known
/// driver bug that ActivateObject fails with E_UNEXPECTED when the display is not
/// connected to the NVIDIA GPU (Optimus laptops) - exactly the situation here.
/// The input texture is registered once and encoded zero-copy on the GPU.
/// </summary>
public sealed class NvencEncoder : IDisposable
{
    private static readonly object LibGate = new();
    private static bool _libInitialized;

    private readonly NvEncoder _encoder;
    private readonly int _width;
    private readonly int _height;
    private readonly NvencCodec _codec;

    private IDisposable? _registeredHandle;
    private NvEncRegisteredPtr _registeredPtr;
    private IntPtr _registeredTexture;
    private NvEncCreateBitstreamBuffer? _bitstream;
    private uint _frameIndex;
    private bool _forceIdr = true;
    private bool _disposed;

    public string EncoderName => $"NVIDIA NVENC {_codec.DisplayName()}";

    /// <summary>VPS/SPS/PPS (Annex B) for codecs whose MP4 sample entry needs explicit headers (HEVC).</summary>
    public byte[]? SequenceHeader { get; private set; }

    /// <summary>Raised synchronously for each encoded packet; the callee must not keep it.</summary>
    public event Action<IMFSample>? OutputSample;

    private NvencEncoder(NvEncoder encoder, int width, int height, NvencCodec codec)
    {
        _encoder = encoder;
        _width = width;
        _height = height;
        _codec = codec;
    }

    public static bool IsHardwarePresent =>
        File.Exists(Path.Combine(Environment.SystemDirectory, "nvEncodeAPI64.dll"));

    private static void EnsureLibrary()
    {
        lock (LibGate)
        {
            if (_libInitialized) return;
            LibNvEnc.Initialize();
            _libInitialized = true;
        }
    }

    /// <summary>Opens an NVENC session and returns the codecs this GPU can encode.</summary>
    public static List<NvencCodec> GetSupportedCodecs(D3DContext d3d)
    {
        var result = new List<NvencCodec>();
        if (!IsHardwarePresent) return result;
        NvEncoder? encoder = null;
        try
        {
            EnsureLibrary();
            var enc = LibNvEnc.OpenEncoderForDirectX(d3d.Device.NativePointer);
            encoder = enc;
            var guids = enc.GetEncodeGuids();
            foreach (var codec in new[] { NvencCodec.H264, NvencCodec.Hevc, NvencCodec.Av1 })
                if (guids.Contains(codec.ToCodecGuid()))
                    result.Add(codec);
        }
        catch (Exception ex)
        {
            Logger.Warn($"NVENC codec query failed: {ex.Message}");
        }
        finally
        {
            try { encoder?.DestroyEncoder(); } catch { }
        }
        return result;
    }

    /// <summary>
    /// Opens an NVENC session on the given device and initialises it for the
    /// requested codec (falling back to H.264 when unsupported).
    /// Returns null when NVENC is unavailable.
    /// </summary>
    public static unsafe NvencEncoder? TryCreate(D3DContext d3d, int width, int height, int fps, int bitrate,
        NvencCodec requested, out NvencCodec actual)
    {
        actual = NvencCodec.H264;
        if (!IsHardwarePresent) return null;
        NvEncoder? encoder = null;
        try
        {
            EnsureLibrary();
            var enc = LibNvEnc.OpenEncoderForDirectX(d3d.Device.NativePointer);
            encoder = enc;

            var supported = enc.GetEncodeGuids();
            var preference = requested switch
            {
                NvencCodec.Av1 => new[] { NvencCodec.Av1, NvencCodec.Hevc, NvencCodec.H264 },
                NvencCodec.Hevc => new[] { NvencCodec.Hevc, NvencCodec.H264 },
                _ => new[] { NvencCodec.H264 },
            };
            var codec = preference.FirstOrDefault(c => supported.Contains(c.ToCodecGuid()), (NvencCodec)(-1));
            if ((int)codec < 0)
            {
                Logger.Warn("NVENC: no supported H.264/HEVC/AV1 encoder on this GPU");
                enc.DestroyEncoder();
                return null;
            }
            actual = codec;

            // P4 instead of P1: P1 buys speed we do not need (NVENC runs on its
            // own silicon, next to the 3D pipeline) and gives up a large chunk of
            // compression efficiency - bigger files for the same quality.
            var presetGuid = NvEncPresetGuids.P4;
            var preset = enc.GetEncodePresetConfigEx(codec.ToCodecGuid(),
                presetGuid, NvEncTuningInfo.HighQuality);
            var cfg = preset.PresetCfg;
            cfg.GopLength = (uint)(fps * 2);
            cfg.FrameIntervalP = 1; // no B-frames: no reordering, timestamps stay exact
            cfg.RcParams.RateControlMode = NvEncParamsRcMode.Vbr;
            cfg.RcParams.AverageBitRate = (uint)bitrate;
            // Let busy scenes (a fight in Apex) borrow up to 1.5x for a moment
            // instead of being starved of bits and smearing; the average still
            // lands on the chosen bitrate, so the file size stays predictable.
            cfg.RcParams.MaxBitRate = (uint)(bitrate * 3 / 2);
            cfg.RcParams.VbvBufferSize = (uint)Math.Max(bitrate, 1); // one second
            cfg.RcParams.VbvInitialDelay = cfg.RcParams.VbvBufferSize;
            // Quarter-resolution second pass: noticeably better quality at the
            // same bitrate (or the same quality in a smaller file). It runs on
            // the NVENC block, so the game's 3D workload is untouched.
            cfg.RcParams.MultiPass = NvEncMultiPass.NvEncTwoPassQuarterResolution;
            cfg.RcParams.EnableLookahead = false;
            cfg.RcParams.EnableAQ = true;

            switch (codec)
            {
                case NvencCodec.Hevc:
                    cfg.ProfileGuid = NvEncProfileGuids.HevcMain;
                    cfg.EncodeCodecConfig.HevcConfig.IdrPeriod = cfg.GopLength;
                    cfg.EncodeCodecConfig.HevcConfig.RepeatSPSPPS = true;
                    break;
                case NvencCodec.Av1:
                    cfg.ProfileGuid = NvEncProfileGuids.Av1Main;
                    cfg.EncodeCodecConfig.Av1Config.IdrPeriod = cfg.GopLength;
                    cfg.EncodeCodecConfig.Av1Config.RepeatSeqHdr = true;
                    break;
                default:
                    cfg.ProfileGuid = NvEncProfileGuids.H264High;
                    cfg.EncodeCodecConfig.H264Config.IdrPeriod = cfg.GopLength;
                    cfg.EncodeCodecConfig.H264Config.RepeatSPSPPS = true;
                    cfg.EncodeCodecConfig.H264Config.Level = 0; // autoselect
                    break;
            }

            var init = new NvEncInitializeParams
            {
                Version = LibNvEnc.NV_ENC_INITIALIZE_PARAMS_VER,
                EncodeGuid = codec.ToCodecGuid(),
                PresetGuid = presetGuid,
                EncodeWidth = (uint)width,
                EncodeHeight = (uint)height,
                DarWidth = (uint)width,
                DarHeight = (uint)height,
                FrameRateNum = (uint)fps,
                FrameRateDen = 1,
                EnableEncodeAsync = 0,
                EnablePTD = 1,
                TuningInfo = NvEncTuningInfo.HighQuality,
                BufferFormat = NvEncBufferFormat.Nv12,
            };
            init.EncodeConfig = &cfg;
            enc.InitializeEncoder(ref init);

            var nvenc = new NvencEncoder(enc, width, height, codec);
            if (codec == NvencCodec.Hevc)
            {
                try
                {
                    var bufferSize = 1024;
                    var buffer = Marshal.AllocHGlobal(bufferSize);
                    try
                    {
                        uint outSize = 0;
                        var payload = new NvEncSequenceParamPayload
                        {
                            Version = LibNvEnc.NV_ENC_SEQUENCE_PARAM_PAYLOAD_VER,
                            InBufferSize = (uint)bufferSize,
                            SpsppsBuffer = buffer,
                            OutSPSPPSPayloadSize = &outSize,
                        };
                        enc.GetSequenceParams(ref payload);
                        if (outSize > 0)
                        {
                            nvenc.SequenceHeader = new byte[outSize];
                            Marshal.Copy(buffer, nvenc.SequenceHeader, 0, (int)outSize);
                            Logger.Info($"HEVC sequence header: {outSize} bytes");
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buffer);
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warn("Could not read HEVC sequence header: " + ex.Message);
                }
            }

            Logger.Info($"NVENC {codec.DisplayName()} session initialized ({width}x{height}@{fps}, {bitrate / 1_000_000} Mbps)");
            return nvenc;
        }
        catch (Exception ex)
        {
            Logger.Warn($"NVENC unavailable: {ex.Message}");
            try { encoder?.DestroyEncoder(); } catch { }
            return null;
        }
    }

    private void EnsureRegistered(ID3D11Texture2D texture)
    {
        if (_registeredHandle is not null && _registeredTexture == texture.NativePointer)
            return;
        if (_registeredHandle is not null)
        {
            _registeredHandle.Dispose();
            _registeredHandle = null;
            _registeredTexture = IntPtr.Zero;
        }

        var reg = new NvEncRegisterResource
        {
            Version = LibNvEnc.NV_ENC_REGISTER_RESOURCE_VER,
            ResourceType = NvEncInputResourceType.Directx,
            Width = (uint)_width,
            Height = (uint)_height,
            Pitch = 0,
            SubResourceIndex = 0,
            ResourceToRegister = texture.NativePointer,
            BufferFormat = NvEncBufferFormat.Nv12,
            BufferUsage = NvEncBufferUsage.NvEncInputImage,
        };
        _registeredHandle = _encoder.RegisterResource(ref reg);
        _registeredPtr = reg.RegisteredResource;
        _registeredTexture = texture.NativePointer;
    }

    private NvEncOutputPtr AcquireBitstream()
    {
        if (_bitstream is null)
        {
            var created = new NvEncCreateBitstreamBuffer { Version = LibNvEnc.NV_ENC_CREATE_BITSTREAM_BUFFER_VER };
            _encoder.CreateBitstreamBuffer(ref created);
            _bitstream = created;
        }
        return _bitstream.Value.BitstreamBuffer;
    }

    /// <summary>Encodes one NV12 texture synchronously and raises <see cref="OutputSample"/>.</summary>
    public unsafe void Encode(ID3D11Texture2D texture, long sampleTime, long duration)
    {
        if (_disposed) return;
        EnsureRegistered(texture);

        var map = new NvEncMapInputResource
        {
            Version = LibNvEnc.NV_ENC_MAP_INPUT_RESOURCE_VER,
            RegisteredResource = _registeredPtr,
        };
        _encoder.MapInputResource(ref map);
        try
        {
            var bitstream = AcquireBitstream();
            var pic = new NvEncPicParams
            {
                Version = LibNvEnc.NV_ENC_PIC_PARAMS_VER,
                InputWidth = (uint)_width,
                InputHeight = (uint)_height,
                InputPitch = 0,
                InputBuffer = map.MappedResource,
                OutputBitstream = bitstream,
                BufferFmt = NvEncBufferFormat.Nv12,
                PictureStruct = NvEncPicStruct.Frame,
                FrameIdx = ++_frameIndex,
                InputTimeStamp = (ulong)sampleTime,
                InputDuration = (ulong)duration,
                EncodePicFlags = _forceIdr ? (uint)NvEncPicFlags.FlagForceidr : 0u,
            };
            _encoder.EncodePicture(ref pic);
            _forceIdr = false;

            var lockParams = new NvEncLockBitstream
            {
                Version = LibNvEnc.NV_ENC_LOCK_BITSTREAM_VER,
                OutputBitstream = bitstream.Handle,
            };
            _encoder.LockBitstream(ref lockParams);
            try
            {
                var size = (int)lockParams.BitstreamSizeInBytes;
                if (size <= 0) return;

                using var buffer = MediaFactory.MFCreateMemoryBuffer(size);
                buffer.Lock(out var dst, out _, out _);
                Buffer.MemoryCopy((void*)lockParams.BitstreamBufferPtr, (void*)dst, size, size);
                buffer.Unlock();
                buffer.CurrentLength = size;

                using var sample = MediaFactory.MFCreateSample();
                sample.AddBuffer(buffer);
                sample.SampleTime = sampleTime;
                sample.SampleDuration = duration;
                OutputSample?.Invoke(sample);
            }
            finally
            {
                _encoder.UnlockBitstream(bitstream);
            }
        }
        finally
        {
            _encoder.UnmapInputResource(map.MappedResource);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _registeredHandle?.Dispose();
            _registeredHandle = null;
        }
        catch (Exception ex) { Logger.Error("NVENC unregister failed", ex); }
        try
        {
            if (_bitstream is not null) _encoder.DestroyBitstreamBuffer(_bitstream.Value.BitstreamBuffer);
            _bitstream = null;
        }
        catch (Exception ex) { Logger.Error("NVENC bitstream destroy failed", ex); }
        try { _encoder.DestroyEncoder(); }
        catch (Exception ex) { Logger.Error("NVENC destroy failed", ex); }
    }
}

