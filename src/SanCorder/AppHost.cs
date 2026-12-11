using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using SanCorder.Capture;
using SanCorder.Core;
using SanCorder.Interop;
using SanCorder.Library;
using SanCorder.UI;

namespace SanCorder;

/// <summary>Lives in the tray for the whole session. The window (and its WebView2) exists only while it is open.</summary>
public sealed class AppHost : ApplicationContext
{
    private readonly SettingsStore _settings = new();
    private readonly MediaLibrary _library = new();
    private readonly CaptureEngine _engine;
    private readonly HotkeyManager _hotkeys = new();
    private readonly TrayIcon _tray;
    private readonly ToastWindow _toast = new();
    private readonly IndicatorWindow _indicator = new();
    private readonly System.Windows.Forms.Timer _indicatorTimer = new() { Interval = 250 };
    private readonly System.Windows.Forms.Timer _suspendTimer = new() { Interval = 30000 };
    private readonly Api _api;
    private readonly SynchronizationContext _ui;
    private MainWindow? _window;
    private bool _exiting;
    private bool _hotkeysSuspended;

    public AppHost(bool startHidden)
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _settings.Load();
        Loc.Lang = _settings.Current.Language;
        _library.Load();
        _engine = new CaptureEngine(_settings, _library);
        _api = new Api(_settings, _library, _engine)
        {
            RunOnUi = f =>
            {
                var tcs = new TaskCompletionSource<object?>();
                _ui.Post(_ => { try { tcs.SetResult(f()); } catch (Exception ex) { tcs.SetException(ex); } }, null);
                return tcs.Task;
            },
            Owner = () => _window,
            SuspendHotkeys = on => _ui.Post(_ => { _hotkeysSuspended = on; RegisterHotkeys(); }, null),
            HotkeyStatus = () => new Dictionary<string, bool>(_hotkeys.Status),
            CopyImage = path => _ui.Post(_ => CopyImage(path), null),
        };
        _engine.HotkeyStatus = () => new Dictionary<string, bool>(_hotkeys.Status);
        _engine.Notify += n => _ui.Post(_ => ShowNotice(n), null);
        _engine.StateChanged += st => _ui.Post(_ => _tray.Update(st, _settings.Current.Hotkeys, _settings.Current.Replay.Enabled), null);
        _engine.CopyImageToClipboard = path => _ui.Post(_ => CopyImage(path), null);

        _tray = new TrayIcon();
        _tray.OpenRequested += ShowWindow;
        _tray.ReplayToggleRequested += ToggleReplay;
        _tray.SaveRequested += () => _ = _engine.SaveReplayAsync();
        _tray.RecordRequested += () => _ = _engine.ToggleRecordAsync();
        _tray.ShotRequested += () => _ = _engine.ScreenshotAsync();
        _tray.ExitRequested += Exit;
        _tray.Relabel(_settings.Current.Hotkeys);

        _toast.CreateControl();
        _ = _toast.Handle;
        _indicator.CreateControl();
        _ = _indicator.Handle;
        _indicatorTimer.Tick += (_, _) => UpdateIndicator();
        _indicatorTimer.Start();
        _suspendTimer.Tick += (_, _) => { _suspendTimer.Stop(); if (_hotkeysSuspended) { _hotkeysSuspended = false; RegisterHotkeys(); } };

        _settings.Changed += (old, now) => _ui.Post(_ => OnSettingsChanged(old, now), null);
        RegisterHotkeys();
        ApplyStartup(_settings.Current.General.StartWithWindows);

        Task.Run(async () =>
        {
            try { await Encoders.ProbeAsync(); } catch (Exception ex) { Log.Error("encoder probe", ex); }
            _engine.Start();
        });

        bool firstRun = !_settings.Current.General.FirstRunDone;
        if (!startHidden || firstRun) ShowWindow();
        if (firstRun) _settings.Mutate(s => s.General.FirstRunDone = true);
        StartShowListener();
    }

    private void OnSettingsChanged(AppSettings old, AppSettings now)
    {
        Loc.Lang = now.Language;
        _tray.Relabel(now.Hotkeys);
        if (old.Hotkeys.SaveReplay != now.Hotkeys.SaveReplay || old.Hotkeys.ToggleRecord != now.Hotkeys.ToggleRecord
            || old.Hotkeys.Screenshot != now.Hotkeys.Screenshot || old.Hotkeys.ToggleReplay != now.Hotkeys.ToggleReplay)
            RegisterHotkeys();
        if (old.General.StartWithWindows != now.General.StartWithWindows || old.General.StartMinimized != now.General.StartMinimized)
            ApplyStartup(now.General.StartWithWindows);
    }

    private void RegisterHotkeys()
    {
        var h = _settings.Current.Hotkeys;
        if (_hotkeysSuspended)
        {
            _hotkeys.Unregister("saveReplay"); _hotkeys.Unregister("toggleRecord"); _hotkeys.Unregister("screenshot"); _hotkeys.Unregister("toggleReplay");
            // the page that asked for this resumes them; if it never does (window hidden mid-edit), don't stay deaf
            _suspendTimer.Stop(); _suspendTimer.Start();
            return;
        }
        _suspendTimer.Stop();
        _hotkeys.Register("saveReplay", h.SaveReplay, () => _ = _engine.SaveReplayAsync());
        _hotkeys.Register("toggleRecord", h.ToggleRecord, () => _ = _engine.ToggleRecordAsync());
        _hotkeys.Register("screenshot", h.Screenshot, () => _ = _engine.ScreenshotAsync());
        _hotkeys.Register("toggleReplay", h.ToggleReplay, ToggleReplay);
        _api.Emit("hotkeys", new Dictionary<string, bool>(_hotkeys.Status));
    }

    /// <summary>Instant replay on/off without opening the app (hotkey, tray). Off stops all background capture.</summary>
    private void ToggleReplay()
    {
        bool on = !_settings.Current.Replay.Enabled;
        _settings.Mutate(s => s.Replay.Enabled = on);
        // "on" is announced by the engine once capture really starts; say it here only when nothing can start yet
        if (!on) { ShowNotice(new Notice("replayOff", Loc.T("replayOff"), Loc.T("replayOffSub"))); return; }
        var st = _engine.State();
        if (!st.TargetFound)
            ShowNotice(new Notice("replay", Loc.T("replayOn"), st.Watching.Count > 0 ? Loc.T("waitingFor", st.Watching[0]) : Loc.T("noSource")));
    }

    private void ShowNotice(Notice n)
    {
        var g = _settings.Current.General;
        // sound only for things the user just did (save, record, screenshot), not for replay starting by itself
        if (g.Sounds && n.Kind is "saved" or "recording" or "stopped" or "shot") Sounds.Play(n.Kind);
        if (!g.Notifications && n.Kind != "error") return;
        try { _toast.ShowNotice(n.Kind, n.Title, n.Sub); } catch (Exception ex) { Log.Error("toast", ex); }
    }

    private void UpdateIndicator()
    {
        try
        {
            var g = _settings.Current.General;
            var (hwnd, active) = _engine.Session;
            IntPtr mon = IntPtr.Zero;
            if (active && hwnd == IntPtr.Zero)
            {
                var mons = WindowList.Monitors();
                mon = (mons.Find(m => m.Index == _settings.Current.Target.Monitor) ?? mons.Find(m => m.Primary))?.Handle ?? IntPtr.Zero;
            }
            _indicator.Update(g.Indicator && active, hwnd, mon, g.IndicatorCorner);
        }
        catch (Exception ex) { Log.Warn("indicator: " + ex.Message); }
    }

    private static void CopyImage(string path)
    {
        try
        {
            using var img = Image.FromFile(path);
            Clipboard.SetImage(new Bitmap(img));
        }
        catch (Exception ex) { Log.Warn("clipboard: " + ex.Message); }
    }

    public void ShowWindow()
    {
        if (_window != null && !_window.IsDisposed)
        {
            if (_window.WindowState == FormWindowState.Minimized) _window.WindowState = FormWindowState.Normal;
            _window.Show();
            _window.Activate();
            Native.SetForegroundWindow(_window.Handle);
            return;
        }
        _window = new MainWindow(_api);
        _window.FormClosing += (_, e) =>
        {
            if (!_exiting && !_settings.Current.General.CloseToTray)
            {
                Exit();
            }
        };
        _window.FormClosed += (_, _) =>
        {
            _window = null;
            // release WebView2 memory while sitting in the tray
            GC.Collect(2, GCCollectionMode.Optimized, false);
        };
        _window.Show();
        _window.Activate();
    }

    private void StartShowListener()
    {
        var t = new Thread(() =>
        {
            using var show = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowEventName);
            // the installer signals this to close the app cleanly before replacing its files
            using var quit = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ExitEventName);
            var handles = new WaitHandle[] { show, quit };
            while (!_exiting)
            {
                int i = WaitHandle.WaitAny(handles, 1000);
                if (_exiting) break;
                if (i == 0) _ui.Post(_ => ShowWindow(), null);
                else if (i == 1) _ui.Post(_ => Exit(), null);
            }
        }) { IsBackground = true, Name = "show-listener" };
        t.Start();
    }

    private void ApplyStartup(bool on)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
            if (k == null) return;
            if (on) k.SetValue("SanCorder", $"\"{Application.ExecutablePath}\"" + (_settings.Current.General.StartMinimized ? " --tray" : ""));
            else if (k.GetValue("SanCorder") != null) k.DeleteValue("SanCorder", false);
        }
        catch (Exception ex) { Log.Warn("startup registry: " + ex.Message); }
    }

    public void Exit()
    {
        if (_exiting) return;
        _exiting = true;
        try { _window?.Close(); } catch { }
        _tray.Dispose();
        _hotkeys.Dispose();
        try { _engine.Dispose(); } catch (Exception ex) { Log.Error("engine dispose", ex); }
        _library.SaveNow();
        _settings.Save();
        _indicatorTimer.Dispose();
        _suspendTimer.Dispose();
        _indicator.Dispose();
        _toast.Dispose();
        ExitThread();
    }
}
