using System.Runtime.InteropServices;
using Yomi.Core;
using Yomi.Graphics;
using SharpGen.Runtime;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;

namespace Yomi.Media;

/// <summary>
/// Drives a hardware H.264 encoder MFT directly (NVENC, AMF or Quick Sync via
/// Media Foundation) and emits compressed samples to a muxer.
///
/// We talk to the encoder ourselves instead of letting the SinkWriter pick one,
/// because the SinkWriter can select an encoder that does not belong to the
/// active GPU. Encoders are asynchronous MFTs, so a dedicated thread pumps the
/// METransformNeedInput / METransformHaveOutput events - the same design OBS uses.
/// </summary>
public sealed class HardwareH264Encoder : IDisposable
{
    private const int MfEventFlagNoWait = 1;
    private const int MfENoEventsAvailable = unchecked((int)0xC00D3E80);
    private const int MfErrTransformNeedMoreInput = unchecked((int)0xC00D6D72);
    private const int MfErrTransformStreamChange = unchecked((int)0xC00D6D61);
    private const int MfErrNotAccepting = unchecked((int)0xC00D36B4);
    private const int MftOutputStreamProvidesSamples = 0x100;

    private readonly IMFTransform _transform;
    private readonly IMFMediaEventGenerator _events;
    private readonly Thread _thread;
    private readonly object _queueGate = new();
    private readonly Queue<IMFSample> _inputQueue = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly ManualResetEventSlim _drained = new(false);
    private readonly int _outputBufferSize;
    private readonly bool _outputProvidesSamples;

    private volatile bool _running = true;
    private volatile bool _threadAlive = true;
    private bool _needInput;
    private bool _draining;
    private volatile bool _drainRequested;
    private bool _drainSent;
    private int _eventLogCount;

    public string EncoderName { get; }
    public IMFMediaType OutputMediaType { get; }
    /// <summary>Bind flags the encoder expects on D3D11 input textures.</summary>
    public BindFlags TextureBindFlags { get; } = BindFlags.RenderTarget | BindFlags.ShaderResource;
    public int FramesSubmitted { get; private set; }
    public int FramesEncoded { get; private set; }

    /// <summary>Raised on the encoder thread for each compressed sample; the callee must not keep it.</summary>
    public event Action<IMFSample>? OutputSample;

    public event Action<Exception>? FatalError;

    private HardwareH264Encoder(IMFTransform transform, IMFMediaEventGenerator events,
        IMFMediaType outputType, string name, BindFlags textureBindFlags)
    {
        _transform = transform;
        _events = events;
        OutputMediaType = outputType;
        EncoderName = name;
        TextureBindFlags = textureBindFlags;

        var outInfo = transform.GetOutputStreamInfo(0);
        _outputBufferSize = outInfo.Size;
        _outputProvidesSamples = (outInfo.Flags & MftOutputStreamProvidesSamples) != 0;
        Logger.Info($"Encoder output stream: flags=0x{outInfo.Flags:X} size={outInfo.Size} align={outInfo.Alignment}");

        _thread = new Thread(EncoderLoop)
        {
            IsBackground = true,
            Name = "Yomi encoder",
            Priority = ThreadPriority.Highest,
        };
        _thread.Start();
    }

    /// <summary>
    /// Picks the first hardware H.264 encoder that accepts an NV12/D3D11 input
    /// on our device. Encoders matching the active GPU's vendor are tried first.
    /// Returns null when no hardware encoder works (caller should fall back).
    /// </summary>
    public static HardwareH264Encoder? TryCreate(D3DContext d3d, IMDDXGIDeviceManagerHolder dm,
        int width, int height, int fps, int bitrate)
    {
        var activates = MfWriter.GetH264EncoderActivates(hardwareOnly: true);
        if (activates.Count == 0) return null;

        var vendorId = d3d.AdapterVendorId;
        // Put encoders that advertise our GPU vendor first.
        activates.Sort((a, b) =>
        {
            var av = TryGetVendor(a);
            var bv = TryGetVendor(b);
            return ((av == vendorId) ? 0 : 1).CompareTo((bv == vendorId) ? 0 : 1);
        });

        try
        {
            foreach (var activate in activates)
            {
                var name = "?";
                try { name = activate.GetString(TransformAttributeKeys.MftFriendlyNameAttribute); } catch { }
                IMFTransform? transform = null;
                var stage = "activate";
                try
                {
                    transform = activate.ActivateObject<IMFTransform>();
                    using var attrs = transform.Attributes;
                    var d3dAware = false;
                    try { d3dAware = attrs.GetUInt32(TransformAttributeKeys.D3D11Aware) != 0; } catch { }
                    if (!d3dAware)
                    {
                        Logger.Warn($"Encoder '{name}' is not D3D11 aware, skipped");
                        transform.Dispose();
                        continue;
                    }

                    stage = "async-unlock";
                    attrs.Set(TransformAttributeKeys.TransformAsyncUnlock, 1u);
                    attrs.Set(SinkWriterAttributeKeys.LowLatency, 1u);

                    stage = "set-d3d-manager";
                    transform.ProcessMessage(TMessageType.MessageSetD3DManager,
                        new UIntPtr((ulong)dm.Manager.NativePointer.ToInt64()));

                    stage = "set-output-type";
                    using var outType = MediaTypes.H264EncoderOutput(width, height, fps, bitrate);
                    try
                    {
                        transform.SetOutputType(0, outType, 0);
                    }
                    catch
                    {
                        stage = "set-input-type-first";
                        using var fallbackIn = MediaTypes.Nv12(width, height, fps);
                        transform.SetInputType(0, fallbackIn, 0);
                        stage = "set-output-type-retry";
                        transform.SetOutputType(0, outType, 0);
                    }

                    // Take the encoder's own advertised input type (it carries
                    // requirements such as texture bind flags) and adjust geometry.
                    stage = "get-input-available";
                    var textureBindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource;
                    using (var avail = transform.GetInputAvailableType(0, 0))
                    using (var inType = MediaFactory.MFCreateMediaType())
                    {
                        if (avail is not null)
                        {
                            avail.CopyAllItems(inType);
                            try
                            {
                                var f = avail.GetUInt32(TransformAttributeKeys.D3D11Bindflags);
                                if (f != 0) textureBindFlags = (BindFlags)f;
                            }
                            catch { }
                        }
                        else
                        {
                            using var plain = MediaTypes.Nv12(width, height, fps);
                            plain.CopyAllItems(inType);
                        }
                        MediaFactory.MFSetAttributeSize(inType, MediaTypeAttributeKeys.FrameSize, (uint)width, (uint)height);
                        MediaFactory.MFSetAttributeRatio(inType, MediaTypeAttributeKeys.FrameRate, (uint)fps, 1);
                        MediaFactory.MFSetAttributeRatio(inType, MediaTypeAttributeKeys.PixelAspectRatio, 1, 1);
                        inType.Set(MediaTypeAttributeKeys.InterlaceMode, (uint)VideoInterlaceMode.Progressive);
                        stage = "set-input-type";
                        transform.SetInputType(0, inType, 0);
                        Logger.Info($"Encoder texture bind flags requested: 0x{(uint)textureBindFlags:X}");
                    }

                    stage = "query-output";
                    var outputType = transform.GetOutputCurrentType(0);
                    stage = "query-events";
                    var events = transform.QueryInterface<IMFMediaEventGenerator>();
                    Logger.Info($"Hardware encoder selected: '{name}'");
                    return new HardwareH264Encoder(transform, events, outputType, name, textureBindFlags);
                }
                catch (Exception ex)
                {
                    Logger.Warn($"Encoder '{name}' unusable at stage '{stage}': {ex.Message}");
                    transform?.Dispose();
                }
            }
        }
        finally
        {
            foreach (var a in activates) a.Dispose();
        }
        return null;
    }

    private static uint TryGetVendor(IMFActivate activate)
    {
        try { return activate.GetUInt32(TransformAttributeKeys.MftEnumHardwareVendorIdAttribute); }
        catch { return 0; }
    }

    /// <summary>
    /// Queues a sample. Never blocks: returns false when the encoder queue is
    /// full (the frame is dropped rather than stuttering the game).
    /// </summary>
    public bool Submit(IMFSample sample)
    {
        lock (_queueGate)
        {
            if (!_running || _draining) return false;
            if (_inputQueue.Count >= 3) return false;
            _inputQueue.Enqueue(sample);
            FramesSubmitted++;
        }
        _signal.Set();
        return true;
    }

    private void EncoderLoop()
    {
        try
        {
            _transform.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, UIntPtr.Zero);
            _transform.ProcessMessage(TMessageType.MessageNotifyStartOfStream, UIntPtr.Zero);
            while (_running)
            {
                var progressed = false;

                if (_needInput)
                {
                    IMFSample? item = null;
                    lock (_queueGate)
                    {
                        if (_inputQueue.Count > 0) item = _inputQueue.Dequeue();
                    }
                    if (item is not null)
                    {
                        try
                        {
                            _transform.ProcessInput(0, item, 0);
                            _needInput = false;
                            progressed = true;
                            item.Dispose();
                        }
                        catch (SharpGenException ex) when (ex.HResult == MfErrNotAccepting)
                        {
                            lock (_queueGate) _inputQueue.Requeue(item);
                        }
                    }
                }

                // Draining must run on this thread: an async MFT is not thread-safe.
                if (_drainRequested && !_drainSent && IsQueueEmpty())
                {
                    _drainSent = true;
                    _transform.ProcessMessage(TMessageType.MessageCommandDrain, UIntPtr.Zero);
                    progressed = true;
                }

                try
                {
                    using var ev = _events.GetEvent(MfEventFlagNoWait);
                    _eventLogCount++;
                    if (_eventLogCount <= 30) Logger.Info($"Encoder event: {ev.Type} status={ev.Status}");
                    switch (ev.Type)
                    {
                        case MediaEventTypes.TransformNeedInput:
                            _needInput = true;
                            progressed = true;
                            break;
                        case MediaEventTypes.TransformHaveOutput:
                            DrainOutput();
                            progressed = true;
                            break;
                        case MediaEventTypes.TransformDrainComplete:
                            _drained.Set();
                            return;
                    }
                }
                catch (SharpGenException ex) when (ex.HResult == MfENoEventsAvailable)
                {
                }

                if (!progressed) _signal.WaitOne(1);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Encoder thread failed", ex);
            FatalError?.Invoke(ex);
            _drained.Set();
        }
        finally
        {
            lock (_queueGate)
            {
                while (_inputQueue.Count > 0) _inputQueue.Dequeue().Dispose();
            }
            _threadAlive = false;
        }
    }

    private void DrainOutput()
    {
        while (true)
        {
            IMFSample? sample = null;
            IMFMediaBuffer? buffer = null;
            if (!_outputProvidesSamples)
            {
                buffer = MediaFactory.MFCreateMemoryBuffer(Math.Max(_outputBufferSize, 4096));
                sample = MediaFactory.MFCreateSample();
                sample.AddBuffer(buffer);
                buffer.Dispose();
            }

            var data = new OutputDataBuffer { StreamID = 0, Sample = sample };
            var result = _transform.ProcessOutput(ProcessOutputFlags.None, 1, ref data, out _);

            if (result == MfErrTransformNeedMoreInput)
            {
                sample?.Dispose();
                return;
            }
            if (result == MfErrTransformStreamChange)
            {
                sample?.Dispose();
                // Output type changed: renegotiate, then WAIT for the next
                // METransformHaveOutput event before calling ProcessOutput again.
                // (Intel iGPU encoders emit E_UNEXPECTED if we retry immediately.)
                using var newType = _transform.GetOutputAvailableType(0, 0);
                _transform.SetOutputType(0, newType, 0);
                Logger.Info($"Encoder output type renegotiated -> {newType.GetString(MediaTypeAttributeKeys.Subtype)}");
                return;
            }
            if (result.Failure)
            {
                sample?.Dispose();
                Logger.Warn($"ProcessOutput failed: {result}");
                result.CheckError();
            }

            var encoded = data.Sample;
            if (encoded is not null)
            {
                FramesEncoded++;
                try { OutputSample?.Invoke(encoded); }
                finally { encoded.Dispose(); }
            }
            else
            {
                sample?.Dispose();
                return;
            }
        }
    }

    /// <summary>Signals end of input, flushes the encoder and waits for the queued work.</summary>
    public void Drain(int timeoutMs = 5000)
    {
        lock (_queueGate)
        {
            if (_draining || !_running) return;
            _draining = true;
        }
        if (!_threadAlive || _drained.IsSet)
        {
            _drained.Set();
            return;
        }
        // The actual MFT_MESSAGE_COMMAND_DRAIN is sent from the encoder thread.
        _drainRequested = true;
        _signal.Set();
        if (!_drained.Wait(timeoutMs))
            Logger.Warn("Encoder drain timed out");
    }

    private bool IsQueueEmpty()
    {
        lock (_queueGate)
        {
            return _inputQueue.Count == 0;
        }
    }

    public void Dispose()
    {
        Drain();
        lock (_queueGate)
        {
            if (!_running) return;
            _running = false;
        }
        _signal.Set();
        _thread.Join(2000);
        try { _transform.ProcessMessage(TMessageType.MessageNotifyEndStreaming, UIntPtr.Zero); } catch { }
        _events.Dispose();
        _transform.Dispose();
        OutputMediaType.Dispose();
        _signal.Dispose();
        _drained.Dispose();
    }
}

internal static class QueueExtensions
{
    public static void Requeue<T>(this Queue<T> queue, T item)
    {
        var rest = queue.ToArray();
        queue.Clear();
        queue.Enqueue(item);
        foreach (var r in rest) queue.Enqueue(r);
    }
}

