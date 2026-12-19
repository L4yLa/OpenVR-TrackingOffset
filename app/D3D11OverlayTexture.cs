using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace OvrTrackingOffset;

internal sealed class D3D11OverlayTexture : IDisposable
{
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly ID3D11Texture2D _texture;

    public int Width { get; }
    public int Height { get; }

    public IntPtr NativePointer => _texture.NativePointer;

    public D3D11OverlayTexture(int width, int height)
    {
        Width = width;
        Height = height;

        var featureLevels = new[]
        {
            FeatureLevel.Level_11_1,
            FeatureLevel.Level_11_0,
            FeatureLevel.Level_10_1,
            FeatureLevel.Level_10_0
        };

        D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            featureLevels,
            out ID3D11Device device,
            out ID3D11DeviceContext context).CheckError();

        _device = device;
        _context = context;

        var desc = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.R8G8B8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Dynamic,
            BindFlags = BindFlags.ShaderResource,
            CPUAccessFlags = CpuAccessFlags.Write,
            MiscFlags = ResourceOptionFlags.None
        };

        _texture = _device.CreateTexture2D(desc);
    }

    public unsafe void Update(IntPtr srcPixels, int srcRowBytes)
    {
        MappedSubresource map = _context.Map(_texture, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        try
        {
            byte* dst = (byte*)map.DataPointer;
            byte* src = (byte*)srcPixels;
            int dstPitch = (int)map.RowPitch;
            int copyBytes = Math.Min(srcRowBytes, dstPitch);

            for (int y = 0; y < Height; y++)
            {
                Buffer.MemoryCopy(src + (long)y * srcRowBytes, dst + (long)y * dstPitch, dstPitch, copyBytes);
            }
        }
        finally
        {
            _context.Unmap(_texture, 0);
        }
        _context.Flush();
    }

    public void Dispose()
    {
        _texture.Dispose();
        _context.Dispose();
        _device.Dispose();
    }
}
