using System.Runtime.InteropServices;
using Vortice.DXGI;
using WinRT;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;

namespace Yomi.Graphics;

/// <summary>
/// Interop needed to use Windows.Graphics.Capture (WGC) from a desktop app.
///
/// WGC is the key safety choice of this recorder: it asks the Windows compositor
/// for pixels of a window. It never opens a handle into the game process, never
/// injects a DLL, never installs a hook and never reads game memory - the exact
/// kinds of behaviour anti-cheat systems look for. From the game's point of view
/// this is the same class of capture as the built-in Xbox Game Bar or OBS
/// "Display/Window Capture".
/// </summary>
internal static class WgcInterop
{
    [ComImport]
    [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        IntPtr CreateForWindow(IntPtr window, ref Guid iid);
        IntPtr CreateForMonitor(IntPtr monitor, ref Guid iid);
    }

    [ComImport]
    [Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDirect3DDxgiInterfaceAccess
    {
        IntPtr GetInterface(ref Guid iid);
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string sourceString, int length, out IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    public static GraphicsCaptureItem CreateItemForWindow(IntPtr hwnd)
    {
        var iid = ItemIid;
        return CreateItem(factory => factory.CreateForWindow(hwnd, ref iid));
    }

    public static GraphicsCaptureItem CreateItemForMonitor(IntPtr hmon)
    {
        var iid = ItemIid;
        return CreateItem(factory => factory.CreateForMonitor(hmon, ref iid));
    }

    // IID of Windows.Graphics.Capture.IGraphicsCaptureItem (see comment in GetItemInterop callers).
    private static Guid ItemIid => new("79C3F95B-31F7-4EC2-A464-632EF5D30760");

    private delegate IntPtr CreateItemFunc(IGraphicsCaptureItemInterop factory);

    private static GraphicsCaptureItem CreateItem(CreateItemFunc create)
    {
        var factory = GetItemInterop();
        try
        {
            var itemPtr = create(factory);
            return MarshalInspectable<GraphicsCaptureItem>.FromAbi(itemPtr);
        }
        finally
        {
            Marshal.ReleaseComObject(factory);
        }
    }

    /// <summary>Diagnostic used by the self-test: probes factory activation IIDs.</summary>
    public static string ProbeFactoryActivation()
    {
        var className = "Windows.Graphics.Capture.GraphicsCaptureItem";
        var hr = WindowsCreateString(className, className.Length, out var hstring);
        Marshal.ThrowExceptionForHR(hr);
        try
        {
            var iidActivation = new Guid("00000035-0000-0000-C000-000000000046");
            var hr1 = RoGetActivationFactory(hstring, ref iidActivation, out var p1);
            if (p1 != IntPtr.Zero) Marshal.Release(p1);
            var iidInterop = typeof(IGraphicsCaptureItemInterop).GUID;
            var hr2 = RoGetActivationFactory(hstring, ref iidInterop, out var p2);
            if (p2 != IntPtr.Zero) Marshal.Release(p2);
            return $"IActivationFactory hr=0x{hr1:X8}, IGraphicsCaptureItemInterop hr=0x{hr2:X8}";
        }
        finally
        {
            WindowsDeleteString(hstring);
        }
    }

    private static IGraphicsCaptureItemInterop GetItemInterop()
    {
        var className = "Windows.Graphics.Capture.GraphicsCaptureItem";
        var hr = WindowsCreateString(className, className.Length, out var hstring);
        Marshal.ThrowExceptionForHR(hr);
        try
        {
            var iid = typeof(IGraphicsCaptureItemInterop).GUID;
            hr = RoGetActivationFactory(hstring, ref iid, out var factoryPtr);
            if (hr < 0)
                throw new COMException($"RoGetActivationFactory('{className}', {iid}) failed", hr);
            try
            {
                return (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(factoryPtr);
            }
            finally
            {
                Marshal.Release(factoryPtr);
            }
        }
        finally
        {
            WindowsDeleteString(hstring);
        }
    }

    public static IDirect3DDevice CreateWinRtDevice(IDXGIDevice dxgiDevice)
    {
        var hr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out var inspectable);
        Marshal.ThrowExceptionForHR(hr);
        return MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
    }
}

