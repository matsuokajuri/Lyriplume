using System.Runtime.InteropServices;
using Windows.Graphics.DirectX;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;

namespace Lyriplume.App.Composition;

/// <summary>
/// The compositor of Windows, and the graphics device that fills its pictures. What is
/// drawn with it, Windows moves by itself, without this program.
/// Everything here has to stay on one thread, that of the interface. With the compositor on
/// a thread of its own both used the device at the same time, and the graphics driver hung.
/// </summary>
internal sealed unsafe class CompositionDevice : IDisposable
{
    private static nint _dispatcherQueue;

    private readonly CompositionGraphicsDevice _graphics;
    private nint _device;
    private nint _context;

    public CompositionDevice()
    {
        EnsureDispatcherQueue();
        Compositor = new Compositor();
        try
        {
            CreateDevice();
            ProtectDevice();
            _graphics = CreateGraphics();
        }
        catch
        {
            Compositor.Dispose();
            ReleaseDevice();
            throw;
        }
    }

    public Compositor Compositor { get; }

    /// <summary>Whether the pictures are gone, as after an update of the graphics driver.</summary>
    public bool IsLost => ((delegate* unmanaged[Stdcall]<nint, int>)Method(_device, 38))(_device) < 0;

    /// <summary>For what is shown over the content of a window.</summary>
    public DesktopWindowTarget CreateTarget(nint window)
    {
        var interop = Interface(Compositor, CompositorDesktopInterop);
        nint target = 0;
        try
        {
            // ICompositorDesktopInterop.CreateDesktopWindowTarget, above the other content
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, int, nint*, int>)Method(interop, 3))(
                interop, window, 1, &target));
            return DesktopWindowTarget.FromAbi(target);
        }
        finally
        {
            Release(target, interop);
        }
    }

    /// <summary>Makes a picture, either of premultiplied colors with blue first or, with one
    /// byte for each pixel, of how opaque it is.</summary>
    public CompositionDrawingSurface CreateSurface(Raster raster)
    {
        var surface = _graphics.CreateDrawingSurface(
            new Windows.Foundation.Size(raster.Width, raster.Height),
            raster.BytesPerPixel == 1 ? DirectXPixelFormat.A8UIntNormalized : DirectXPixelFormat.B8G8R8A8UIntNormalized,
            DirectXAlphaMode.Premultiplied);
        try
        {
            Fill(surface, raster);
            return surface;
        }
        catch
        {
            surface.Dispose();
            throw;
        }
    }

    private void Fill(CompositionDrawingSurface surface, Raster raster)
    {
        var interop = Interface(surface, DrawingSurfaceInterop);
        try
        {
            var type = Texture2D;
            nint texture;
            SurfacePoint offset;
            // ICompositionDrawingSurfaceInterop.BeginDraw
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, SurfacePoint*, int>)Method(interop, 3))(
                interop, 0, &type, &texture, &offset));
            var place = new D3D11Box
            {
                Left = offset.X, Top = offset.Y, Front = 0,
                Right = offset.X + raster.Width, Bottom = offset.Y + raster.Height, Back = 1
            };
            fixed (byte* pixels = raster.Pixels)
            {
                // ID3D11DeviceContext.UpdateSubresource
                ((delegate* unmanaged[Stdcall]<nint, nint, uint, D3D11Box*, void*, uint, uint, void>)Method(_context, 48))(
                    _context, texture, 0, &place, pixels, (uint)(raster.Width * raster.BytesPerPixel), 0);
            }

            Release(texture);
            // ICompositionDrawingSurfaceInterop.EndDraw
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, int>)Method(interop, 4))(interop));
        }
        finally
        {
            Release(interop);
        }
    }

    public void Dispose()
    {
        _graphics.Dispose();
        Compositor.Dispose();
        ReleaseDevice();
    }

    private void CreateDevice()
    {
        const int hardware = 1, warp = 5, bgraSupport = 0x20, sdkVersion = 7;
        if (D3D11CreateDevice(0, hardware, 0, bgraSupport, 0, 0, sdkVersion, out _device, out _, out _context) < 0)
        {
            Marshal.ThrowExceptionForHR(
                D3D11CreateDevice(0, warp, 0, bgraSupport, 0, 0, sdkVersion, out _device, out _, out _context));
        }
    }

    // Should another thread ever get to it, as when something is released.
    private void ProtectDevice()
    {
        if (Marshal.QueryInterface(_context, in Multithread, out var protection) >= 0)
        {
            // ID3D11Multithread.SetMultithreadProtected
            ((delegate* unmanaged[Stdcall]<nint, int, int>)Method(protection, 5))(protection, 1);
            Release(protection);
        }
    }

    private void ReleaseDevice()
    {
        Release(_context, _device);
        (_context, _device) = (0, 0);
    }

    private CompositionGraphicsDevice CreateGraphics()
    {
        nint dxgi = 0, interop = 0, graphics = 0;
        try
        {
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(_device, in DxgiDevice, out dxgi));
            interop = Interface(Compositor, CompositorInterop);
            // ICompositorInterop.CreateGraphicsDevice
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Method(interop, 5))(
                interop, dxgi, &graphics));
            return CompositionGraphicsDevice.FromAbi(graphics);
        }
        finally
        {
            Release(graphics, interop, dxgi);
        }
    }

    // What the projection of the compositor does not show. To be released.
    private static nint Interface(object projected, Guid type)
    {
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(
            ((IWinRTObject)projected).NativeObject.ThisPtr, in type, out var pointer));
        return pointer;
    }

    private static void Release(params ReadOnlySpan<nint> pointers)
    {
        foreach (var pointer in pointers)
        {
            if (pointer != 0)
            {
                Marshal.Release(pointer);
            }
        }
    }

    // The compositor needs one on its thread. It lives as long as the program.
    private static void EnsureDispatcherQueue()
    {
        if (_dispatcherQueue == 0 && Windows.System.DispatcherQueue.GetForCurrentThread() is null)
        {
            const int currentThread = 2, noApartment = 0;
            Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(
                new DispatcherQueueOptions { Size = 12, ThreadType = currentThread, ApartmentType = noApartment },
                out _dispatcherQueue));
        }
    }

    private static void* Method(nint pointer, int index) => (*(void***)pointer)[index];

    private static readonly Guid Texture2D = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");
    private static readonly Guid DxgiDevice = new("54EC77FA-1377-44E6-8C32-88FD5F44C84C");

    private static readonly Guid Multithread = new("9B7E4E00-342C-4106-A19F-4F2704F689F0");
    private static readonly Guid CompositorDesktopInterop = new("29E691FA-4567-4DCA-B319-D0F207EB6807");
    private static readonly Guid CompositorInterop = new("25297D5C-3AD4-4C9C-B5CF-E36A38512330");
    private static readonly Guid DrawingSurfaceInterop = new("FD04E6E3-FE0C-4C3C-AB19-A07601A576EE");

    private struct D3D11Box
    {
        public int Left, Top, Front, Right, Bottom, Back;
    }

    private struct SurfacePoint
    {
        public int X, Y;
    }

    private struct DispatcherQueueOptions
    {
        public int Size, ThreadType, ApartmentType;
    }

    [DllImport("coremessaging.dll")]
    private static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out nint controller);

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(
        nint adapter, int driverType, nint software, int flags, nint levels, int levelCount, int sdkVersion,
        out nint device, out int level, out nint context);
}
