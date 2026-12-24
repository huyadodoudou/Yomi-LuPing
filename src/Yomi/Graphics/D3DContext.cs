using Yomi.Core;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.DirectX.Direct3D11;

namespace Yomi.Graphics;

/// <summary>
/// Owns the single D3D11 device used by capture, colour conversion and the
/// hardware encoder. Everything stays on the GPU: the frame captured by WGC is
/// rendered (colour-converted) into an NV12 texture on the same device, and that
/// texture is handed to Media Foundation as a DXGI surface buffer - no CPU copies.
/// </summary>
public sealed class D3DContext : IDisposable
{
    public ID3D11Device Device { get; }
    public ID3D11DeviceContext Context { get; }
    public IDXGIDevice DxgiDevice { get; }
    public IDirect3DDevice WinRtDevice { get; }

    public uint AdapterVendorId
    {
        get
        {
            using var adapter = DxgiDevice.GetAdapter();
            return (uint)adapter.Description.VendorId;
        }
    }

    private D3DContext(ID3D11Device device, ID3D11DeviceContext context)
    {
        Device = device;
        Context = context;

        // The capture thread renders while the encoder thread consumes the same
        // device, so multithread protection is required for correctness.
        using (var multithread = device.QueryInterface<ID3D11Multithread>())
        {
            multithread.SetMultithreadProtected(true);
        }

        DxgiDevice = device.QueryInterface<IDXGIDevice>();
        WinRtDevice = WgcInterop.CreateWinRtDevice(DxgiDevice);
    }

    public static D3DContext Create(DriverType driverType = DriverType.Hardware)
    {
        var featureLevels = new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 };
        var flags = DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport;

        if (driverType == DriverType.Hardware)
        {
            // Prefer the discrete GPU: capture works with any adapter, but the
            // hardware encoder must belong to the same device as the textures.
            foreach (var adapter in EnumerateAdapters())
            {
                try
                {
                    // With an explicit adapter, D3D requires DriverType.Unknown.
                    var r = D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, flags, featureLevels,
                        out var dev, out var ctx);
                    if (r.Success)
                    {
                        Logger.Info($"D3D11 device created on adapter: {adapter.Description1.Description}");
                        return new D3DContext(dev, ctx);
                    }
                    Logger.Warn($"D3D11 device creation failed on '{adapter.Description1.Description}': {r}");
                }
                catch (Exception ex)
                {
                    Logger.Warn($"D3D11 device creation threw on '{adapter.Description1.Description}': {ex.Message}");
                }
                finally
                {
                    adapter.Dispose();
                }
            }
        }

        var result = D3D11.D3D11CreateDevice(null, driverType, flags, featureLevels,
            out var device, out var context);
        result.CheckError();
        return new D3DContext(device, context);
    }

    private static List<IDXGIAdapter1> EnumerateAdapters()
    {
        var list = new List<IDXGIAdapter1>();
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (var i = 0; ; i++)
        {
            var result = factory.EnumAdapters1(i, out var adapter);
            if (result.Failure) break;
            var desc = adapter.Description1;
            // Skip software adapters (WARP / Basic Render Driver).
            if ((desc.Flags & AdapterFlags.Software) != 0)
            {
                adapter.Dispose();
                continue;
            }
            list.Add(adapter);
        }
        // Discrete GPUs first: more dedicated VRAM wins.
        list.Sort((a, b) =>
            ((long)b.Description1.DedicatedVideoMemory).CompareTo((long)a.Description1.DedicatedVideoMemory));
        return list;
    }

    public IMDDXGIDeviceManagerHolder CreateVideoDeviceManager()
    {
        return new IMDDXGIDeviceManagerHolder(Device);
    }

    public void Dispose()
    {
        WinRtDevice.Dispose();
        DxgiDevice.Dispose();
        Context.Dispose();
        Device.Dispose();
    }
}

/// <summary>Small wrapper so the device manager is disposed with its reset token.</summary>
public sealed class IMDDXGIDeviceManagerHolder : IDisposable
{
    public Vortice.MediaFoundation.IMFDXGIDeviceManager Manager { get; }

    public IMDDXGIDeviceManagerHolder(ID3D11Device device)
    {
        Manager = Vortice.MediaFoundation.MediaFactory.MFCreateDXGIDeviceManager();
        Manager.ResetDevice(device).CheckError();
    }

    public void Dispose() => Manager.Dispose();
}

