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
    private bool _gameStarted;
    private bool _micStarted;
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
            TuneCaptureBuffer(capture);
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
            TuneCaptureBuffer(capture);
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
    /// NAudio's WasapiCapture defaults to a 100 ms polling buffer, so callbacks
    /// arrive as 100 ms blocks. That adds up to 100 ms of latency and a
    /// 0..100 ms sawtooth for the timestamp compensation to fight. 20 ms is
    /// still comfortably above the shared-mode device period (10 ms) but cuts
    /// both latency and chunking jitter by five times.
    /// </summary>
    private static void TuneCaptureBuffer(WasapiCapture capture)
    {
        try
        {
            var field = typeof(WasapiCapture).GetField("audioBufferMillisecondsLength",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (field is not null && field.FieldType == typeof(int))
                field.SetValue(capture, 20);
        }
        catch (Exception ex) { Logger.Warn("Could not shorten audio capture buffer: " + ex.Message); }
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
                        try { _gameCapture!.StartRecording(); _gameStarted = true; }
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
                        try { _micCapture!.StartRecording(); _micStarted = true; }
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
        _gameStarted = false;
        try { capture?.StopRecording(); } catch { }
        try { capture?.Dispose(); } catch { }
    }

    private void CloseMic()
    {
        var capture = _micCapture;
        _micCapture = null;
        _micBuffer = null;
        _micChain = null;
        _micStarted = false;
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
    /// Starts the audio devices and lets them spin up (2 s max), then throws
    /// away everything they buffered. Called before the recorder starts its
    /// shared clock, so the first sample written after Start() was captured
    /// after that clock began - the same instant as the first video frame.
    /// </summary>
    public void Prime()
    {
        if (_disposed) return;
        if (_wantGame && _gameCapture is null) TryOpenGame();
        if (_wantMic && _micCapture is null) TryOpenMic();
        if (_wantGame && !_gameStarted && _gameCapture is not null)
        {
            try { _gameCapture.StartRecording(); _gameStarted = true; }
            catch (Exception ex) { Logger.Warn("Game audio prime failed: " + ex.Message); }
        }
        if (_wantMic && !_micStarted && _micCapture is not null)
        {
            try { _micCapture.StartRecording(); _micStarted = true; }
            catch (Exception ex) { Logger.Warn("Microphone prime failed: " + ex.Message); }
        }
        if (!_gameStarted && !_micStarted) return;
        Thread.Sleep(200);
        lock (_gate)
        {
            _gameBuffer?.ClearBuffer();
            _micBuffer?.ClearBuffer();
            _gameQueue.Clear();
            _micQueue.Clear();
        }
    }

    /// <summary>
    /// Starts the mixer thread and timestamps. The caller has already
    /// restarted the video clock, so both timelines share origin 0.
    /// </summary>
    public void Start(System.Diagnostics.Stopwatch? timeline = null)
    {
        _clock.Restart();
        _timestampOrigin = timeline is null
            ? 0
            : timeline.ElapsedTicks * 10_000_000L / System.Diagnostics.Stopwatch.Frequency;

        _writtenFrames = 0;
        _lastAudioTime = long.MinValue;
        _depthSmoothFrames = -1;
        _running = true;

        // Devices can disappear between construction/prime and start; recover
        // the same way as a device pulled out mid-recording.
        if (_wantGame && _gameCapture is null) TryOpenGame();
        if (_wantMic && _micCapture is null) TryOpenMic();
        if (_wantGame && !_gameStarted && _gameCapture is not null)
        {
            try { _gameCapture.StartRecording(); _gameStarted = true; }
            catch (Exception ex)
            {
                Logger.Warn("Game audio start failed: " + ex.Message);
                ScheduleReopen(isGame: true);
            }
        }
        if (_wantMic && !_micStarted && _micCapture is not null)
        {
            try { _micCapture.StartRecording(); _micStarted = true; }
            catch (Exception ex)
            {
                Logger.Warn("Microphone start failed: " + ex.Message);
                ScheduleReopen(isGame: false);
            }
        }
        if (_wantGame && !_gameStarted && _gameCapture is not null) ScheduleReopen(isGame: true);
        if (_wantMic && !_micStarted && _micCapture is not null) ScheduleReopen(isGame: false);

        _thread = new Thread(MixerLoop) { IsBackground = true, Name = "Yomi audio mixer", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        Logger.Info(_separate ? "Audio mixer started (2 tracks: game / mic)" : "Audio mixer started");
    }

    private void MixerLoop()
    {
        while (_running)
        {
            Thread.Sleep(10);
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
                // near a 40 ms target by dropping (or, when very deep, more)
                // excess samples - at most 2 % speed change, which is inaudible
                // but stops the offset from growing over a long recording.
                DropExcess(_gameQueue);
                DropExcess(_micQueue);
                // Use the deeper source so a mic-only recording also subtracts
                // its capture-buffer latency instead of stamping late.
                depthFrames = Math.Max(_gameQueue.Count, _micQueue.Count) / Channels;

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
            var duration = chunk * 10_000_000L / SampleRate;
            // A negative sample time is rejected by the MP4 muxer, which would
            // drop the opening chunks and make the sound start late. Clamp the
            // very first ones to zero. Chunks must also not overlap: stamping
            // two chunks at nearly the same time compresses their playback and
            // is audible. Keep them contiguous instead.
            if (time < 0) time = 0;
            if (_lastAudioTime != long.MinValue && time < _lastAudioTime + duration)
                time = _lastAudioTime + duration;
            _lastAudioTime = time;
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
    /// Keeps a stereo float queue near a 40 ms target (capture buffer is 20 ms)
    /// by dropping excess samples. This absorbs the difference between the
    /// audio device clock and the system clock, which otherwise shifts A/V sync
    /// over long recordings, while keeping latency low.
    /// </summary>
    private static void DropExcess(FloatRing queue)
    {
        const int targetFrames = SampleRate * 40 / 1000; // 40 ms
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
        _gameStarted = false;
        _micStarted = false;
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

