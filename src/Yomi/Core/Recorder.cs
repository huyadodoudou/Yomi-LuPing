using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using Yomi.Audio;
using Yomi.Graphics;
using Yomi.Media;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;

namespace Yomi.Core;

/// <summary>
/// Glues capture -> GPU colour conversion -> H.264 encoding -> MP4 muxing,
/// with game audio / mic mixed in.
///
/// Encoder preference: NVENC (direct nvEncodeAPI) > Media Foundation hardware
/// MFT > software encoder. The frame that reaches the encoder is always a copy
/// we own, so the encoder can never read a texture that capture already reused.
/// </summary>
public sealed class Recorder : IDisposable
{
    private readonly D3DContext _d3d;
    private readonly IMDDXGIDeviceManagerHolder _deviceManager;
    private readonly object _gate = new();
    private readonly Stopwatch _clock = new();
    private readonly Stopwatch _frameTimer = new();
    private readonly List<double> _frameTimesMs = new(4096);

    private AppConfig _config = new();
    private WgcCapture? _capture;
    private Nv12Converter? _converter;
    private MfWriter? _writer;
    private HardwareH264Encoder? _h264;
    private NvencEncoder? _nvenc;
    private AudioMixer? _audio;
    private ID3D11Texture2D? _heldTexture;
    private long _heldTime = long.MinValue;
    private BlockingCollection<VideoPacket>? _writeQueue;
    private Thread? _writeThread;
    private string _filePath = "";
    private bool _running;
    private bool _pipelineReady;
    private bool _replayMode;
    private PacketRing? _ring;
    private IMFMediaType? _encodedMediaType;
    private NvencCodec _actualCodec = NvencCodec.H264;
    private int _replaySeconds = 30;
    private bool _useCpuSamples;
    private byte[]? _nv12CpuBuffer;
    private FrameRateLimiter _frameLimiter = new(60);
    private FrameGrid _frameGrid = new(60);
    private long _captureSrAnchor = long.MinValue;
    private long _captureQpcAnchor;
    private int _framesWritten;
    private int _dropsLimiter;
    private int _dropsEncoder;
    private int[] _fpsBuckets = new int[2400]; // frames per second, 40 min cap
    private GCLatencyMode _previousLatencyMode = GCLatencyMode.Interactive;
    private readonly List<Task> _saveTasks = new();

    public string? CurrentFile { get; private set; }

    /// <summary>Short one-line result of the last finished recording (duration · size · average bitrate · dropped).</summary>
    public string? LastSummary { get; private set; }

    public bool IsRecording => _running && !_replayMode;
    public bool IsReplayBuffering => _running && _replayMode;
    public int FramesWritten => _framesWritten;
    public int FramesDropped => _dropsLimiter + _dropsEncoder;
    public TimeSpan Elapsed => _clock.Elapsed;
    public string EncoderDescription =>
        _nvenc?.EncoderName ?? _h264?.EncoderName ?? (_useCpuSamples ? "软件编码 (CPU 回退)" : "-");

    public double CurrentFps
    {
        get
        {
            var s = _clock.Elapsed.TotalSeconds;
            return s > 0.5 ? _framesWritten / s : 0;
        }
    }

    /// <summary>Raised (on a worker thread) when recording stops; argument is the file path (or null on failure).</summary>
    public event Action<string?>? Stopped;

    /// <summary>Raised (on a worker thread) after a replay clip was saved; argument is the file path (or null on failure).</summary>
    public event Action<string?>? ReplaySaved;

    /// <summary>Raised when replay buffering ends (user stop, error or source closed).</summary>
    public event Action? ReplayStopped;

    public Recorder(D3DContext d3d)
    {
        _d3d = d3d;
        _deviceManager = d3d.CreateVideoDeviceManager();
    }

    public bool Start(IntPtr hwnd, AppConfig config) => StartInternal(CaptureTarget.FromWindow(hwnd), config, replay: false);

    /// <summary>Starts continuous buffering of the last N seconds (instant replay).</summary>
    public bool StartReplay(IntPtr hwnd, AppConfig config) => StartInternal(CaptureTarget.FromWindow(hwnd), config, replay: true);

    public bool Start(CaptureTarget target, AppConfig config) => StartInternal(target, config, replay: false);

    public bool StartReplay(CaptureTarget target, AppConfig config) => StartInternal(target, config, replay: true);

    private bool StartInternal(CaptureTarget target, AppConfig config, bool replay)
    {
        lock (_gate)
        {
            if (_running) return false;
            _config = config;
            _replayMode = replay;
            _pipelineReady = false;
            _replaySeconds = Math.Clamp(config.ReplaySeconds, 5, 300);
            _framesWritten = 0;
            _dropsLimiter = 0;
            _dropsEncoder = 0;
            _useCpuSamples = false;
            _actualCodec = NvencCodec.H264;
            LastSummary = null;
            _captureSrAnchor = long.MinValue;
            Array.Clear(_fpsBuckets);
            _frameTimesMs.Clear();
            _heldTime = long.MinValue;
            _frameLimiter = new FrameRateLimiter(config.Fps);
            _frameGrid = new FrameGrid(config.Fps);

            Directory.CreateDirectory(config.OutputDirectory);
            _filePath = replay ? "" : Path.Combine(config.OutputDirectory, $"Yomi_{DateTime.Now:yyyyMMdd_HHmmss}.mp4");
            CurrentFile = _filePath;

            _capture = new WgcCapture(_d3d, target, config.CaptureCursor)
            {
                UpdateInterval = ComputeUpdateInterval(target, config.Fps),
            };
            _capture.FrameArrived += OnFrame;
            _capture.SourceClosed += () => Stop();
            try
            {
                _capture.Start();
            }
            catch (Exception ex)
            {
                Logger.Error("Failed to start capture", ex);
                CleanupLocked();
                _replayMode = false;
                return false;
            }
            _running = true;
            Win32.BeginHighResolutionTimers();
            try
            {
                _previousLatencyMode = GCSettings.LatencyMode;
                GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;
            }
            catch { }
            Logger.Info(replay ? $"Replay buffering started ({_replaySeconds}s)" : $"Recording started -> {_filePath}");
            return true;
        }
    }

    /// <summary>
    /// Throttles how often WGC hands frames to the pool. WGC rounds the minimum
    /// interval up to whole display refresh periods, so asking for exactly the
    /// output interval makes a 144 Hz panel drop to 48 fps (every 3rd refresh)
    /// when 60 fps is wanted - fewer real frames than the recording needs, with
    /// the rest duplicated (the "jerky/ghosting" symptom). Picking k = floor(refresh
    /// / fps) refresh periods, with half a period of margin, yields a capture
    /// rate just above the target: 144 Hz@60 -> 72, 165 Hz@80 -> 82.5, 240 Hz@60
    /// -> 60. The frame limiter still selects exact output frames. When the
    /// refresh rate is unknown, half the output interval is a safe fallback.
    /// </summary>
    private static TimeSpan ComputeUpdateInterval(CaptureTarget target, int fps)
    {
        var clamped = Math.Clamp(fps, 1, 240);
        var targetTicks = 10_000_000L / clamped;
        var refresh = Win32.GetDisplayRefreshRate(target);
        if (refresh <= 0) return TimeSpan.FromTicks(targetTicks / 2);
        var k = Math.Max(1, refresh / clamped);
        var intervalTicks = (long)((k - 0.5) * TimeSpan.TicksPerSecond / refresh);
        if (intervalTicks < 0) intervalTicks = 0;
        // Never set the floor above the target interval itself.
        intervalTicks = Math.Min(intervalTicks, targetTicks - 1);
        Logger.Info($"Display {refresh} Hz, target {clamped} fps -> WGC update interval {intervalTicks / 10_000.0:F1} ms");
        return TimeSpan.FromTicks(intervalTicks);
    }

    private void InitPipelineLocked(int width, int height)
    {
        var initSw = Stopwatch.StartNew();
        _converter = new Nv12Converter(_d3d.Device, _d3d.Context);
        _converter.EnsureSize(width, height);

        // The mixer is created first: whether it has a usable device decides if
        // the file gets an audio track at all. A machine without a playback or
        // capture device then records clean video instead of an empty track.
        _audio = CreateAudioLocked();
        var withAudio = _audio is not null;
        var separateAudio = _config.SeparateAudioTracks && !_replayMode;
        var fps = _config.Fps;
        var bitrate = _config.BitrateMbps * 1_000_000;

        // 1) Best: NVENC driven directly (bypasses the broken NVIDIA MFT on Optimus).
        // The codec is chosen from the probe: auto = most efficient supported here.
        var requestedCodec = CodecProbe.EffectiveCodec(_config.Codec);
        _nvenc = NvencEncoder.TryCreate(_d3d, _converter.Width, _converter.Height, fps, bitrate,
            requestedCodec, out var actualCodec);
        if (_nvenc is not null)
        {
            _actualCodec = actualCodec;
            try
            {
                var writer = new MfWriter(_filePath, null, _converter.Width, _converter.Height, fps, bitrate,
                    withAudio, encodedVideoType: MediaTypes.EncodedVideo(actualCodec.ToMp4Subtype(),
                        _converter.Width, _converter.Height, fps, bitrate, _nvenc.SequenceHeader),
                    separateAudio: separateAudio);
                _writer = writer;
                // The muxer must never stall the capture thread: hand packets to
                // a dedicated writer thread through a bounded queue.
                StartMuxThread(writer);
                _nvenc.OutputSample += sample =>
                {
                    var queue = _writeQueue;
                    if (queue is null) return;
                    try
                    {
                        using var buffer = sample.ConvertToContiguousBuffer();
                        buffer.Lock(out var ptr, out _, out var length);
                        byte[] data;
                        try
                        {
                            data = new byte[length];
                            Marshal.Copy(ptr, data, 0, length);
                        }
                        finally
                        {
                            buffer.Unlock();
                        }
                        if (!queue.TryAdd(new VideoPacket(sample.SampleTime, sample.SampleDuration,
                                IsKeyframe(data), data), 1000))
                            Logger.Error("Mux queue stuck for 1 s (disk too slow), one encoded packet lost");
                    }
                    catch (InvalidOperationException)
                    {
                        // Queue completed during shutdown.
                    }
                    catch (Exception ex)
                    {
                        Logger.Error("Video packet enqueue failed", ex);
                    }
                };
            }
            catch (Exception ex)
            {
                Logger.Warn($"Mux-only writer for NVENC failed: {ex.Message}");
                _nvenc.Dispose();
                _nvenc = null;
                _writer = null;
                _actualCodec = NvencCodec.H264;
            }
        }

        // 2) Media Foundation hardware encoder MFT.
        if (_writer is null)
        {
            _h264 = HardwareH264Encoder.TryCreate(_d3d, _deviceManager, _converter.Width, _converter.Height, fps, bitrate);
            if (_h264 is not null)
            {
                _actualCodec = NvencCodec.H264;
                try
                {
                    var writer = new MfWriter(_filePath, null, _converter.Width, _converter.Height, fps, bitrate,
                        withAudio, encodedVideoType: _h264.OutputMediaType, separateAudio: separateAudio);
                    _writer = writer;
                    _h264.OutputSample += sample =>
                    {
                        try { writer.WriteVideo(sample); }
                        catch (Exception ex) { Logger.Error("Mux write failed", ex); }
                    };
                    _h264.FatalError += ex => Logger.Error("Hardware encoder failed", ex);
                }
                catch (Exception ex)
                {
                    Logger.Warn($"Mux-only writer for hardware MFT failed: {ex.Message}");
                    _h264.Dispose();
                    _h264 = null;
                    _writer = null;
                }
            }
        }

        // 3) Last resort: software encoder with CPU samples.
        if (_writer is null)
        {
            _useCpuSamples = true;
            _writer = new MfWriter(_filePath, null, _converter.Width, _converter.Height, fps, bitrate,
                withAudio, useCpuSamples: true, separateAudio: separateAudio);
            _nv12CpuBuffer = new byte[_converter.Width * _converter.Height * 3 / 2];
            Logger.Warn("Using software encoder fallback (higher CPU load)");
        }

        // Double-buffered NV12 texture that the encoder may hold while capture moves on.
        _heldTexture = _d3d.Device.CreateTexture2D(_converter.Nv12.Description);

        // Warm the audio devices up while the video clock is stopped, and clear
        // their buffers right before the shared clock starts: the first audio
        // sample and the first video frame then describe the same instant.
        _audio?.Prime();
        _clock.Restart();
        _audio?.Start(_clock);
        _pipelineReady = true;
        Logger.Info($"Pipeline ready in {initSw.ElapsedMilliseconds} ms (video clock and audio timeline start together)");
    }

    private void InitReplayPipelineLocked(int width, int height)
    {
        var initSw = Stopwatch.StartNew();
        _converter = new Nv12Converter(_d3d.Device, _d3d.Context);
        _converter.EnsureSize(width, height);
        var fps = _config.Fps;
        var bitrate = _config.BitrateMbps * 1_000_000;
        _audio = CreateAudioLocked();

        // Instant replay keeps only the encoded tail in memory - no file is opened.
        _ring = new PacketRing(_replaySeconds, (int)Math.Min(int.MaxValue, (long)bitrate / 8 * _replaySeconds * 3 / 2));

        var requestedCodec = CodecProbe.EffectiveCodec(_config.Codec);
        _nvenc = NvencEncoder.TryCreate(_d3d, _converter.Width, _converter.Height, fps, bitrate,
            requestedCodec, out _actualCodec);
        if (_nvenc is not null)
        {
            _encodedMediaType = MediaTypes.EncodedVideo(_actualCodec.ToMp4Subtype(),
                _converter.Width, _converter.Height, fps, bitrate, _nvenc.SequenceHeader);
            _nvenc.OutputSample += OnEncodedForReplay;
        }
        else
        {
            _h264 = HardwareH264Encoder.TryCreate(_d3d, _deviceManager, _converter.Width, _converter.Height, fps, bitrate);
            if (_h264 is null)
                throw new InvalidOperationException("回放缓冲需要可用的硬件编码器(此电脑不可用)");
            _actualCodec = NvencCodec.H264;
            _encodedMediaType = MediaFactory.MFCreateMediaType();
            _h264.OutputMediaType.CopyAllItems(_encodedMediaType);
            _h264.OutputSample += OnEncodedForReplay;
            _h264.FatalError += ex => Logger.Error("Hardware encoder failed (replay)", ex);
        }

        _heldTexture = _d3d.Device.CreateTexture2D(_converter.Nv12.Description);
        _audio?.Prime();
        _clock.Restart();
        _audio?.Start(_clock);
        _pipelineReady = true;
        Logger.Info($"Replay pipeline ready in {initSw.ElapsedMilliseconds} ms (video clock and audio timeline start together)");
    }

    /// <summary>
    /// Opens the audio capture devices. Returns null when nothing could be
    /// captured (no device at all), so the caller can skip the audio track
    /// entirely instead of muxing silence forever.
    /// </summary>
    private AudioMixer? CreateAudioLocked()
    {
        if (!_config.CaptureGameAudio && !_config.CaptureMic) return null;
        // The replay ring holds one mixed track, so replay buffering never splits.
        var separate = _config.SeparateAudioTracks && !_replayMode;
        var mixer = new AudioMixer(_config.CaptureGameAudio, _config.CaptureMic,
            _config.GameVolume, _config.MicVolume, separate,
            (track, pcm, count, time, duration) =>
            {
                if (_replayMode)
                {
                    if (track != 0) return;
                    var ring = _ring;
                    if (ring is null || count <= 0) return;
                    var copy = new byte[count];
                    Buffer.BlockCopy(pcm, 0, copy, 0, count);
                    ring.AddAudio(new AudioChunk(time, duration, copy));
                    return;
                }
                try { _writer?.WriteAudio(track, pcm, count, time, duration); }
                catch (Exception ex) { Logger.Error("Audio write failed", ex); }
            });
        if (mixer.HasAnySource) return mixer;
        Logger.Warn("No audio capture device available: recording without an audio track");
        mixer.Dispose();
        return null;
    }

    private void OnEncodedForReplay(IMFSample sample)
    {
        try
        {
            using var buffer = sample.ConvertToContiguousBuffer();
            buffer.Lock(out var ptr, out _, out var length);
            byte[] data;
            try
            {
                data = new byte[length];
                Marshal.Copy(ptr, data, 0, length);
            }
            finally
            {
                buffer.Unlock();
            }
            _ring?.AddVideo(new VideoPacket(sample.SampleTime, sample.SampleDuration, IsKeyframe(data), data));
        }
        catch (Exception ex)
        {
            Logger.Error("Replay packet capture failed", ex);
        }
    }

    private bool IsKeyframe(byte[] data)
    {
        if (_actualCodec == NvencCodec.Hevc)
            return NalScan.HevcContains(data, 19) || NalScan.HevcContains(data, 20);
        return NalScan.H264Contains(data, 5);
    }

    /// <summary>Saves the buffered tail as a clip (runs on a worker thread).</summary>
    public void SaveReplay()
    {
        (List<VideoPacket> Video, List<AudioChunk> Audio, long Start)? snapshot;
        IMFMediaType? type = null;
        int width, height, fps, bitrate;
        bool withAudio;
        string directory;

        lock (_gate)
        {
            if (!_replayMode || _ring is null || _encodedMediaType is null || _converter is null) return;

            // Make sure the most recent captured frame is in the ring: the held
            // frame is normally delivered when the *next* frame arrives, which
            // may not have happened yet (e.g. a static scene).
            if (_heldTexture is not null && _heldTime != long.MinValue)
            {
                try
                {
                    var (time, duration) = _frameGrid.Advance(_heldTime + _frameGrid.Interval);
                    Deliver(_heldTexture, time, duration);
                    _heldTime = long.MinValue;
                }
                catch (Exception ex)
                {
                    Logger.Error("Flushing frame before replay save failed", ex);
                }
            }

            snapshot = _ring.Snapshot();
            if (snapshot is null) return;
            type = MediaFactory.MFCreateMediaType();
            _encodedMediaType.CopyAllItems(type);
            width = _converter.Width;
            height = _converter.Height;
            fps = _config.Fps;
            bitrate = _config.BitrateMbps * 1_000_000;
            withAudio = (_config.CaptureGameAudio || _config.CaptureMic) && snapshot.Value.Audio.Count > 0;
            directory = _config.OutputDirectory;
        }

        if (snapshot is null)
        {
            // Nothing buffered yet: report it outside the lock so the UI can react.
            ReplaySaved?.Invoke(null);
            return;
        }

        var (video, audio, start) = snapshot.Value;
        var file = Path.Combine(directory, $"Yomi_Replay_{DateTime.Now:yyyyMMdd_HHmmss_fff}.mp4");
        Task task = null!;
        task = Task.Run(() =>
        {
            try
            {
                using var writer = new MfWriter(file, null, width, height, fps, bitrate, withAudio,
                    encodedVideoType: type);
                foreach (var packet in video)
                {
                    using var sample = CreateSampleFromPacket(packet, packet.Time - start);
                    writer.WriteVideo(sample);
                }
                foreach (var chunk in audio)
                {
                    writer.WriteAudio(chunk.Pcm, chunk.Pcm.Length, chunk.Time - start, chunk.Duration);
                }
                writer.Finish();
                Logger.Info($"Replay saved: {file} ({video.Count} video packets, {audio.Count} audio chunks)");
                ReplaySaved?.Invoke(file);
            }
            catch (Exception ex)
            {
                Logger.Error("Replay save failed", ex);
                ReplaySaved?.Invoke(null);
            }
            finally
            {
                type?.Dispose();
            }
        });
        lock (_saveTasks)
        {
            _saveTasks.RemoveAll(x => x.IsCompleted);
            _saveTasks.Add(task);
        }
    }

    private static IMFSample CreateSampleFromPacket(VideoPacket packet, long time)
    {
        using var buffer = MediaFactory.MFCreateMemoryBuffer(packet.Data.Length);
        buffer.Lock(out var ptr, out _, out _);
        Marshal.Copy(packet.Data, 0, ptr, packet.Data.Length);
        buffer.Unlock();
        buffer.CurrentLength = packet.Data.Length;

        var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        sample.SampleTime = time;
        sample.SampleDuration = packet.Duration;
        // Tell the MP4 muxer which samples are keyframes so it builds a real
        // stss sync-sample table; otherwise seeking has no index to jump to.
        if (packet.Keyframe) sample.Set(SampleAttributeKeys.CleanPoint, true);
        return sample;
    }

    private void StartMuxThread(MfWriter writer)
    {
        // Three seconds of encoded packets: enough to ride out a slow disk or a
        // Windows writeback spike without ever stalling the capture thread.
        _writeQueue = new BlockingCollection<VideoPacket>(Math.Max(32, _config.Fps * 3));
        var queue = _writeQueue;
        _writeThread = new Thread(() =>
        {
            foreach (var packet in queue.GetConsumingEnumerable())
            {
                try
                {
                    using var sample = CreateSampleFromPacket(packet, packet.Time);
                    writer.WriteVideo(sample);
                }
                catch (Exception ex)
                {
                    Logger.Error("Mux write failed", ex);
                }
            }
        })
        {
            IsBackground = true,
            Name = "Yomi mux",
        };
        _writeThread.Start();
    }

    private void StopMuxThread(BlockingCollection<VideoPacket>? queue, Thread? thread)
    {
        try { queue?.CompleteAdding(); } catch { }
        try { thread?.Join(3000); } catch { }
        queue?.Dispose();
    }

    private void OnFrame(ID3D11Texture2D texture, int width, int height, TimeSpan captureTime)
    {
        lock (_gate)
        {
            if (!_running) return;
            try
            {
                _frameTimer.Restart();
                var initializedNow = false;
                if (!_pipelineReady)
                {
                    if (_replayMode) InitReplayPipelineLocked(width, height);
                    else InitPipelineLocked(width, height);
                    initializedNow = true;
                }
                if (initializedNow)
                {
                    // The frame that triggered initialisation (and anything the
                    // pool queued while the pipeline was being built) was
                    // captured before the shared clock existed. Drop the queued
                    // ones, keep this frame as grid frame 0 at clock ~0 (so a
                    // static window still records), and do not use its stale
                    // compositor timestamp as the anchor: the next fresh frame
                    // anchors to the shared clock instead.
                    _capture?.DiscardPending();
                    _captureSrAnchor = long.MinValue;
                    _heldTime = long.MinValue;
                    _frameLimiter = new FrameRateLimiter(_config.Fps);
                    _frameGrid = new FrameGrid(_config.Fps);
                }

                // Prefer the compositor timestamp of the frame over our callback
                // arrival time: encoder stalls then no longer distort frame timing.
                var arrival = _clock.ElapsedTicks * 10_000_000L / Stopwatch.Frequency;
                var t = arrival;
                if (captureTime != TimeSpan.Zero && !initializedNow)
                {
                    var sr = captureTime.Ticks;
                    if (_captureSrAnchor == long.MinValue)
                    {
                        _captureSrAnchor = sr;
                        _captureQpcAnchor = arrival;
                    }
                    t = _captureQpcAnchor + (sr - _captureSrAnchor);
                }

                if (!_frameLimiter.ShouldAccept(t))
                {
                    _dropsLimiter++;
                    return;
                }

                _converter!.Convert(texture);

                if (_heldTime != long.MinValue)
                {
                    // Snap every frame duration to a whole number of output-frame
                    // intervals. Raw arrival deltas are bursty (10 ms, 4 ms, 21 ms...)
                    // and make playback look choppy even when no frame is lost.
                    var (time, duration) = _frameGrid.Advance(t);
                    DeliverGrid(_heldTexture!, time, duration);
                }

                var bucket = (int)(t / 10_000_000L);
                if ((uint)bucket < (uint)_fpsBuckets.Length) _fpsBuckets[bucket]++;

                _d3d.Context.CopyResource(_heldTexture!, _converter.Nv12);
                _heldTime = t;

                _frameTimer.Stop();
                if (_frameTimesMs.Count < 8192) _frameTimesMs.Add(_frameTimer.Elapsed.TotalMilliseconds);
            }
            catch (Exception ex)
            {
                Logger.Error("Recording pipeline failed", ex);
                _running = false;
                // Finalize from a pool thread: Stop() must not run on the capture
                // thread (it joins it), and the UI must reset itself.
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { Stop(); }
                    catch (Exception stopEx) { Logger.Error("Auto-stop failed", stopEx); }
                });
            }
        }
    }

    /// <summary>
    /// Writes a frame covering <paramref name="duration"/> on the output grid.
    /// A gap of several output intervals is covered by at most a few repeated
    /// frames plus one stretched sample: repeated frames carry identical pixels,
    /// so encoding thirty copies costs encoder time and GPU power for nothing.
    /// </summary>
    private void DeliverGrid(ID3D11Texture2D texture, long time, long duration)
    {
        var interval = _frameGrid.Interval;
        var count = Math.Max(1, duration / interval);
        const int maxDuplicates = 3; // the rest becomes one stretched sample
        var duplicates = Math.Min(count, maxDuplicates);
        for (var i = 0; i < duplicates; i++)
            Deliver(texture, time + i * interval, interval);
        var rest = duration - duplicates * interval;
        if (rest <= 0) return;
        // Keep one sample from covering seconds of a static screen: it plays back
        // identically, but very long frame durations upset some editors/players.
        var maxStretch = interval * 30; // 0.5 s at 60 fps
        var pieces = Math.Max(1, (rest + maxStretch - 1) / maxStretch);
        var piece = rest / pieces;
        for (var i = 0; i < pieces; i++)
        {
            var length = i == pieces - 1 ? rest - piece * (pieces - 1) : piece;
            Deliver(texture, time + duplicates * interval + i * piece, length);
        }
    }

    private void Deliver(ID3D11Texture2D texture, long time, long duration)
    {
        if (_nvenc is not null)
        {
            _nvenc.Encode(texture, time, duration);
            _framesWritten++;
        }
        else if (_h264 is not null)
        {
            var sample = MfWriter.CreateVideoSample(texture, time, duration);
            if (_h264.Submit(sample))
            {
                _framesWritten++;
            }
            else
            {
                _dropsEncoder++;
                sample.Dispose();
            }
        }
        else if (_useCpuSamples)
        {
            var length = _converter!.ReadNv12(texture, _nv12CpuBuffer!);
            using var sample = MfWriter.CreateCpuVideoSample(_nv12CpuBuffer!, length, time, duration);
            _writer!.WriteVideo(sample);
            _framesWritten++;
        }
        else
        {
            using var sample = MfWriter.CreateVideoSample(texture, time, duration);
            _writer!.WriteVideo(sample);
            _framesWritten++;
        }
    }

    public void Stop()
    {
        WgcCapture? capture;
        AudioMixer? audio;
        MfWriter? writer;
        HardwareH264Encoder? h264;
        NvencEncoder? nvenc;
        ID3D11Texture2D? held;
        IMFMediaType? encodedType;
        BlockingCollection<VideoPacket>? writeQueue;
        Thread? writeThread;

        lock (_gate)
        {
            if (!_running && _writer is null) return;
            _running = false;

            // Flush the last held frame while every component is still alive,
            // filling the grid up to now so the video track spans the whole clip.
            if (_heldTexture is not null && _heldTime != long.MinValue)
            {
                try
                {
                    var now = _clock.ElapsedTicks * 10_000_000L / Stopwatch.Frequency;
                    var duration = Math.Max(_frameGrid.Interval, now - _frameGrid.NextTime);
                    DeliverGrid(_heldTexture, _frameGrid.NextTime, duration);
                }
                catch (Exception ex) { Logger.Error("Flushing last video frame failed", ex); }
            }
            _heldTime = long.MinValue;

            capture = _capture;
            audio = _audio;
            writer = _writer;
            h264 = _h264;
            nvenc = _nvenc;
            held = _heldTexture;
            encodedType = _encodedMediaType;
            writeQueue = _writeQueue;
            writeThread = _writeThread;
            _capture = null;
            _audio = null;
            _writer = null;
            _h264 = null;
            _nvenc = null;
            _heldTexture = null;
            _encodedMediaType = null;
            _writeQueue = null;
            _writeThread = null;
            _ring = null;
            _pipelineReady = false;
        }

        try { capture?.Stop(); } catch (Exception ex) { Logger.Error("Capture stop failed", ex); }
        capture?.Dispose();

        // Wait for the encoder to emit everything before closing the muxer.
        try { h264?.Drain(); } catch (Exception ex) { Logger.Error("Encoder drain failed", ex); }
        try { h264?.Dispose(); } catch (Exception ex) { Logger.Error("Encoder dispose failed", ex); }
        try { nvenc?.Dispose(); } catch (Exception ex) { Logger.Error("NVENC dispose failed", ex); }
        try { held?.Dispose(); } catch { }
        try { encodedType?.Dispose(); } catch { }

        // Drain the mux queue before finalizing the file.
        StopMuxThread(writeQueue, writeThread);

        try { audio?.Stop(); audio?.Dispose(); } catch (Exception ex) { Logger.Error("Audio stop failed", ex); }

        try
        {
            writer?.Finish();
            writer?.Dispose();
        }
        catch (Exception ex) { Logger.Error("Finalizing file failed", ex); }

        _converter?.Dispose();
        _converter = null;
        try { GCSettings.LatencyMode = _previousLatencyMode; } catch { }
        Win32.EndHighResolutionTimers();

        try
        {
            // Force a collection so the numbers reflect retained resources,
            // not COM wrappers still waiting for finalization.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            using var proc = Process.GetCurrentProcess();
            proc.Refresh();
            Logger.Info($"Process: workingSet={proc.WorkingSet64 / 1024 / 1024}MB gcHeap={GC.GetTotalMemory(false) / 1024 / 1024}MB handles={proc.HandleCount} threads={proc.Threads.Count}");
        }
        catch { }

        if (_replayMode)
        {
            Logger.Info($"Replay buffering stopped ({_framesWritten} frames, {FramesDropped} dropped)");
            _replayMode = false;
            ReplayStopped?.Invoke();
            return;
        }

        var fileBytes = 0L;
        try { if (File.Exists(CurrentFile)) fileBytes = new FileInfo(CurrentFile).Length; } catch { }
        var avgMbps = _clock.Elapsed.TotalSeconds > 0.1
            ? fileBytes * 8.0 / _clock.Elapsed.TotalSeconds / 1_000_000.0
            : 0;
        LastSummary = $"{FormatDuration(_clock.Elapsed)} · {FormatSize(fileBytes)} · 平均 {avgMbps:F1} Mbps · 丢帧 {FramesDropped}";
        Logger.Info($"Recording stopped ({_framesWritten} frames, {FramesDropped} dropped ({_dropsLimiter} fps-limit, {_dropsEncoder} encoder), {_clock.Elapsed.TotalSeconds:F1}s, avg {CurrentFps:F1} fps, {FormatSize(fileBytes)}, {avgMbps:F1} Mbps) -> {CurrentFile}");
        var seconds = (int)_clock.Elapsed.TotalSeconds + 1;
        var buckets = _fpsBuckets.Take(Math.Min(seconds, _fpsBuckets.Length)).Where(b => b > 0).ToArray();
        if (buckets.Length > 0)
            Logger.Info($"Capture fps per second: min={buckets.Min()} avg={buckets.Average():F1} max={buckets.Max()} (n={buckets.Length}s)");
        if (_frameTimesMs.Count > 0)
        {
            var sorted = _frameTimesMs.OrderBy(x => x).ToArray();
            var p99 = sorted[Math.Clamp((int)(sorted.Length * 0.99) - 1, 0, sorted.Length - 1)];
            Logger.Info($"Frame processing: avg={_frameTimesMs.Average():F2}ms p99={p99:F2}ms max={sorted[^1]:F2}ms (n={sorted.Length})");
        }
        Stopped?.Invoke(CurrentFile);
    }

    private static string FormatDuration(TimeSpan span) =>
        span.TotalHours >= 1 ? $"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}" : $"{span.Minutes:00}:{span.Seconds:00}";

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024 * 1024):F2} GB",
        >= 1024L * 1024 => $"{bytes / (1024.0 * 1024):F1} MB",
        _ => $"{bytes / 1024.0:F0} KB",
    };

    private void CleanupLocked()
    {
        _capture?.Dispose();
        _capture = null;
        _converter?.Dispose();
        _converter = null;
        _writer?.Dispose();
        _writer = null;
        _h264?.Dispose();
        _h264 = null;
        _nvenc?.Dispose();
        _nvenc = null;
        _heldTexture?.Dispose();
        _heldTexture = null;
        try
        {
            _writeQueue?.CompleteAdding();
            _writeThread?.Join(1000);
        }
        catch { }
        _writeQueue?.Dispose();
        _writeQueue = null;
        _writeThread = null;
    }

    public void Dispose()
    {
        Stop();
        // Let any in-flight replay save finish writing before the process exits.
        try
        {
            Task[] pending;
            lock (_saveTasks) pending = _saveTasks.ToArray();
            Task.WaitAll(pending, 10_000);
        }
        catch (Exception ex) { Logger.Warn("Waiting for replay saves failed: " + ex.Message); }
        _deviceManager.Dispose();
    }
}

