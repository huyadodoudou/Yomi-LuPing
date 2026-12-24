using System.Runtime.InteropServices;
using Yomi.Core;
using Vortice.Direct3D11;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace Yomi.Graphics;

/// <summary>
/// Window capture via Windows.Graphics.Capture. Frames arrive as GPU textures
/// on a free-threaded pool and are consumed by our own capture thread.
/// The session never touches the target process.
/// </summary>
public sealed class WgcCapture : IDisposable
{
    private readonly ID3D11Device _d3dDevice;
    private readonly IDirect3DDevice _winrtDevice;
    private readonly CaptureTarget _target;
    private readonly bool _captureCursor;

    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;
    private Thread? _thread;
    private volatile bool _running;
    private long _lastPoll;
    private int _width;
    private int _height;
    /// <summary>Signalled by the frame pool, so the capture thread never busy-waits.</summary>
    private readonly AutoResetEvent _frameSignal = new(false);

    /// <summary>
    /// Minimum time between frame polls. Polling at the game's full refresh rate
    /// (165 Hz) forces the compositor to copy that many frames per second for
    /// nothing; throttling to the recording rate cuts that work proportionally.
    /// </summary>
    public int MinPollIntervalMs { get; set; } = 2;

    /// <summary>Fired on the capture thread with the captured texture (valid only during the call).</summary>
    public event Action<ID3D11Texture2D, int, int, TimeSpan>? FrameArrived;

    /// <summary>Fired when the captured window is closed.</summary>
    public event Action? SourceClosed;

    public WgcCapture(D3DContext d3d, CaptureTarget target, bool captureCursor)
    {
        _d3dDevice = d3d.Device;
        _winrtDevice = d3d.WinRtDevice;
        _target = target;
        _captureCursor = captureCursor;
    }

    public static bool IsSupported() => GraphicsCaptureSession.IsSupported();

    public void Start()
    {
        if (!IsSupported())
            throw new PlatformNotSupportedException("Windows.Graphics.Capture is not supported on this system (requires Windows 10 1903+).");

        _item = _target.Kind == CaptureTargetKind.Monitor
            ? WgcInterop.CreateItemForMonitor(_target.Handle)
            : WgcInterop.CreateItemForWindow(_target.Handle);
        _item.Closed += (_, _) => SourceClosed?.Invoke();
        _width = _item.Size.Width;
        _height = _item.Size.Height;

        _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            _winrtDevice,
            DirectXPixelFormat.B8G8R8A8UIntNormalized,
            3,
            _item.Size);
        // Wake the capture thread when the compositor has a frame instead of
        // polling on a timer: while the game saturates the CPU this costs
        // ~one wake-up per captured frame instead of hundreds per second.
        // The signal is filtered by the poll interval, so a 165 Hz source does
        // not wake the thread 165 times a second for a 60 fps recording.
        _framePool.FrameArrived += (_, _) =>
        {
            if (Environment.TickCount64 - _lastPoll >= MinPollIntervalMs) _frameSignal.Set();
        };

        _session = _framePool.CreateCaptureSession(_item);
        _session.IsCursorCaptureEnabled = _captureCursor;
        _session.StartCapture();

        _running = true;
        _thread = new Thread(CaptureLoop)
        {
            IsBackground = true,
            Name = "Yomi capture",
            Priority = ThreadPriority.AboveNormal,
        };
        _thread.Start();
        Logger.Info($"WGC capture started ({_width}x{_height}) target={_target.Kind} 0x{_target.Handle:X}");
    }

    private void CaptureLoop()
    {
        // Register with the Windows Multimedia Class Scheduler ("Capture" task):
        // while the game saturates the CPU, this thread still gets scheduled so
        // frames are not lost to scheduler starvation.
        var avrt = IntPtr.Zero;
        try
        {
            uint taskIndex = 0;
            avrt = AvSetMmThreadCharacteristicsW("Capture", ref taskIndex);
        }
        catch { }

        try
        {
            while (_running)
            {
                try
                {
                    var now = Environment.TickCount64;
                    if (MinPollIntervalMs > 1 && now - _lastPoll < MinPollIntervalMs)
                    {
                        // Wait for the next compositor frame, but never longer
                        // than the poll interval itself (static scenes still
                        // produce frames, and this bounds the wake-up cost).
                        _frameSignal.WaitOne(MinPollIntervalMs);
                        continue;
                    }
                    _lastPoll = now;
                    using var frame = _framePool?.TryGetNextFrame();
                    if (frame is null)
                    {
                        _frameSignal.WaitOne(2);
                        continue;
                    }
                    ProcessFrame(frame);
                }
                catch (Exception ex)
                {
                    if (_running) Logger.Error("WGC frame handling failed", ex);
                    Thread.Sleep(50);
                }
            }
        }
        finally
        {
            if (avrt != IntPtr.Zero) AvRevertMmThreadCharacteristics(avrt);
        }
    }

    [System.Runtime.InteropServices.DllImport("avrt.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr AvSetMmThreadCharacteristicsW(string taskName, ref uint taskIndex);

    [System.Runtime.InteropServices.DllImport("avrt.dll")]
    private static extern bool AvRevertMmThreadCharacteristics(IntPtr avrtHandle);

    private void ProcessFrame(Direct3D11CaptureFrame frame)
    {
        var size = frame.ContentSize;
        if (size.Width != _width || size.Height != _height)
        {
            _width = size.Width;
            _height = size.Height;
            _framePool?.Recreate(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, size);
            Logger.Info($"WGC surface resized to {_width}x{_height}");
        }
        if (_width <= 0 || _height <= 0) return;

        using var surface = frame.Surface;
        var access = surface.As<WgcInterop.IDirect3DDxgiInterfaceAccess>();
        var iid = typeof(ID3D11Texture2D).GUID;
        var ptr = access.GetInterface(ref iid);
        if (ptr == IntPtr.Zero) return;
        using var texture = new ID3D11Texture2D(ptr);

        FrameArrived?.Invoke(texture, _width, _height, frame.SystemRelativeTime);
    }

    public void Stop()
    {
        _running = false;
        _frameSignal.Set(); // wake the capture thread out of its wait
        _thread?.Join(1000);
        _thread = null;
        try { _session?.Dispose(); } catch { }
        try { _framePool?.Dispose(); } catch { }
        _session = null;
        _framePool = null;
        _item = null;
    }

    public void Dispose()
    {
        Stop();
        _frameSignal.Dispose();
        // Note: _winrtDevice is owned by D3DContext and shared between
        // recordings - it must NOT be disposed here.
    }
}

