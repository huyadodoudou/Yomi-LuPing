using System.Runtime.InteropServices;
using System.Text;
using Yomi.Graphics;
using Yomi.Media;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;

namespace Yomi.Core;

/// <summary>
/// Headless pipeline self-test: runs capture-less parts of the recorder
/// (D3D device, shader compile, NV12 conversion + readback, MP4 muxing with
/// H.264 video and AAC audio) on whatever device is available. Used to verify
/// a build on machines without a gaming GPU, or in CI.
/// </summary>
public static class SelfTest
{
    public static int Run(string logPath)
    {
        var sb = new StringBuilder();
        var failures = 0;
        void Step(string name, Action action)
        {
            try
            {
                action();
                sb.AppendLine($"PASS  {name}");
            }
            catch (Exception ex)
            {
                failures++;
                sb.AppendLine($"FAIL  {name}: {ex.GetType().Name}: {ex.Message}");
                sb.AppendLine(ex.StackTrace);
            }
        }

        void StepSoft(string name, Action action)
        {
            try
            {
                action();
                sb.AppendLine($"PASS  {name}");
            }
            catch (Exception ex)
            {
                sb.AppendLine($"WARN  {name}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        sb.AppendLine($"Yomi self-test");
        Step("MediaFoundation startup", MfWriter.Startup);

        Step("frame rate limiter math", () =>
        {
            // A 60 Hz source with jitter must pass almost completely at target 60.
            var limiter = new FrameRateLimiter(60);
            var rnd = new Random(1);
            long t = 0;
            var accepted = 0;
            for (var i = 0; i < 600; i++)
            {
                t += 166667 + rnd.Next(-1500, 1500);
                if (limiter.ShouldAccept(t)) accepted++;
            }
            sb.AppendLine($"      60 Hz jittered source -> {accepted}/600 accepted at target 60");
            if (accepted < 595)
                throw new InvalidOperationException($"60 Hz source should pass at target 60, got {accepted}");

            // A 144 Hz source must be capped smoothly near 60.
            var limiter2 = new FrameRateLimiter(60);
            t = 0;
            var accepted2 = 0;
            for (var i = 0; i < 1440; i++)
            {
                t += 10_000_000L / 144;
                if (limiter2.ShouldAccept(t)) accepted2++;
            }
            sb.AppendLine($"      144 Hz source -> {accepted2}/1440 accepted at target 60 (expect ~600)");
            if (accepted2 is < 550 or > 650)
                throw new InvalidOperationException($"144 Hz source should be capped near 60, got {accepted2}");
        });

        Step("frame grid quantization", () =>
        {
            var limiter = new FrameRateLimiter(60);
            var grid = new FrameGrid(60);
            var interval = grid.Interval;
            var rnd = new Random(7);
            long now = 0;
            long lastDuration = 0;
            var frames = 0;
            for (var i = 0; i < 600; i++)
            {
                // Bursty ~100 Hz source with the same clumping seen in real captures.
                now += rnd.Next(4, 25) * 10_000;
                if (!limiter.ShouldAccept(now)) continue;
                var (time, duration) = grid.Advance(now);
                if (duration % interval != 0)
                    throw new InvalidOperationException($"duration {duration} is not a multiple of {interval}");
                if (time != grid.NextTime - duration)
                    throw new InvalidOperationException("grid time is not contiguous");
                lastDuration = duration;
                frames++;
            }
            var drift = Math.Abs(grid.NextTime - now);
            sb.AppendLine($"      {frames} frames, drift={drift / 10000.0:F1} ms, last duration={lastDuration / 10000.0:F1} ms");
            if (drift > interval * 2)
                throw new InvalidOperationException($"grid drifted {drift} from real time");
        });
        D3DContext? d3d = null;
        IMDDXGIDeviceManagerHolder? dm = null;
        var driver = DriverType.Hardware;
        try
        {
            Step("hotkey parsing", () =>
        {
            if (!HotkeyBinding.TryParse("F9", out var f9) || f9.Modifiers != 0 || f9.VirtualKey != 0x78)
                throw new InvalidOperationException("F9 parse failed");
            if (!HotkeyBinding.TryParse("Ctrl+Alt+F1", out var combo) ||
                combo.Modifiers != (HotkeyBinding.ModControl | HotkeyBinding.ModAlt) || combo.VirtualKey != 0x70)
                throw new InvalidOperationException("Ctrl+Alt+F1 parse failed");
            if (!HotkeyBinding.TryParse("Shift+R", out var shiftR) || shiftR.VirtualKey != 0x52)
                throw new InvalidOperationException("Shift+R parse failed");
            if (HotkeyBinding.TryParse("R", out _))
                throw new InvalidOperationException("a bare letter must be rejected");
            if (!HotkeyBinding.TryParse("F12", out _))
                throw new InvalidOperationException("F12 parse failed");
            if (!HotkeyBinding.Parse("", new HotkeyBinding(0, 0x78)).IsEmpty)
                throw new InvalidOperationException("an empty string must mean 'disabled'");
            sb.AppendLine($"      F9 -> {f9.Text}, Ctrl+Alt+F1 -> {combo.Text}, Shift+R -> {shiftR.Text}");
        });

        Step("replay ring snapshot starts at keyframe", () =>
        {
            var ring = new PacketRing(seconds: 5, maxBytes: 100_000_000);
            for (var i = 0; i < 60 * 12; i++)
            {
                var time = i * 10_000_000L / 60;
                var key = i % 120 == 0; // IDR every 2 s
                ring.AddVideo(new VideoPacket(time, 10_000_000L / 60, key, new byte[100]));
                ring.AddAudio(new AudioChunk(time, 10_000_000L / 60, new byte[40]));
            }
            var snapshot = ring.Snapshot() ?? throw new InvalidOperationException("snapshot is null");
            var (video, audio, start) = snapshot;
            if (video.Count == 0 || !video[0].Keyframe)
                throw new InvalidOperationException("clip does not start at a keyframe");
            var span = video[^1].Time - start;
            sb.AppendLine($"      ring clip: {video.Count} packets, {span / 10_000_000.0:F1}s, {audio.Count} audio chunks");
            if (span < 5 * 10_000_000L)
                throw new InvalidOperationException($"clip too short: {span}");
            if (video.Any(p => p.Time < start) || audio.Any(a => a.Time < start))
                throw new InvalidOperationException("packet before clip start");
        });

        Step("D3D11 device creation (hardware)", () => d3d = D3DContext.Create(DriverType.Hardware));
            if (d3d is null)
            {
                driver = DriverType.Warp;
                Step("D3D11 device creation (WARP fallback)", () => d3d = D3DContext.Create(DriverType.Warp));
            }
            sb.AppendLine($"      using driver: {driver}");
            if (d3d is null) return Finish(sb, failures, logPath);

            Step("adapter info", () =>
            {
                using var adapter = d3d.DxgiDevice.GetAdapter();
                sb.AppendLine($"      adapter: {adapter.Description.Description}");
            });

            Step("DXGI device manager", () => dm = d3d.CreateVideoDeviceManager());

            const int width = 1280, height = 720;
            Nv12Converter? converter = null;
            Step("NV12 converter (shader compile + target)", () =>
            {
                converter = new Nv12Converter(d3d.Device, d3d.Context);
                converter.EnsureSize(width, height);
            });
            if (converter is null) return Finish(sb, failures, logPath);

            // Solid red BGRA source texture.
            ID3D11Texture2D? source = null;
            Step("BGRA source texture", () =>
            {
                var pixels = new uint[width * height];
                Array.Fill(pixels, 0xFFFF0000u); // BGRA: B=0 G=0 R=255 A=255
                source = d3d.Device.CreateTexture2D<uint>(pixels, Format.B8G8R8A8_UNorm, width, height, 1, 1,
                    BindFlags.ShaderResource, ResourceOptionFlags.None, ResourceUsage.Default, CpuAccessFlags.None);
            });

            if (source is not null)
            {
                Step("BGRA -> NV12 GPU conversion", () => converter.Convert(source));

                Step("NV12 readback sanity (BT.709 limited range: red -> Y~63 U~102 V~240)", () =>
                {
                    var nv12 = converter.Nv12;
                    var desc = nv12.Description;
                    desc.BindFlags = BindFlags.None;
                    desc.Usage = ResourceUsage.Staging;
                    desc.CPUAccessFlags = CpuAccessFlags.Read;
                    desc.MiscFlags = ResourceOptionFlags.None;
                    using var staging = d3d.Device.CreateTexture2D(desc);
                    d3d.Context.CopyResource(staging, nv12);
                    d3d.Context.Flush();
                    var map = d3d.Context.Map(staging, 0, MapMode.Read);
                    try
                    {
                        var y = Marshal.ReadByte(map.DataPointer);
                        var u = Marshal.ReadByte(map.DataPointer, map.RowPitch * height);
                        var v = Marshal.ReadByte(map.DataPointer, map.RowPitch * height + 1);
                        sb.AppendLine($"      NV12 sample: Y={y} U={u} V={v}");
                        if (y is < 55 or > 70) throw new InvalidOperationException($"Y out of range: {y}");
                        if (u is < 95 or > 110) throw new InvalidOperationException($"U out of range: {u}");
                        if (v is < 230 or > 250) throw new InvalidOperationException($"V out of range: {v}");
                    }
                    finally { d3d.Context.Unmap(staging, 0); }
                });

                var hardwareEncoders = MfWriter.GetH264Encoders(hardwareOnly: true);
                var allEncoders = MfWriter.GetH264Encoders(hardwareOnly: false);
                sb.AppendLine($"      H.264 hardware encoders: [{string.Join(", ", hardwareEncoders)}]");
                sb.AppendLine($"      H.264 all encoders: [{string.Join(", ", allEncoders)}]");

                RunMuxTest("CPU fallback (memory samples)", useCpu: true);

                void RunMuxTest(string label, bool useCpu)
                {
                    var file = Path.Combine(Path.GetTempPath(), $"yomi-selftest-{(useCpu ? "cpu" : "gpu")}-{DateTime.Now:HHmmss}.mp4");
                    MfWriter? writer = null;
                    Step($"MP4 SinkWriter - {label}", () =>
                    {
                        writer = new MfWriter(file, dm!, width, height, 60, 10_000_000, withAudio: true, useCpuSamples: useCpu);
                        sb.AppendLine($"      encoder inserted: {writer.GetVideoEncoderName() ?? "<unknown>"}");
                    });
                    if (writer is null) return;

                    Step($"write 60 video frames + 0.5 s audio - {label}", () =>
                    {
                        var cpuBuffer = new byte[width * height * 3 / 2];
                        for (var i = 0; i < 60; i++)
                        {
                            var time = i * 10_000_000L / 60;
                            var duration = 10_000_000L / 60;
                            if (useCpu)
                            {
                                var length = converter.ReadNv12(converter.Nv12, cpuBuffer);
                                using var sample = MfWriter.CreateCpuVideoSample(cpuBuffer, length, time, duration);
                                writer.WriteVideo(sample);
                            }
                            else
                            {
                                using var sample = MfWriter.CreateVideoSample(converter.Nv12, time, duration);
                                writer.WriteVideo(sample);
                            }
                        }
                        // 0.5 s of a 440 Hz sine, stereo PCM16.
                        var pcm = new byte[48000 * 2 * 2 / 2];
                        for (var f = 0; f < 24000; f++)
                        {
                            var s = (short)(Math.Sin(2 * Math.PI * 440 * f / 48000.0) * 8000);
                            pcm[f * 4] = (byte)(s & 0xFF);
                            pcm[f * 4 + 1] = (byte)((s >> 8) & 0xFF);
                            pcm[f * 4 + 2] = pcm[f * 4];
                            pcm[f * 4 + 3] = pcm[f * 4 + 1];
                        }
                        writer.WriteAudio(pcm, pcm.Length, 0, 24000 * 10_000_000L / 48000);
                    });

                    Step($"finalize MP4 - {label}", () => { writer.Finish(); writer.Dispose(); });

                    Step($"output file has content - {label}", () =>
                    {
                        var info = new FileInfo(file);
                        if (!info.Exists || info.Length < 10_000)
                            throw new InvalidOperationException("output file missing or too small");
                        // Regression guard for the seek-freeze bug: the Media
                        // Foundation fragmented muxer produced files without a
                        // usable video index. Recording must be a standard MP4
                        // with a sync-sample table and no moof fragments.
                        var text = System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(file));
                        var standard = text.Contains("moov") && text.Contains("stss") && !text.Contains("moof");
                        sb.AppendLine($"      {file} ({info.Length:N0} bytes, standardMp4Index={standard})");
                        if (!standard)
                            throw new InvalidOperationException("MP4 is fragmented or lacks a seek index");
                    });
                }

                // Direct hardware encoder MFT + mux-only SinkWriter (the production GPU path).
                HardwareH264Encoder? hw = null;
                Step("hardware encoder MFT setup (direct)", () =>
                    hw = HardwareH264Encoder.TryCreate(d3d, dm!, width, height, 60, 10_000_000));
                if (hw is null)
                {
                    sb.AppendLine("      no usable hardware encoder on this machine (fallback would be used)");
                }
                else
                {
                    sb.AppendLine($"      hardware encoder: {hw.EncoderName}");
                    var hwFile = Path.Combine(Path.GetTempPath(), $"yomi-selftest-hw-{DateTime.Now:HHmmss}.mp4");
                    MfWriter? mux = null;
                    Step("mux-only SinkWriter", () =>
                        mux = new MfWriter(hwFile, null, width, height, 60, 10_000_000, withAudio: false,
                            encodedVideoType: hw.OutputMediaType));
                    if (mux is not null)
                    {
                        hw.OutputSample += s => mux.WriteVideo(s);
                        Step("encode 60 frames via hardware MFT", () =>
                        {
                            using var hwConv = new Nv12Converter(d3d.Device, d3d.Context, hw.TextureBindFlags);
                            hwConv.EnsureSize(width, height);
                            hwConv.Convert(source);
                            for (var i = 0; i < 60; i++)
                            {
                                var sample = MfWriter.CreateVideoSample(hwConv.Nv12,
                                    i * 10_000_000L / 60, 10_000_000L / 60);
                                var deadline = Environment.TickCount64 + 2000;
                                while (!hw.Submit(sample))
                                {
                                    if (Environment.TickCount64 > deadline)
                                    {
                                        sample.Dispose();
                                        throw new TimeoutException("encoder queue stuck");
                                    }
                                    Thread.Sleep(1);
                                }
                            }
                            hw.Drain(5000);
                        });
                        Step("finalize hw MP4", () => { mux.Finish(); mux.Dispose(); });
                        Step("hw output file has content", () =>
                        {
                            var info = new FileInfo(hwFile);
                            sb.AppendLine($"      {hwFile} ({info.Length:N0} bytes)");
                            if (!info.Exists || info.Length < 10_000)
                                throw new InvalidOperationException("output file missing or too small");
                        });
                    }
                    Step("dispose hardware encoder", () => hw.Dispose());
                }

                // Direct NVENC (the path used on NVIDIA GPUs in production):
                // every codec the GPU can encode, gated by muxer support.
                var encodableCodecs = NvencEncoder.GetSupportedCodecs(d3d);
                sb.AppendLine($"      NVENC encodable codecs: [{string.Join(", ", encodableCodecs)}]");
                foreach (var codec in new[] { NvencCodec.H264, NvencCodec.Hevc, NvencCodec.Av1 })
                {
                    if (!encodableCodecs.Contains(codec))
                    {
                        sb.AppendLine($"      {codec}: not encodable here, skipped");
                        continue;
                    }
                    if (!CodecProbe.CanMux(codec))
                    {
                        sb.AppendLine($"      {codec}: MP4 muxer rejected the stream type, skipped");
                        continue;
                    }
                    RunNvencTest(codec);
                }

                void RunNvencTest(NvencCodec codec)
                {
                    // H.264 must always pass; HEVC/AV1 are optional extras whose
                    // muxer support varies by Windows version, so they only warn.
                    var step = codec == NvencCodec.H264 ? Step : (Action<string, Action>)StepSoft;
                    NvencEncoder? nvenc = null;
                    NvencCodec actual = NvencCodec.H264;
                    step($"NVENC {codec} encoder setup", () =>
                        nvenc = NvencEncoder.TryCreate(d3d, width, height, 60, 10_000_000, codec, out actual));
                    if (nvenc is null)
                    {
                        sb.AppendLine($"      NVENC {codec} not available");
                        return;
                    }

                    var packets = 0;
                    long bytes = 0;
                    var firstPacket = new List<byte>();
                    var nvencFile = Path.Combine(Path.GetTempPath(), $"yomi-selftest-nvenc-{codec}-{DateTime.Now:HHmmss}.mp4");
                    MfWriter? nvencMux = null;
                    nvenc.OutputSample += s =>
                    {
                        packets++;
                        bytes += s.TotalLength;
                        if (firstPacket.Count == 0)
                        {
                            using var buffer = s.ConvertToContiguousBuffer();
                            buffer.Lock(out var ptr, out _, out var length);
                            var data = new byte[length];
                            Marshal.Copy(ptr, data, 0, length);
                            buffer.Unlock();
                            firstPacket.AddRange(data);
                        }
                        nvencMux?.WriteVideo(s);
                    };

                    step($"NVENC {codec} output muxer", () =>
                        nvencMux = new MfWriter(nvencFile, null, width, height, 60, 10_000_000, withAudio: false,
                            encodedVideoType: MediaTypes.EncodedVideo(actual.ToMp4Subtype(), width, height, 60, 10_000_000, nvenc.SequenceHeader)));

                    step($"NVENC {codec} encode 60 frames", () =>
                    {
                        using var conv = new Nv12Converter(d3d.Device, d3d.Context);
                        conv.EnsureSize(width, height);
                        conv.Convert(source);
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        for (var i = 0; i < 60; i++)
                            nvenc.Encode(conv.Nv12, i * 10_000_000L / 60, 10_000_000L / 60);
                        sw.Stop();
                        sb.AppendLine($"      {codec} encode: {sw.Elapsed.TotalMilliseconds / 60:F2} ms/frame");
                    });
                    sb.AppendLine($"      NVENC {codec} packets={packets} bytes={bytes:N0}");

                    step($"NVENC {codec} bitstream headers present", () =>
                    {
                        var ok = codec switch
                        {
                            NvencCodec.Hevc => ContainsHevcNal(firstPacket, 32)
                                               && (ContainsHevcNal(firstPacket, 19) || ContainsHevcNal(firstPacket, 20)),
                            NvencCodec.Av1 => firstPacket.Count > 0,
                            _ => ContainsNal(firstPacket, 7) && ContainsNal(firstPacket, 5),
                        };
                        if (!ok) throw new InvalidOperationException("expected codec headers/IDR not found in bitstream");
                    });
                    step($"NVENC {codec} produced packets", () =>
                    {
                        if (packets < 55) throw new InvalidOperationException($"too few packets: {packets}");
                        if (bytes < 1000) throw new InvalidOperationException($"too few bytes: {bytes}");
                    });
                    step($"finalize NVENC {codec} MP4", () => { nvencMux?.Finish(); nvencMux?.Dispose(); });
                    step($"NVENC {codec} MP4 has content", () =>
                    {
                        var info = new FileInfo(nvencFile);
                        sb.AppendLine($"      {nvencFile} ({info.Length:N0} bytes)");
                        if (!info.Exists || info.Length < 1000)
                            throw new InvalidOperationException("NVENC output file missing or too small");
                    });
                    Step($"dispose NVENC {codec}", () => nvenc.Dispose());
                }
            }

            Step("WGC factory activation", () => sb.AppendLine("      " + WgcInterop.ProbeFactoryActivation()));

            Step("loaded native modules (informational)", () =>
            {
                var interesting = new System.Text.RegularExpressions.Regex(
                    "(?i)(nv|d3d|dxgi|mf|wasapi|audio|avrt|ksuser|winmm|combase|ole32|wintrust|crypt32|bcrypt|ntdll|kernel32|user32|gdi32|shell32|dwmapi|uxtheme|dcomp|winhttp|ws2|iphlp|mmdev)",
                    System.Text.RegularExpressions.RegexOptions.Compiled);
                var modules = System.Diagnostics.Process.GetCurrentProcess().Modules
                    .Cast<System.Diagnostics.ProcessModule>()
                    .Select(m => m.ModuleName)
                    .Where(n => interesting.IsMatch(n))
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase);
                sb.AppendLine("      " + string.Join(", ", modules));
            });
            Step("WGC support check (informational only)", () =>
                sb.AppendLine($"      GraphicsCaptureSession.IsSupported = {WgcCapture.IsSupported()}"));
        }
        finally
        {
            try { dm?.Dispose(); } catch { }
            try { d3d?.Dispose(); } catch { }
            try { MfWriter.Shutdown(); } catch { }
        }

        return Finish(sb, failures, logPath);
    }

    private static bool ContainsHevcNal(List<byte> data, int nalType)
    {
        for (var i = 0; i + 4 < data.Count; i++)
        {
            int typeIndex;
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1) typeIndex = i + 3;
            else if (i + 5 < data.Count && data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 0 && data[i + 3] == 1) typeIndex = i + 4;
            else continue;
            // HEVC NAL header is 2 bytes: forbidden(1) type(6) layer(6) tid(3)
            if (((data[typeIndex] >> 1) & 0x3F) == nalType) return true;
        }
        return false;
    }

    private static bool ContainsNal(List<byte> data, int nalType)
    {
        for (var i = 0; i + 4 < data.Count; i++)
        {
            // Annex B: 00 00 01 or 00 00 00 01
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1)
            {
                if ((data[i + 3] & 0x1F) == nalType) return true;
            }
            else if (i + 5 < data.Count && data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 0 && data[i + 3] == 1)
            {
                if ((data[i + 4] & 0x1F) == nalType) return true;
            }
        }
        return false;
    }

    private static int Finish(StringBuilder sb, int failures, string logPath)
    {
        sb.AppendLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILURE(S)");
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        File.WriteAllText(logPath, sb.ToString());
        return failures == 0 ? 0 : 1;
    }
}

