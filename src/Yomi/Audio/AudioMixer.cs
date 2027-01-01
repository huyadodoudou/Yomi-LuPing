using Yomi.Core;
using Yomi.Media;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Yomi.Audio;

/// <summary>
/// Captures game audio (WASAPI loopback) and microphone, mixes them on a
/// 10-ms wall-clock cadence and emits 48 kHz stereo PCM16 for the muxer.
/// A wall-clock cadence means silence is inserted when nothing plays, which
/// keeps audio and video in sync even during quiet moments.
/// </summary>
public sealed class AudioMixer : IDisposable
{
    private const int SampleRate = MfWriter.AudioSampleRate;
    private const int Channels = MfWriter.AudioChannels;
    private const int ChunkFrames = 480; // 10 ms

    private WasapiLoopbackCapture? _gameCapture;
    private WasapiCapture? _micCapture;
    private BufferedWaveProvider? _gameBuffer;
    private BufferedWaveProvider? _micBuffer;
    private ISampleProvider? _gameChain;
    private ISampleProvider? _micChain;
    private readonly Action<int, byte[], int, long, long> _writePcm;
    private readonly float _gameVolume;
    private readonly float _micVolume;
    private readonly bool _separate;
    private readonly bool _wantGame;
    private readonly bool _wantMic;
    private int _gameReopening;
    private int _micReopening;
    private volatile bool _disposed;

    private readonly object _gate = new();
    private readonly FloatRing _gameQueue = new(8192);
    private readonly FloatRing _micQueue = new(8192);
    private long _timestampOrigin;
    private long _lastAudioTime = long.MinValue;
    /// <summary>Smoothed capture-to-stamp delay, in sample frames (-1 = unset).</summary>
    private long _depthSmoothFrames = -1;
    private readonly System.Diagnostics.Stopwatch _clock = new();
    private Thread? _thread;
    private volatile bool _running;
    private long _writtenFrames;
    private float[] _mixBuffer = new float[ChunkFrames * Channels];
    private byte[] _pcmBuffer = new byte[ChunkFrames * Channels * 2];
    private float[] _gameBufferFloats = new float[ChunkFrames * Channels];
    private float[] _micBufferFloats = new float[ChunkFrames * Channels];
    private byte[] _gamePcmBuffer = new byte[ChunkFrames * Channels * 2];
    private byte[] _micPcmBuffer = new byte[ChunkFrames * Channels * 2];
    /// <summary>Scratch buffers for the device callbacks; one each so the two
    /// capture threads never share one, and no allocation happens per callback.</summary>
    private readonly float[] _gamePumpBuffer = new float[4096];
    private readonly float[] _micPumpBuffer = new float[4096];

    /// <summary>
    /// True when at least one capture device opened. A machine with no playback
    /// device (or no microphone) should produce a video-only file instead of an
    /// empty audio track that some players refuse to play.
    /// </summary>
    public bool HasAnySource => _gameCapture is not null || _micCapture is not null;

    /// <summary>
    /// <paramref name="separate"/> = emit game and mic as two independent tracks
    /// (each scaled by its own volume) instead of one mixed track.
    /// </summary>
    public AudioMixer(bool captureGameAudio, bool captureMic, float gameVolume, float micVolume,
        bool separate, Action<int, byte[], int, long, long> writePcm)
    {
        _writePcm = writePcm;
        _gameVolume = gameVolume;
        _micVolume = micVolume;
        _separate = separate;
        _wantGame = captureGameAudio;
        _wantMic = captureMic;

        if (_wantGame) TryOpenGame();
        if (_wantMic) TryOpenMic();
    }

    private bool TryOpenGame()
    {
        try
        {
            var capture = new WasapiLoopbackCapture();
            var buffer = new BufferedWaveProvider(capture.WaveFormat)
            {
                DiscardOnBufferOverflow = true,
                BufferDuration = TimeSpan.FromSeconds(2),
                ReadFully = false,
            };
            var chain = BuildChain(buffer);
            capture.DataAvailable += (_, e) =>
            {
                try
                {
                    buffer.AddSamples(e.Buffer, 0, e.BytesRecorded);
                    Pump(chain, buffer, _gameQueue, _gamePumpBuffer);
                }
                catch (Exception ex) { Logger.Error("Game audio pump failed", ex); }
            };
            capture.RecordingStopped += (_, e) =>
            {
                if (e.Exception is not null)
                    Logger.Warn("Game audio capture stopped: " + e.Exception.Message);
                ScheduleReopen(isGame: true);
            };
            _gameCapture = capture;
            _gameBuffer = buffer;
            _gameChain = chain;
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error("Game audio capture unavailable", ex);
            return false;
        }
    }

    private bool TryOpenMic()
    {
        try
        {
            var capture = new WasapiCapture();
            var buffer = new BufferedWaveProvider(capture.WaveFormat)
            {
                DiscardOnBufferOverflow = true,
                BufferDuration = TimeSpan.FromSeconds(2),
                ReadFully = false,
            };
            var chain = BuildChain(buffer);
            capture.DataAvailable += (_, e) =>
            {
                try
                {
                    buffer.AddSamples(e.Buffer, 0, e.BytesRecorded);
                    Pump(chain, buffer, _micQueue, _micPumpBuffer);
                }
                catch (Exception ex) { Logger.Error("Mic audio pump failed", ex); }
            };
            capture.RecordingStopped += (_, e) =>
            {
                if (e.Exception is not null)
                    Logger.Warn("Microphone capture stopped: " + e.Exception.Message);
                ScheduleReopen(isGame: false);
            };
            _micCapture = capture;
            _micBuffer = buffer;
            _micChain = chain;
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error("Microphone capture unavailable", ex);
            return false;
        }
    }

    /// <summary>
    /// Called when a capture device stops while recording (unplugged headset,
    /// switched default output device...). The dead device is dropped and a new
    /// capture is opened on whatever the current default device is, retrying
    /// until one works: the recording continues instead of losing all sound.
    /// </summary>
    private void ScheduleReopen(bool isGame)
    {
        if (!_running || _disposed) return;
        if (isGame)
        {
            if (Interlocked.Exchange(ref _gameReopening, 1) != 0) return;
        }
        else
        {
            if (Interlocked.Exchange(ref _micReopening, 1) != 0) return;
        }
        Task.Run(() => ReopenLoop(isGame));
    }

    private void ReopenLoop(bool isGame)
    {
        try
        {
            Logger.Warn(isGame
                ? "Game audio device lost; reopening capture on the current default device"
                : "Microphone device lost; reopening capture on the current default device");

            if (isGame) CloseGame();
            else CloseMic();

            var attempts = 0;
            while (_running && !_disposed)
            {
                bool opened;
                if (isGame)
                {
                    opened = TryOpenGame();
                    if (opened)
                    {
                        try { _gameCapture!.StartRecording(); }
                        catch (Exception ex)
                        {
                            Logger.Warn("Game audio reopen start failed: " + ex.Message);
                            CloseGame();
                            opened = false;
                        }
                    }
                }
                else
                {
                    opened = TryOpenMic();
                    if (opened)
                    {
                        try { _micCapture!.StartRecording(); }
                        catch (Exception ex)
                        {
                            Logger.Warn("Microphone reopen start failed: " + ex.Message);
                            CloseMic();
                            opened = false;
                        }
                    }
                }
                if (opened)
                {
                    Logger.Info(isGame ? "Game audio capture reopened" : "Microphone capture reopened");
                    return;
                }
                attempts++;
                if (attempts == 1)
                    Logger.Warn(isGame
                        ? "No playback device available yet; will keep retrying"
                        : "No microphone available yet; will keep retrying");
                Thread.Sleep(attempts < 3 ? 1000 : 3000);
            }
        }
        catch (Exception ex) { Logger.Error("Audio device reopen failed", ex); }
        finally
        {
            if (isGame) Interlocked.Exchange(ref _gameReopening, 0);
            else Interlocked.Exchange(ref _micReopening, 0);
        }
    }

    private void CloseGame()
    {
        var capture = _gameCapture;
        _gameCapture = null;
        _gameBuffer = null;
        _gameChain = null;
        try { capture?.StopRecording(); } catch { }
        try { capture?.Dispose(); } catch { }
    }

    private void CloseMic()
    {
        var capture = _micCapture;
        _micCapture = null;
        _micBuffer = null;
        _micChain = null;
        try { capture?.StopRecording(); } catch { }
        try { capture?.Dispose(); } catch { }
    }

    /// <summary>48 kHz stereo float chain on top of a raw device buffer.</summary>
    private static ISampleProvider BuildChain(BufferedWaveProvider buffer)
    {
        ISampleProvider sp = buffer.ToSampleProvider();
        var channels = sp.WaveFormat.Channels;
        if (sp.WaveFormat.SampleRate != SampleRate)
            sp = new WdlResamplingSampleProvider(sp, SampleRate);
        if (channels == 1)
            sp = new MonoToStereoSampleProvider(sp);
        else if (channels > 2)
            sp = new DownmixToStereoSampleProvider(sp);
        return sp;
    }

    /// <summary>Cheap N-channel downmix: even channels to L, odd to R, normalized.</summary>
    private sealed class DownmixToStereoSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly int _inputChannels;
        private float[] _tmp = Array.Empty<float>();

        public DownmixToStereoSampleProvider(ISampleProvider source)
        {
            _source = source;
            _inputChannels = source.WaveFormat.Channels;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
        }

        public WaveFormat WaveFormat { get; }

        public int Read(float[] buffer, int offset, int count)
        {
            var frames = count / 2;
            if (_tmp.Length < frames * _inputChannels) _tmp = new float[frames * _inputChannels];
            var read = _source.Read(_tmp, 0, frames * _inputChannels);
            var got = read / _inputChannels;
            var pairs = Math.Max(1, _inputChannels / 2);
            for (var f = 0; f < got; f++)
            {
                float l = 0, r = 0;
                for (var c = 0; c < _inputChannels; c++)
                {
                    var v = _tmp[f * _inputChannels + c];
                    if ((c & 1) == 0) l += v; else r += v;
                }
                buffer[offset + f * 2] = l / pairs;
                buffer[offset + f * 2 + 1] = r / pairs;
            }
            return got * 2;
        }
    }

    private void Pump(ISampleProvider chain, BufferedWaveProvider buffer, FloatRing queue, float[] tmp)
    {
        try
        {
            while (buffer.BufferedBytes > 0)
            {
                var n = chain.Read(tmp, 0, tmp.Length);
                if (n <= 0) break;
                lock (_gate)
                {
                    // Bulk copy instead of one call per sample: this path runs
                    // on the WASAPI callback thread several hundred times a second.
                    queue.EnqueueRange(tmp, n);
                    // Never let a stalled writer grow the queue without bound.
                    var max = SampleRate * Channels * 5;
                    if (queue.Count > max) queue.DequeueMany(queue.Count - max);
                }
            }
        }
        catch (Exception ex) { Logger.Error("Audio pump failed", ex); }
    }

    /// <summary>
    /// Starts capturing. <paramref name="timeline"/> is the recorder's clock:
    /// because the device backlog is discarded after a short warm-up, the audio
    /// clock starts later than the video clock - timestamps are offset by that
    /// amount so sound and picture share one origin.
    /// </summary>
    public void Start(System.Diagnostics.Stopwatch? timeline = null)
    {
        _clock.Restart();
        _timestampOrigin = timeline is null
            ? 0
            : timeline.ElapsedTicks * 10_000_000L / System.Diagnostics.Stopwatch.Frequency;

        // Device buffers hold audio captured before we started timestamping, and
        // the loopback device needs a moment to spin up. Both are handled on the
        // mixer thread (not here): blocking the capture thread for 200 ms would
        // delay the first encoded frame, i.e. the start of the recording.
        _writtenFrames = 0;
        _lastAudioTime = long.MinValue;
        _depthSmoothFrames = -1;
        _running = true;

        // Devices can disappear between construction and start; recover the same
        // way as a device pulled out mid-recording.
        if (_wantGame && _gameCapture is null) TryOpenGame();
        if (_wantMic && _micCapture is null) TryOpenMic();
        try { _gameCapture?.StartRecording(); }
        catch (Exception ex)
        {
            Logger.Warn("Game audio start failed: " + ex.Message);
            ScheduleReopen(isGame: true);
        }
        try { _micCapture?.StartRecording(); }
        catch (Exception ex)
        {
            Logger.Warn("Microphone start failed: " + ex.Message);
            ScheduleReopen(isGame: false);
        }

        _thread = new Thread(MixerLoop) { IsBackground = true, Name = "Yomi audio mixer", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        Logger.Info(_separate ? "Audio mixer started (2 tracks: game / mic)" : "Audio mixer started");
    }

    private void MixerLoop()
    {
        // Warm-up: the device needs a moment to spin up, and its buffers hold
        // audio captured before we started timestamping. The discard happens
        // immediately before the first flush (not 200 ms earlier): otherwise
        // whatever arrived in that window is real audio that gets stamped into
        // the opening silence, which is exactly the "sound starts a bit late"
        // offset. Clearing right here means the first written chunk is genuinely
        // the first sample after warm-up, and the opening 200 ms is silence.
        var warmedUp = false;

        while (_running)
        {
            Thread.Sleep(warmedUp ? 10 : 200);
            lock (_gate)
            {
                if (!warmedUp)
                {
                    _gameBuffer?.ClearBuffer();
                    _micBuffer?.ClearBuffer();
                    _gameQueue.Clear();
                    _micQueue.Clear();
                    warmedUp = true;
                }
            }
            try { Flush(); } catch (Exception ex) { Logger.Error("Audio flush failed", ex); }
        }
        // Write out whatever was captured but not yet timestamped, so the
        // audio track does not end short of the video track.
        try { Flush(drain: true); } catch (Exception ex) { Logger.Error("Audio drain failed", ex); }
    }

    private void Flush(bool drain = false)
    {
        while (true)
        {
            long chunkStart;
            int chunk;
            long depthFrames;
            lock (_gate)
            {
                if (drain)
                {
                    // At stop, run the audio track up to the current clock time
                    // (filling with silence) so it ends with the video track
                    // instead of stopping wherever the last capture happened to be.
                    var stop = (long)(_clock.Elapsed.TotalSeconds * SampleRate);
                    if (_writtenFrames >= stop) break;
                }
                else
                {
                    var target = (long)(_clock.Elapsed.TotalSeconds * SampleRate);
                    if (target - _writtenFrames < ChunkFrames) break;
                }
                chunk = ChunkFrames;
                chunkStart = _writtenFrames;

                // Clock-drift control: the audio device clock and the system
                // clock run at slightly different rates. Keep each source queue
                // near a 100 ms target by dropping (or, when very deep, more)
                // excess samples - at most 2 % speed change, which is inaudible
                // but stops the offset from growing over a long recording.
                DropExcess(_gameQueue);
                DropExcess(_micQueue);
                depthFrames = _gameQueue.Count / Channels;

                for (var i = 0; i < chunk; i++)
                {
                    // Dequeue() returns 0 when a queue runs empty, which is the
                    // silence that keeps the timeline aligned with the video clock.
                    var gl = _gameQueue.Dequeue();
                    var gr = _gameQueue.Dequeue();
                    var ml = _micQueue.Dequeue();
                    var mr = _micQueue.Dequeue();
                    if (_separate)
                    {
                        _gameBufferFloats[i * 2] = Math.Clamp(gl * _gameVolume, -1f, 1f);
                        _gameBufferFloats[i * 2 + 1] = Math.Clamp(gr * _gameVolume, -1f, 1f);
                        _micBufferFloats[i * 2] = Math.Clamp(ml * _micVolume, -1f, 1f);
                        _micBufferFloats[i * 2 + 1] = Math.Clamp(mr * _micVolume, -1f, 1f);
                    }
                    else
                    {
                        _mixBuffer[i * 2] = Math.Clamp(gl * _gameVolume + ml * _micVolume, -1f, 1f);
                        _mixBuffer[i * 2 + 1] = Math.Clamp(gr * _gameVolume + mr * _micVolume, -1f, 1f);
                    }
                }
                _writtenFrames += chunk;
            }

            var count = chunk * Channels * 2;
            if (_separate)
            {
                ToPcm16(_gameBufferFloats, _gamePcmBuffer, chunk);
                ToPcm16(_micBufferFloats, _micPcmBuffer, chunk);
            }
            else
            {
                ToPcm16(_mixBuffer, _pcmBuffer, chunk);
            }

            // The content written now was captured roughly "queue depth" ago, so
            // it is stamped by its capture time instead of playback time. The
            // depth jitters by a few ms from chunk to chunk, and stamping the raw
            // value would make the audio timeline wobble - the classic "sound is
            // slightly out of sync" feel. Smooth it with a slow filter.
            _depthSmoothFrames = _depthSmoothFrames < 0
                ? depthFrames
                : (long)(_depthSmoothFrames * 0.9 + depthFrames * 0.1);
            var time = _timestampOrigin + (chunkStart - _depthSmoothFrames) * 10_000_000L / SampleRate;
            // A negative sample time is rejected by the MP4 muxer, which would
            // drop the opening chunks and make the sound start late. Clamp the
            // very first ones to zero instead and keep the rest monotonic.
            if (time < 0) time = 0;
            if (time <= _lastAudioTime) time = _lastAudioTime + 1;
            _lastAudioTime = time;
            var duration = chunk * 10_000_000L / SampleRate;
            // Both tracks are stamped with the same time/duration, so a player that
            // decodes them in parallel sees one shared audio timeline.
            if (_separate)
            {
                _writePcm(0, _gamePcmBuffer, count, time, duration);
                _writePcm(1, _micPcmBuffer, count, time, duration);
            }
            else
            {
                _writePcm(0, _pcmBuffer, count, time, duration);
            }
        }
    }

    /// <summary>Converts interleaved stereo float samples to the PCM16 the muxer expects.</summary>
    private static void ToPcm16(float[] source, byte[] target, int frames)
    {
        for (var i = 0; i < frames * Channels; i++)
        {
            var s = (short)Math.Clamp(source[i] * 32767f, short.MinValue, short.MaxValue);
            target[i * 2] = (byte)(s & 0xFF);
            target[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
        }
    }

    /// <summary>
    /// Keeps a stereo float queue near the 100 ms target by dropping excess
    /// samples. This absorbs the difference between the audio device clock and
    /// the system clock, which otherwise shifts A/V sync over long recordings.
    /// </summary>
    private static void DropExcess(FloatRing queue)
    {
        const int targetFrames = SampleRate / 10; // 100 ms
        var depthFrames = queue.Count / Channels;
        var error = depthFrames - targetFrames;
        if (error <= ChunkFrames / 4) return;
        // Shave at most a fraction of a chunk per tick so it stays inaudible.
        var drop = Math.Min(error, ChunkFrames / 8) * Channels;
        queue.DequeueMany(drop);
    }

    /// <summary>
    /// Allocation-free circular buffer of interleaved float samples. Replaces
    /// Queue&lt;float&gt; in the audio path: one array copy per WASAPI callback
    /// instead of one call per sample, and no resize churn once warmed up.
    /// </summary>
    private sealed class FloatRing
    {
        private float[] _data;
        private int _mask;
        private int _head;
        private int _count;

        public FloatRing(int initialCapacity)
        {
            var capacity = 16;
            while (capacity < initialCapacity) capacity <<= 1;
            _data = new float[capacity];
            _mask = capacity - 1;
        }

        public int Count => _count;

        public void Clear()
        {
            _head = 0;
            _count = 0;
        }

        public void EnqueueRange(float[] source, int count)
        {
            if (count <= 0) return;
            EnsureCapacity(_count + count);
            var tail = (_head + _count) & _mask;
            var first = Math.Min(count, _data.Length - tail);
            Array.Copy(source, 0, _data, tail, first);
            if (first < count) Array.Copy(source, first, _data, 0, count - first);
            _count += count;
        }

        public float Dequeue()
        {
            if (_count == 0) return 0f;
            var value = _data[_head];
            _head = (_head + 1) & _mask;
            _count--;
            return value;
        }

        public void DequeueMany(int count)
        {
            if (count <= 0) return;
            if (count > _count) count = _count;
            _head = (_head + count) & _mask;
            _count -= count;
        }

        private void EnsureCapacity(int needed)
        {
            if (needed <= _data.Length) return;
            var capacity = _data.Length;
            while (capacity < needed) capacity <<= 1;
            var next = new float[capacity];
            if (_count > 0)
            {
                var first = Math.Min(_count, _data.Length - _head);
                Array.Copy(_data, _head, next, 0, first);
                if (first < _count) Array.Copy(_data, 0, next, first, _count - first);
            }
            _data = next;
            _mask = capacity - 1;
            _head = 0;
        }
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        try { _gameCapture?.StopRecording(); } catch { }
        try { _micCapture?.StopRecording(); } catch { }
        _thread?.Join(1000);
        _thread = null;
        Logger.Info($"Audio mixer stopped (written={_writtenFrames * 1000 / SampleRate}ms, " +
                    $"queued game={_gameQueue.Count / Channels * 1000 / SampleRate}ms mic={_micQueue.Count / Channels * 1000 / SampleRate}ms)");
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
        CloseGame();
        CloseMic();
    }
}

