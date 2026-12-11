using System;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using SanCorder.Core;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace SanCorder.Capture;

/// <summary>
/// Keeps one Windows.Graphics.Capture session open on the target while the capture page is showing, so its
/// preview is live. The session closes itself a few seconds after the page stops asking for frames.
/// </summary>
public sealed class LivePreview : IDisposable
{
    private const int Width = 720;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _encode = new(1, 1);
    private Direct3D11CaptureFramePool? _pool;
    private GraphicsCaptureSession? _session;
    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFrame? _latest;
    private SizeInt32 _size;
    private IntPtr _hwnd, _hmon;
    private double _lastAsk;
    private Timer? _idle;
    private string? _lastUrl;

    public async Task<string?> FrameAsync(IntPtr hwnd, IntPtr hmon)
    {
        _lastAsk = Clock.Now;
        try
        {
            lock (_lock)
            {
                if (_session == null || hwnd != _hwnd || hmon != _hmon) OpenLocked(hwnd, hmon);
                _idle ??= new Timer(_ => { if (Clock.Now - _lastAsk > 3) Stop(); }, null, 1000, 1000);
            }
        }
        catch (Exception ex) { Log.Warn("preview open: " + ex.Message); Stop(); return null; }

        // the first frame of a new session takes a moment
        for (int i = 0; i < 20 && _lastUrl == null; i++)
        {
            lock (_lock) if (_latest != null) break;
            await Task.Delay(25);
        }
        await _encode.WaitAsync();
        try
        {
            // Windows only delivers a frame when the picture changes; with no new frame the last JPEG stands.
            Direct3D11CaptureFrame? frame;
            lock (_lock)
            {
                frame = _latest;
                if (frame == null) return _lastUrl;
                _latest = null;
            }
            SoftwareBitmap bmp;
            using (frame) bmp = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface, BitmapAlphaMode.Ignore);
            using (bmp)
            {
                using var ras = new InMemoryRandomAccessStream();
                var enc = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, ras,
                    new[] { new System.Collections.Generic.KeyValuePair<string, BitmapTypedValue>("ImageQuality", new BitmapTypedValue(0.72f, Windows.Foundation.PropertyType.Single)) });
                enc.SetSoftwareBitmap(bmp);
                int w = Math.Min(Width, bmp.PixelWidth);
                enc.BitmapTransform.ScaledWidth = (uint)w;
                enc.BitmapTransform.ScaledHeight = (uint)Math.Max(1, Math.Round(bmp.PixelHeight * (w / (double)bmp.PixelWidth)));
                enc.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
                await enc.FlushAsync();
                var bytes = new byte[ras.Size];
                ras.Seek(0);
                await ras.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
                _lastUrl = "data:image/jpeg;base64," + Convert.ToBase64String(bytes);
                return _lastUrl;
            }
        }
        catch (Exception ex) { Log.Warn("preview frame: " + ex.Message); return _lastUrl; }
        finally { _encode.Release(); }
    }

    private void OpenLocked(IntPtr hwnd, IntPtr hmon)
    {
        CloseLocked();
        _hwnd = hwnd; _hmon = hmon;
        var item = ScreenshotTaker.CreateItemFor(hwnd, hmon);
        _item = item;
        _size = item.Size;
        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(ScreenshotTaker.SharedDevice(), DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _size);
        _pool.FrameArrived += OnFrame;
        item.Closed += (_, _) => Stop();
        _session = _pool.CreateCaptureSession(item);
        try { _session.IsCursorCaptureEnabled = false; } catch { }
        try { _session.IsBorderRequired = false; } catch { }
        _session.StartCapture();
    }

    private void OnFrame(Direct3D11CaptureFramePool pool, object _)
    {
        var f = pool.TryGetNextFrame();
        if (f == null) return;
        lock (_lock)
        {
            if (pool != _pool) { f.Dispose(); return; }
            _latest?.Dispose();
            _latest = f;
            if (f.ContentSize.Width != _size.Width || f.ContentSize.Height != _size.Height)
            {
                _size = f.ContentSize;
                try { pool.Recreate(ScreenshotTaker.SharedDevice(), DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _size); } catch { }
            }
        }
    }

    private void CloseLocked()
    {
        _latest?.Dispose(); _latest = null;
        if (_pool != null) _pool.FrameArrived -= OnFrame;
        try { _session?.Dispose(); } catch { }
        try { _pool?.Dispose(); } catch { }
        _session = null; _pool = null; _item = null;
        _hwnd = IntPtr.Zero; _hmon = IntPtr.Zero;
        _lastUrl = null;
    }

    public void Stop()
    {
        lock (_lock)
        {
            CloseLocked();
            _idle?.Dispose(); _idle = null;
        }
    }

    public void Dispose() => Stop();
}
