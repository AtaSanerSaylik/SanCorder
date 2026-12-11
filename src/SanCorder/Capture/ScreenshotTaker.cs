using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using SanCorder.Core;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace SanCorder.Capture;

/// <summary>Single-frame Windows.Graphics.Capture grab of a window or monitor, saved as PNG.</summary>
public static class ScreenshotTaker
{
    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        IntPtr CreateForWindow([In] IntPtr window, [In] ref Guid iid);
        IntPtr CreateForMonitor([In] IntPtr monitor, [In] ref Guid iid);
    }

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels, uint numLevels, uint sdk, out IntPtr device, out int level, out IntPtr context);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    private static readonly Guid IID_IGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid IID_IDXGIDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static IDirect3DDevice? _device;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static readonly object DeviceLock = new();

    public static IDirect3DDevice SharedDevice() { lock (DeviceLock) return Device(); }

    public static GraphicsCaptureItem CreateItemFor(IntPtr hwnd, IntPtr hmonitor) => CreateItem(hwnd, hmonitor);

    private static IDirect3DDevice Device()
    {
        if (_device != null) return _device;
        int hr = D3D11CreateDevice(IntPtr.Zero, 1 /* hardware */, IntPtr.Zero, 0x20 /* BGRA */, IntPtr.Zero, 0, 7, out var dev, out _, out var ctx);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        try
        {
            var iid = IID_IDXGIDevice;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(dev, ref iid, out var dxgi));
            try
            {
                Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out var inspectable));
                _device = WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
                Marshal.Release(inspectable);
            }
            finally { Marshal.Release(dxgi); }
        }
        finally
        {
            Marshal.Release(ctx);
            Marshal.Release(dev);
        }
        return _device!;
    }

    private static GraphicsCaptureItem CreateItem(IntPtr hwnd, IntPtr hmonitor)
    {
        var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var iid = IID_IGraphicsCaptureItem;
        IntPtr ptr = hwnd != IntPtr.Zero ? interop.CreateForWindow(hwnd, ref iid) : interop.CreateForMonitor(hmonitor, ref iid);
        try { return GraphicsCaptureItem.FromAbi(ptr); }
        finally { Marshal.Release(ptr); }
    }

    /// <summary>Captures and writes a PNG. Returns (width, height).</summary>
    public static async Task<(int w, int h)> CaptureAsync(IntPtr hwnd, IntPtr hmonitor, string pngPath, bool cursor = false)
    {
        await Gate.WaitAsync();
        try
        {
            var device = SharedDevice();
            var item = CreateItem(hwnd, hmonitor);
            using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, item.Size);
            using var session = pool.CreateCaptureSession(item);
            try { session.IsCursorCaptureEnabled = cursor; } catch { }
            try { session.IsBorderRequired = false; } catch { }
            var tcs = new TaskCompletionSource<Direct3D11CaptureFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
            pool.FrameArrived += (p, _) =>
            {
                var f = p.TryGetNextFrame();
                if (f != null && !tcs.TrySetResult(f)) f.Dispose();
            };
            session.StartCapture();
            var done = await Task.WhenAny(tcs.Task, Task.Delay(2000));
            if (done != tcs.Task) throw new TimeoutException("no frame");
            using var frame = tcs.Task.Result;
            using var bmp = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface, BitmapAlphaMode.Ignore);
            Directory.CreateDirectory(Path.GetDirectoryName(pngPath)!);
            using (var fs = new FileStream(pngPath, FileMode.Create, FileAccess.ReadWrite))
            using (var ras = fs.AsRandomAccessStream())
            {
                var enc = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, ras);
                enc.SetSoftwareBitmap(bmp);
                await enc.FlushAsync();
            }
            return (bmp.PixelWidth, bmp.PixelHeight);
        }
        finally { Gate.Release(); }
    }

}
