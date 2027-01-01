using System.Runtime.InteropServices;
using System.Text;

namespace Yomi.Core;

public enum CaptureTargetKind
{
    Window,
    Monitor,
}

public sealed record CaptureTarget(
    CaptureTargetKind Kind,
    IntPtr Handle,
    string Title,
    int Width,
    int Height,
    bool IsMinimized)
{
    public string Display => Kind == CaptureTargetKind.Monitor
        ? Title
        : $"{Title}  {Width}x{Height}" + (IsMinimized ? "  [最小化]" : "");

    public static CaptureTarget FromWindow(IntPtr hwnd)
    {
        var title = GetWindowTitle(hwnd);
        Win32.GetWindowRect(hwnd, out var rect);
        return new CaptureTarget(CaptureTargetKind.Window, hwnd, title,
            Math.Max(0, rect.Right - rect.Left), Math.Max(0, rect.Bottom - rect.Top), Win32.IsIconic(hwnd));
    }

    public static string GetWindowTitle(IntPtr hwnd)
    {
        var len = Win32.GetWindowTextLengthW(hwnd);
        if (len <= 0) return "";
        var sb = new StringBuilder(len + 2);
        Win32.GetWindowTextW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }
}

/// <summary>
/// Plain user-mode Win32 helpers. Nothing here touches another process: only
/// window/monitor enumeration and geometry, which every desktop app does.
/// We deliberately do not query the target's process (no OpenProcess handle is
/// ever opened on the game) - the window title is enough to identify it.
/// </summary>
public static class Win32
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevModeW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public ushort SpecVersion, DriverVersion, Size, DriverExtra;
        public uint Fields;
        public int PositionX, PositionY;
        public uint DisplayOrientation, DisplayFixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
        public ushort LogPixels;
        public uint BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, DisplayFrequency;
        public uint IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string? deviceName, int modeNum, ref DevModeW devMode);

    private const uint MonitorInfoPrimary = 1;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref Rect lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MonitorInfoEx lpmi);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetWindowTextW")]
    internal static extern int GetWindowTextW(IntPtr hWnd, [Out] StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int GetWindowTextLengthW(IntPtr hWnd);

    [DllImport("user32.dll")]
    internal static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);

    [DllImport("user32.dll")]
    internal static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowDisplayAffinity(IntPtr hWnd, out uint affinity);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern IntPtr GetWindowLongPtr32(IntPtr hWnd, int index);

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080;

    public static IntPtr GetWindowLongPtr(IntPtr hWnd, int index) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, index) : GetWindowLongPtr32(hWnd, index);

    private const uint WdaMonitor = 0x00000001;
    private const uint WdaExcludeFromCapture = 0x00000011;

    /// <summary>
    /// True when the window opted out of screen capture (WDA_MONITOR /
    /// WDA_EXCLUDEFROMCAPTURE). A game that swaps this on makes every capture
    /// API - including Windows.Graphics.Capture - return black frames, so we
    /// report it instead of silently recording an empty video.
    /// Read-only query on our own desktop; it never touches the other process.
    /// </summary>
    public static bool IsCaptureProtected(IntPtr hwnd)
    {
        if (!GetWindowDisplayAffinity(hwnd, out var affinity)) return false;
        return affinity is WdaMonitor or WdaExcludeFromCapture;
    }

    /// <summary>
    /// True when the process runs with administrator rights. A recorder never
    /// needs elevation: an elevated capture process cannot read a normally
    /// launched game window, and kernel anti-cheat treats an elevated unsigned
    /// process more suspiciously than a normal one.
    /// </summary>
    public static bool IsElevated()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(identity)
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);

    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;

    /// <summary>
    /// Keeps the machine from going to sleep while a recording runs, so a long
    /// capture is never cut short by the power policy. The state is per-thread,
    /// and both calls are made from the UI thread where capture starts/stops.
    /// </summary>
    public static void KeepSystemAwake() => SetThreadExecutionState(EsContinuous | EsSystemRequired);

    public static void AllowSystemSleep() => SetThreadExecutionState(EsContinuous);

    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint milliseconds);

    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static extern uint TimeEndPeriod(uint milliseconds);

    /// <summary>
    /// Raises the system timer resolution to 1 ms while capturing. The default
    /// 15.6 ms granularity makes every timed wait (audio mix cadence, capture
    /// poll interval, muxer wake-ups) land late and in bursts; at 1 ms those
    /// waits are accurate, which is what keeps frame pacing and audio chunks
    /// even. Restored on stop so an idle desktop is not kept awake by it.
    /// </summary>
    public static void BeginHighResolutionTimers() => TimeBeginPeriod(1);

    public static void EndHighResolutionTimers() => TimeEndPeriod(1);

    /// <summary>Monitors first (usable for fullscreen capture), then normal windows.</summary>
    public static List<CaptureTarget> EnumerateCaptureTargets()
    {
        var result = new List<CaptureTarget>();
        result.AddRange(EnumerateMonitors());
        result.AddRange(EnumerateWindows());
        return result;
    }

    /// <summary>
    /// Current refresh rate (Hz) of the display showing the target, or 0 when
    /// it cannot be read. Only reads the desktop display mode (no process
    /// handle on the game is ever opened).
    /// </summary>
    public static int GetDisplayRefreshRate(CaptureTarget target)
    {
        try
        {
            const uint MonitorDefaultToNearest = 2;
            var hmon = target.Kind == CaptureTargetKind.Monitor
                ? target.Handle
                : MonitorFromWindow(target.Handle, MonitorDefaultToNearest);
            if (hmon == IntPtr.Zero) return 0;
            var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>(), DeviceName = "" };
            if (!GetMonitorInfoW(hmon, ref info) || string.IsNullOrEmpty(info.DeviceName)) return 0;
            var dm = new DevModeW
            {
                Size = (ushort)Marshal.SizeOf<DevModeW>(),
                DeviceName = "",
                FormName = "",
            };
            const int EnumCurrentSettings = -1;
            if (!EnumDisplaySettingsW(info.DeviceName, EnumCurrentSettings, ref dm)) return 0;
            return (int)dm.DisplayFrequency;
        }
        catch
        {
            return 0;
        }
    }

    public static List<CaptureTarget> EnumerateMonitors()
    {
        var result = new List<CaptureTarget>();
        var index = 1;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr hdc, ref Rect rect, IntPtr data) =>
        {
            var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
            var name = $"显示器 {index}";
            var primary = false;
            if (GetMonitorInfoW(hMonitor, ref info))
            {
                primary = (info.Flags & MonitorInfoPrimary) != 0;
            }
            var width = rect.Right - rect.Left;
            var height = rect.Bottom - rect.Top;
            result.Add(new CaptureTarget(CaptureTargetKind.Monitor, hMonitor,
                $"{name}{(primary ? " (主显示器)" : "")}  {width}x{height}",
                width, height, false));
            index++;
            return true;
        }, IntPtr.Zero);
        return result;
    }

    public static List<CaptureTarget> EnumerateWindows()
    {
        var result = new List<CaptureTarget>();
        EnumWindows((hwnd, _) =>
        {
            if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd)) return true;
            var exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            if ((exStyle & WS_EX_TOOLWINDOW) != 0) return true;

            var len = GetWindowTextLengthW(hwnd);
            if (len <= 0) return true;
            var sb = new StringBuilder(len + 2);
            GetWindowTextW(hwnd, sb, sb.Capacity);
            var title = sb.ToString();
            if (string.IsNullOrWhiteSpace(title)) return true;

            GetWindowRect(hwnd, out var r);
            var w = Math.Max(0, r.Right - r.Left);
            var h = Math.Max(0, r.Bottom - r.Top);
            if (w < 64 || h < 64) return true;

            result.Add(new CaptureTarget(CaptureTargetKind.Window, hwnd, title, w, h, IsIconic(hwnd)));
            return true;
        }, IntPtr.Zero);
        return result;
    }
}

