using System;
using System.Drawing;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using SanCorder.Core;
using SanCorder.Interop;

namespace SanCorder.UI;

/// <summary>The app window: a WebView2 hosting ui/index.html. Disposed entirely when hidden to the tray.</summary>
public sealed class MainWindow : Form
{
    private readonly WebView2 _web;
    private readonly Api _api;
    private bool _ready;
    private static readonly string BoundsFile = Path.Combine(Paths.Local, "window.json");

    public MainWindow(Api api)
    {
        _api = api;
        Text = "SanCorder";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        BackColor = Color.FromArgb(0x11, 0x12, 0x14);
        MinimumSize = new Size(1000, 660);
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1320, 840);
        AutoScaleMode = AutoScaleMode.Dpi;
        RestoreBounds_();

        _web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor };
        Controls.Add(_web);
        MediaHosts.Added += OnHostAdded;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.ApplyDarkChrome(Handle, 0x111214, 0xD9D5CF, 0x24262B);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try { await InitWebAsync(); }
        catch (Exception ex)
        {
            Log.Error("webview init", ex);
            MessageBox.Show(this, "WebView2: " + ex.Message, "SanCorder", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task InitWebAsync()
    {
        var opts = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required --disable-features=msSmartScreenProtection,Translate");
        var env = await CoreWebView2Environment.CreateAsync(null, Paths.WebViewData, opts);
        await _web.EnsureCoreWebView2Async(env);
        var core = _web.CoreWebView2;
        var s = core.Settings;
        s.AreDefaultContextMenusEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;
#if DEBUG
        s.AreDevToolsEnabled = true;
#else
        s.AreDevToolsEnabled = Environment.GetCommandLineArgs().Length > 1 && Array.IndexOf(Environment.GetCommandLineArgs(), "--devtools") > 0;
#endif
        core.SetVirtualHostNameToFolderMapping(MediaHosts.App, Paths.UiDir, CoreWebView2HostResourceAccessKind.Allow);
        core.SetVirtualHostNameToFolderMapping(MediaHosts.Lib, Paths.Library, CoreWebView2HostResourceAccessKind.Allow);
        core.SetVirtualHostNameToFolderMapping(MediaHosts.Cache, Paths.Cache, CoreWebView2HostResourceAccessKind.Allow);
        foreach (var (host, dir) in MediaHosts.All())
            core.SetVirtualHostNameToFolderMapping(host, dir, CoreWebView2HostResourceAccessKind.Allow);

        // The page talks to the native side (files, folders, capture). Only SanCorder's own page may do that: the
        // WebView never leaves https://app.sancorder/, never opens frames or windows, and messages or permission
        // requests from any other origin are ignored.
        core.NavigationStarting += (_, a) => { if (!IsAppUri(a.Uri)) { a.Cancel = true; Log.Warn("blocked navigation: " + a.Uri); } };
        core.FrameNavigationStarting += (_, a) => { a.Cancel = true; };
        core.NewWindowRequested += (_, a) => { a.Handled = true; };
        core.DownloadStarting += (_, a) => { a.Cancel = true; };
        core.PermissionRequested += (_, a) =>
        {
            bool ours = IsAppUri(a.Uri);
            a.State = ours && a.PermissionKind is CoreWebView2PermissionKind.Camera or CoreWebView2PermissionKind.Microphone or CoreWebView2PermissionKind.ClipboardRead
                ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
        };
        core.WebMessageReceived += (_, a) =>
        {
            if (!IsAppUri(a.Source)) { Log.Warn("message from foreign origin ignored: " + a.Source); return; }
            string msg;
            try { msg = a.TryGetWebMessageAsString(); } catch { return; }
            _ = _api.HandleAsync(msg, Post);
        };
        core.NavigationCompleted += (_, _) => { _ready = true; };
        core.ContainsFullScreenElementChanged += (_, _) => SetFullScreen(core.ContainsFullScreenElement);
        _api.Attach(Post);
        core.Navigate($"https://{MediaHosts.App}/index.html");
    }

    private static bool IsAppUri(string? uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
        && string.Equals(u.Host, MediaHosts.App, StringComparison.OrdinalIgnoreCase) && u.IsDefaultPort;

    private void OnHostAdded(string host, string dir)
    {
        if (IsDisposed) return;
        void Map() { try { _web.CoreWebView2?.SetVirtualHostNameToFolderMapping(host, dir, CoreWebView2HostResourceAccessKind.Allow); } catch { } }
        if (InvokeRequired) Invoke(Map); else Map();
    }

    /// <summary>Thread-safe post to the page.</summary>
    public void Post(string json)
    {
        if (IsDisposed || !IsHandleCreated) return;
        void Send()
        {
            try { if (!IsDisposed && _web.CoreWebView2 != null) _web.CoreWebView2.PostWebMessageAsString(json); } catch { }
        }
        if (InvokeRequired) { try { BeginInvoke(Send); } catch { } }
        else Send();
    }

    public bool Ready => _ready;

    // ---------------------------------------------------------------- full screen
    // A page element in full screen (the player) only fills the WebView by default, which is the inside of this
    // window. Make the window cover its whole monitor as well, so it is real full screen, and put it back after.
    private bool _fullScreen;
    private FormWindowState _fsPrevState;
    private FormBorderStyle _fsPrevBorder;
    private Rectangle _fsPrevBounds;

    private void SetFullScreen(bool on)
    {
        if (on == _fullScreen || IsDisposed) return;
        SuspendLayout();
        if (on)
        {
            _fsPrevState = WindowState;
            _fsPrevBorder = FormBorderStyle;
            _fsPrevBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            var screen = Screen.FromHandle(Handle).Bounds;
            _fullScreen = true;
            if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            Bounds = screen;
            Activate();
        }
        else
        {
            _fullScreen = false;
            FormBorderStyle = _fsPrevBorder;
            Bounds = _fsPrevBounds;
            if (_fsPrevState == FormWindowState.Maximized) WindowState = FormWindowState.Maximized;
        }
        ResumeLayout(true);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        SaveBounds();
        MediaHosts.Added -= OnHostAdded;
        _api.Detach(Post);
        base.OnFormClosing(e);
    }

    private sealed class SavedBounds { public int X { get; set; } public int Y { get; set; } public int W { get; set; } public int H { get; set; } public bool Max { get; set; } }

    private void SaveBounds()
    {
        try
        {
            // closed while in full screen: remember the window as it was before, not the whole monitor
            var r = _fullScreen ? _fsPrevBounds : WindowState == FormWindowState.Normal ? new Rectangle(Location, Size) : RestoreBounds;
            bool max = _fullScreen ? _fsPrevState == FormWindowState.Maximized : WindowState == FormWindowState.Maximized;
            File.WriteAllText(BoundsFile, JsonSerializer.Serialize(new SavedBounds { X = r.X, Y = r.Y, W = r.Width, H = r.Height, Max = max }));
        }
        catch { }
    }

    private void RestoreBounds_()
    {
        try
        {
            if (!File.Exists(BoundsFile)) return;
            var b = JsonSerializer.Deserialize<SavedBounds>(File.ReadAllText(BoundsFile));
            if (b == null || b.W < 600) return;
            var rect = new Rectangle(b.X, b.Y, b.W, b.H);
            foreach (var sc in Screen.AllScreens)
            {
                if (sc.WorkingArea.IntersectsWith(rect))
                {
                    StartPosition = FormStartPosition.Manual;
                    Location = rect.Location; Size = rect.Size;
                    if (b.Max) WindowState = FormWindowState.Maximized;
                    return;
                }
            }
        }
        catch { }
    }
}
