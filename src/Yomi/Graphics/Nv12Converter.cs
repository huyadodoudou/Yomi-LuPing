using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Yomi.Graphics;

/// <summary>
/// Converts a BGRA texture (what WGC hands us) into an NV12 texture (what the
/// H.264 hardware encoder wants) with two fullscreen-quad draws on the GPU.
/// This is the same technique used by OBS: no CPU pixel work, no downloads.
/// </summary>
public sealed class Nv12Converter : IDisposable
{
    private const string ShaderSource = """
        struct VSOut { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

        VSOut VSMain(uint id : SV_VertexID)
        {
            VSOut o;
            float2 uv = float2((id << 1) & 2, id & 2);
            o.uv = uv;
            o.pos = float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
            return o;
        }

        Texture2D<float4> Src : register(t0);
        SamplerState Smp : register(s0);

        float4 PSY(VSOut i) : SV_Target
        {
            float3 c = Src.Sample(Smp, i.uv).rgb;
            float y = dot(c, float3(0.2126, 0.7152, 0.0722));
            return float4((16.0 + 219.0 * y) / 255.0, 0.0, 0.0, 1.0);
        }

        float2 PSUV(VSOut i) : SV_Target
        {
            // The UV pass renders at half resolution, so bilinear sampling at the
            // centre of each 2x2 source block gives the exact chroma average.
            float3 c = Src.Sample(Smp, i.uv).rgb;
            float y = dot(c, float3(0.2126, 0.7152, 0.0722));
            float cb = (c.b - y) / 1.8556;
            float cr = (c.r - y) / 1.5748;
            return float2(128.0 + 224.0 * cb, 128.0 + 224.0 * cr) / 255.0;
        }
        """;

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly BindFlags _textureBindFlags;
    private readonly ID3D11VertexShader _vs;
    private readonly ID3D11PixelShader _psY;
    private readonly ID3D11PixelShader _psUv;
    private readonly ID3D11SamplerState _sampler;
    private readonly ID3D11SamplerState[] _samplerArray;
    private readonly ID3D11ShaderResourceView[] _srvArray = new ID3D11ShaderResourceView[1];
    private static readonly ID3D11ShaderResourceView[] NullSrvArray = { null! };
    private static readonly ID3D11RenderTargetView[] EmptyRtvArray = Array.Empty<ID3D11RenderTargetView>();

    private ID3D11Texture2D? _nv12;
    private ID3D11Texture2D? _staging;
    private ID3D11RenderTargetView? _rtvY;
    private ID3D11RenderTargetView? _rtvUv;

    public int Width { get; private set; }
    public int Height { get; private set; }
    public ID3D11Texture2D Nv12 => _nv12 ?? throw new InvalidOperationException("Converter not sized.");

    public Nv12Converter(ID3D11Device device, ID3D11DeviceContext context,
        BindFlags textureBindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource)
    {
        _device = device;
        _context = context;
        _textureBindFlags = textureBindFlags;

        var vsCode = Compiler.Compile(ShaderSource, "VSMain", "nv12.hlsl", "vs_5_0",
            ShaderFlags.OptimizationLevel3, EffectFlags.None);
        var psYCode = Compiler.Compile(ShaderSource, "PSY", "nv12.hlsl", "ps_5_0",
            ShaderFlags.OptimizationLevel3, EffectFlags.None);
        var psUvCode = Compiler.Compile(ShaderSource, "PSUV", "nv12.hlsl", "ps_5_0",
            ShaderFlags.OptimizationLevel3, EffectFlags.None);

        _vs = device.CreateVertexShader(vsCode.Span);
        _psY = device.CreatePixelShader(psYCode.Span);
        _psUv = device.CreatePixelShader(psUvCode.Span);
        _sampler = device.CreateSamplerState(new SamplerDescription(Filter.MinMagMipLinear,
            TextureAddressMode.Clamp, TextureAddressMode.Clamp, TextureAddressMode.Clamp,
            0, 1, ComparisonFunction.Never, 0, float.MaxValue));
        _samplerArray = new[] { _sampler };
    }

    /// <summary>Creates (or recreates) the NV12 target for the given frame size.</summary>
    public void EnsureSize(int width, int height)
    {
        width &= ~1;  // NV12 needs even dimensions
        height &= ~1;
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (_nv12 is not null && width == Width && height == Height) return;

        DisposeTargets();
        Width = width;
        Height = height;

        var desc = new Texture2DDescription
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.NV12,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = _textureBindFlags,
            CPUAccessFlags = CpuAccessFlags.None,
            MiscFlags = ResourceOptionFlags.None,
        };
        _nv12 = _device.CreateTexture2D(desc);

        var yDesc = new RenderTargetViewDescription
        {
            Format = Format.R8_UNorm,
            ViewDimension = RenderTargetViewDimension.Texture2D,
        };
        _rtvY = _device.CreateRenderTargetView(_nv12, yDesc);

        var uvDesc = new RenderTargetViewDescription
        {
            Format = Format.R8G8_UNorm,
            ViewDimension = RenderTargetViewDimension.Texture2D,
        };
        _rtvUv = _device.CreateRenderTargetView(_nv12, uvDesc);
    }

    public void Convert(ID3D11Texture2D bgraSource)
    {
        if (_nv12 is null || _rtvY is null || _rtvUv is null)
            throw new InvalidOperationException("EnsureSize must be called before Convert.");

        using var srv = _device.CreateShaderResourceView(bgraSource);

        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.VSSetShader(_vs);
        _context.PSSetSamplers(0, _samplerArray);
        _srvArray[0] = srv;
        _context.PSSetShaderResources(0, _srvArray);

        // Luma plane, full resolution.
        _context.OMSetRenderTargets(_rtvY, null);
        _context.RSSetViewport(new Viewport(0, 0, Width, Height));
        _context.PSSetShader(_psY);
        _context.Draw(3, 0);

        // Chroma plane, half resolution.
        _context.OMSetRenderTargets(_rtvUv, null);
        _context.RSSetViewport(new Viewport(0, 0, Width / 2f, Height / 2f));
        _context.PSSetShader(_psUv);
        _context.Draw(3, 0);

        // Unbind so the encoder can read the texture.
        _context.OMSetRenderTargets(EmptyRtvArray, null);
        _context.PSSetShaderResources(0, NullSrvArray);
        _context.Flush();
    }

    /// <summary>
    /// Copies an NV12 texture into a tightly packed CPU buffer (fallback path
    /// for machines without a hardware encoder). Returns the number of bytes written.
    /// </summary>
    public unsafe int ReadNv12(ID3D11Texture2D source, Span<byte> destination)
    {
        var desc = source.Description;
        var ySize = checked((int)desc.Width * desc.Height);
        var uvSize = checked((int)(desc.Width * (desc.Height / 2)));
        if (destination.Length < ySize + uvSize)
            throw new ArgumentException("Destination buffer too small for NV12 frame.");

        if (_staging is null || _staging.Description.Width != desc.Width || _staging.Description.Height != desc.Height)
        {
            _staging?.Dispose();
            var sd = desc;
            sd.BindFlags = BindFlags.None;
            sd.Usage = ResourceUsage.Staging;
            sd.CPUAccessFlags = CpuAccessFlags.Read;
            sd.MiscFlags = ResourceOptionFlags.None;
            _staging = _device.CreateTexture2D(sd);
        }

        _context.CopyResource(_staging, source);
        _context.Flush();
        var map = _context.Map(_staging, 0, MapMode.Read);
        try
        {
            var src = (byte*)map.DataPointer;
            var dst = 0;
            fixed (byte* d = destination)
            {
                for (var row = 0; row < desc.Height; row++)
                {
                    Buffer.MemoryCopy(src + row * map.RowPitch, d + dst, destination.Length - dst, desc.Width);
                    dst += desc.Width;
                }
                var chromaRows = desc.Height / 2;
                for (var row = 0; row < chromaRows; row++)
                {
                    Buffer.MemoryCopy(src + (desc.Height + row) * map.RowPitch, d + dst, destination.Length - dst, desc.Width);
                    dst += desc.Width;
                }
            }
            return dst;
        }
        finally
        {
            _context.Unmap(_staging, 0);
        }
    }

    private void DisposeTargets()
    {
        _staging?.Dispose();
        _rtvY?.Dispose();
        _rtvUv?.Dispose();
        _nv12?.Dispose();
        _staging = null;
        _rtvY = null;
        _rtvUv = null;
        _nv12 = null;
    }

    public void Dispose()
    {
        DisposeTargets();
        _sampler.Dispose();
        _psUv.Dispose();
        _psY.Dispose();
        _vs.Dispose();
    }
}

