using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SanCorder.Capture.Audio;
using SanCorder.Core;
using SanCorder.Interop;
using SanCorder.Library;

namespace SanCorder.Capture;

public sealed class EngineState
{
    public string Phase { get; set; } = "idle";      // idle | nosource | waiting | buffering | error
    /// <summary>Names of the remembered apps SanCorder is watching for (window mode).</summary>
    public List<string> Watching { get; set; } = new();
    public bool Recording { get; set; }
    public double RecordSeconds { get; set; }
    public bool Saving { get; set; }
    public string TargetMode { get; set; } = "monitor";
    public string? TargetName { get; set; }
    public string? TargetExe { get; set; }
    public string? TargetIcon { get; set; }
    public bool TargetFound { get; set; }
    public double BufferSeconds { get; set; }
    public double BufferTarget { get; set; }
    public long BufferBytes { get; set; }
    public long AudioBytes { get; set; }
    public string? Encoder { get; set; }
    public string? Codec { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int Fps { get; set; }
    public bool CamActive { get; set; }
    public string? Error { get; set; }
    public Dictionary<string, bool> Hotkeys { get; set; } = new();
}

public sealed record Notice(string Kind, string Title, string? Sub);

/// <summary>Coordinates capture sessions: watches for the chosen window, runs the replay buffer, recordings and screenshots.</summary>
public sealed class CaptureEngine : IDisposable
{
    private readonly SettingsStore _settings;
    private readonly MediaLibrary _library;
    private readonly AudioEngine _audio = new();
    private readonly object _lock = new();
    private Timer? _tick;
    private VideoSource? _screen, _cam;
    private RecordingWriter? _rec;
    private MediaItem? _recItem;
    private VideoProfile? _profile;
    private IntPtr _sessionHwnd, _lastSessionHwnd;
    private bool _sessionForRecordingOnly;
    private double _retryAt;
    private string? _error;
    // clips being written (a second Alt+F10 while the first is still writing makes its own clip)
    private int _savingCount;
    private bool _saving => Volatile.Read(ref _savingCount) > 0;
    private bool _pendingRestart;
    private int _ticking;
    private bool _camTriedPlain;

    // last resolved target
    private IntPtr _targetHwnd;
    private uint _targetPid;
    private WindowEntry? _targetWindow;
    private HashSet<IntPtr> _seenWindows = new();
    private bool _seenInit;
    /// <summary>Target the "instant replay on" notice was last shown for; restarts for the same target stay quiet.</summary>
    private string? _announced;

    public Func<Dictionary<string, bool>>? HotkeyStatus { get; set; }
    public event Action<EngineState>? StateChanged;
    public event Action<Notice>? Notify;
    public Action<string>? CopyImageToClipboard { get; set; }
    public AudioEngine Audio => _audio;

    public CaptureEngine(SettingsStore settings, MediaLibrary library)
    {
        _settings = settings;
        _library = library;
        _settings.Changed += OnSettingsChanged;
    }

    public void Start() => _tick = new Timer(_ => Tick(), null, 300, 1500);

    private AppSettings S => _settings.Current;

    // ------------------------------------------------------------------ target / session lifecycle

    /// <summary>
    /// Window mode watches every remembered app. The window being captured is kept while it exists; a remembered
    /// app that has just opened takes over (that is the "start when my game opens" behaviour); otherwise the
    /// foreground app wins, then the most recently chosen one.
    /// </summary>
    private readonly object _resolveLock = new();
    private IntPtr _preferHwnd;   // the window the user just picked; wins over the one being captured

    /// <summary>The user picked this window in the source picker: capture it next, even if another remembered app is being captured.</summary>
    public void PreferWindow(IntPtr hwnd) { lock (_resolveLock) _preferHwnd = hwnd; }

    private void ResolveTarget()
    {
        lock (_resolveLock) ResolveTargetCore();
    }

    private void ResolveTargetCore()
    {
        var t = S.Target;
        WindowEntry? pick = null;
        if (t.Mode == "window" && t.Apps.Count > 0)
        {
            var wins = WindowList.Enumerate();
            var open = new List<(WindowEntry w, int rank)>();
            for (int i = 0; i < t.Apps.Count; i++)
            {
                var a = t.Apps[i];
                var w = WindowList.Pick(wins, a.Exe, a.ClassName, a.Title);
                if (w != null) open.Add((w, i));
            }
            var now = new HashSet<IntPtr>(open.Select(o => o.w.Hwnd));
            var fresh = _seenInit ? open.Where(o => !_seenWindows.Contains(o.w.Hwnd)).ToList() : new();
            _seenWindows = now; _seenInit = true;

            IntPtr fg = Native.GetForegroundWindow();
            Native.GetWindowThreadProcessId(fg, out uint fgPid);
            var keep = _sessionHwnd != IntPtr.Zero ? _sessionHwnd : _lastSessionHwnd;
            var current = open.FirstOrDefault(o => o.w.Hwnd == keep).w;
            var preferred = _preferHwnd != IntPtr.Zero ? wins.FirstOrDefault(w => w.Hwnd == _preferHwnd) : null;
            if (preferred == null) _preferHwnd = IntPtr.Zero;
            if (preferred != null && _sessionHwnd == preferred.Hwnd) { _preferHwnd = IntPtr.Zero; current = preferred; preferred = null; }
            if (preferred != null) pick = preferred;
            else if (fresh.Count > 0) pick = fresh.OrderBy(o => o.rank).First().w;
            else if (current != null) pick = current;
            else pick = open.FirstOrDefault(o => o.w.Hwnd == fg || o.w.Pid == fgPid).w ?? open.OrderBy(o => o.rank).Select(o => o.w).FirstOrDefault();
        }
        _targetWindow = pick;
        _targetHwnd = pick?.Hwnd ?? IntPtr.Zero;
        _targetPid = pick?.Pid ?? 0;
    }

    private bool TargetAvailable => S.Target.Mode == "monitor" || _targetHwnd != IntPtr.Zero;

    private string TargetKey => S.Target.Mode == "monitor" ? "monitor:" + S.Target.Monitor : (_targetWindow?.Exe ?? "").ToLowerInvariant();

    /// <summary>Window or monitor currently being captured (for the on-screen indicator).</summary>
    /// <remarks>Read without the engine lock on purpose: the UI thread polls this and must never wait on a session start.</remarks>
    public (IntPtr hwnd, bool active) Session => (_sessionHwnd, _screen != null);

    private void Tick()
    {
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try
        {
            ResolveTarget();
            var s = S;
            bool wantBuffer = s.Replay.Enabled && s.Replay.AutoStart && TargetAvailable;
            lock (_lock)
            {
                bool running = _screen != null;
                if (running && _rec == null)
                {
                    bool windowChanged = s.Target.Mode == "window" && _targetHwnd != IntPtr.Zero && _sessionHwnd != _targetHwnd;
                    if (windowChanged || _pendingRestart) { StopSessionLocked(notify: false); running = false; _pendingRestart = false; }
                    else if (!wantBuffer && !_sessionForRecordingOnly) { StopSessionLocked(notify: s.Replay.Enabled); running = false; }
                }
                if (!running && wantBuffer && Clock.Now >= _retryAt)
                    StartSessionLocked(forRecording: false);
            }
            Publish();
        }
        catch (Exception ex) { Log.Error("engine tick", ex); }
        finally { Interlocked.Exchange(ref _ticking, 0); }
    }

    private bool StartSessionLocked(bool forRecording)
    {
        var s = S;
        IntPtr hwnd = s.Target.Mode == "window" ? _targetHwnd : IntPtr.Zero;
        if (s.Target.Mode == "window" && hwnd == IntPtr.Zero) return false;
        int nw, nh, refresh;
        IntPtr hmon = IntPtr.Zero;
        if (hwnd != IntPtr.Zero)
        {
            if (Native.IsIconic(hwnd)) return false;
            Native.GetClientRect(hwnd, out var rc);
            nw = rc.Width; nh = rc.Height;
            if (nw < 64 || nh < 64) return false;
            refresh = WindowList.RefreshRateFor(hwnd);
        }
        else
        {
            var mons = WindowList.Monitors();
            var mon = mons.FirstOrDefault(m => m.Index == s.Target.Monitor) ?? mons.FirstOrDefault(m => m.Primary) ?? mons.FirstOrDefault();
            if (mon == null) return false;
            hmon = mon.Handle; nw = mon.Width; nh = mon.Height; refresh = mon.Refresh;
        }

        var profile = Encoders.Resolve(s.Quality, nw, nh, refresh);
        double ringSeconds = s.Replay.Enabled ? s.Replay.Seconds : 10;
        var screen = new VideoSource("screen", ringSeconds, profile.Fps) { Width = profile.Width, Height = profile.Height, Codec = profile.Codec };
        screen.Exited += OnScreenExited;
        try
        {
            screen.Start(Encoders.ScreenCaptureArgs(profile, (ulong)hwnd.ToInt64(), (ulong)hmon.ToInt64(), s.Quality.CaptureCursor));
        }
        catch (Exception ex)
        {
            Log.Error("capture start", ex);
            _error = "start";
            _retryAt = Clock.Now + 15;
            return false;
        }
        _screen = screen;
        _profile = profile;
        _sessionHwnd = hwnd;
        _sessionForRecordingOnly = forRecording;
        _error = null;
        _audio.Start(s.Audio, ringSeconds + 20, _targetPid);
        if (s.Webcam.Enabled) StartCamLocked(ringSeconds);
        // Announce only when replay starts for a new game/app, never for a restart after a settings change.
        if (!forRecording && _announced != TargetKey)
        {
            _announced = TargetKey;
            Raise(new Notice("replay", Loc.T("replayOn"), _targetWindow != null ? AppTitle() : null));
        }
        return true;
    }

    private string AppTitle()
    {
        var w = _targetWindow;
        if (w == null) return "";
        return Audio_AppName(w.Exe, w.ExePath);
    }

    private static string Audio_AppName(string exe, string? path) => AudioSources.AppName(exe, path);

    private void StartCamLocked(double ringSeconds)
    {
        var w = S.Webcam;
        string? device = w.Device;
        if (string.IsNullOrEmpty(device))
        {
            device = Webcams.ListAsync().GetAwaiter().GetResult().FirstOrDefault(d => !d.Contains("Virtual", StringComparison.OrdinalIgnoreCase));
            if (device == null) return;
        }
        var cam = new VideoSource("cam", ringSeconds, w.Fps) { Width = w.Width, Height = w.Height, Codec = "h264", Priority = System.Diagnostics.ProcessPriorityClass.BelowNormal };
        cam.Exited += OnCamExited;
        try
        {
            cam.Start(Encoders.WebcamArgs(device, w.Width, w.Height, w.Fps, mjpeg: !_camTriedPlain));
            _cam = cam;
        }
        catch (Exception ex) { Log.Warn("webcam start: " + ex.Message); }
    }

    private void OnCamExited(VideoSource src, bool unexpected)
    {
        if (!unexpected) return;
        lock (_lock)
        {
            if (_cam != src) return;
            _cam = null;
            bool hadData = src.GotData;
            src.Dispose();
            if (!hadData && !_camTriedPlain && _screen != null)
            {
                _camTriedPlain = true; // the camera probably has no MJPEG mode at this size: retry with its default format
                StartCamLocked(_screen.Ring.MaxSeconds);
            }
        }
        Publish();
    }

    private void OnScreenExited(VideoSource src, bool unexpected)
    {
        if (!unexpected) return;
        Task.Run(async () =>
        {
            RecordingWriter? rec = null; MediaItem? recItem = null;
            bool hadData = src.GotData;
            lock (_lock)
            {
                if (_screen != src) return;
                rec = _rec; recItem = _recItem; _rec = null; _recItem = null;
            }
            if (rec != null && recItem != null) await FinishRecordingAsync(rec, recItem, stopSessionAfter: false);
            lock (_lock)
            {
                if (_screen != src) return;
                StopSessionLocked(notify: hadData);
                if (!hadData)
                {
                    _error = "encoder";
                    _retryAt = Clock.Now + 12;
                    Log.Warn("capture produced no data: " + src.ErrorTail);
                }
                else _retryAt = Clock.Now + 2;
            }
            Publish();
        });
    }

    private void StopSessionLocked(bool notify)
    {
        var screen = _screen; var cam = _cam;
        if (_sessionHwnd != IntPtr.Zero) _lastSessionHwnd = _sessionHwnd;
        _screen = null; _cam = null; _profile = null; _sessionHwnd = IntPtr.Zero;
        _sessionForRecordingOnly = false;
        _camTriedPlain = false;
        screen?.Dispose();
        cam?.Dispose();
        _audio.Stop();
        BlockPool.Trim(32L * 1024 * 1024);
        if (screen != null && notify && _announced != null)
        {
            Raise(new Notice("replayOff", Loc.T("replayOff"), null));
            _announced = null;
        }
        GC.Collect(2, GCCollectionMode.Optimized, false);
    }

    private void OnSettingsChanged(AppSettings old, AppSettings now)
    {
        Loc.Lang = now.Language;
        // Window choices are settled by Tick (it moves to another window when the pick changes); only a change of
        // mode or monitor needs a fresh session here. Re-ordering or forgetting remembered apps must not restart.
        bool targetMoved = old.Target.Mode != now.Target.Mode || (now.Target.Mode == "monitor" && old.Target.Monitor != now.Target.Monitor);
        bool restart = !Same(old.Quality, now.Quality) || targetMoved
            || old.Webcam.Enabled != now.Webcam.Enabled || old.Webcam.Device != now.Webcam.Device
            || old.Webcam.Width != now.Webcam.Width || old.Webcam.Fps != now.Webcam.Fps
            || old.Replay.Seconds != now.Replay.Seconds || old.Replay.Enabled != now.Replay.Enabled;
        if (!Same(old.Audio, now.Audio)) _audio.Update(now.Audio, _targetPid);
        if (old.Replay.Enabled && !now.Replay.Enabled) _announced = null;
        if (restart)
        {
            lock (_lock)
            {
                if (_rec != null) _pendingRestart = true;
                else if (_screen != null) { StopSessionLocked(notify: false); _retryAt = 0; }
            }
            Task.Run(Tick);
        }
        else if (!Same(old.Target, now.Target)) Task.Run(Tick);
    }

    private static bool Same<T>(T a, T b) => JsonSerializer.Serialize(a, Json.Compact) == JsonSerializer.Serialize(b, Json.Compact);

    // ------------------------------------------------------------------ actions

    public async Task SaveReplayAsync()
    {
        VideoSource? screen; VideoSource? cam;
        lock (_lock) { screen = _screen; cam = _cam; }
        if (screen == null || !screen.GotData || !S.Replay.Enabled)
        {
            Raise(new Notice("info", Loc.T("noBuffer"), null));
            return;
        }
        Interlocked.Increment(ref _savingCount);
        Publish();
        try
        {
            var s = S;
            double now = Clock.Now;
            var snap = screen.Ring.Snapshot(now - s.Replay.Seconds);
            if (snap == null) return;
            RingSnapshot? camSnap = cam?.GotData == true ? cam.Ring.Snapshot(snap.WallStart) : null;
            // The moment is captured now: say so (sound + notice) right away. Writing the files takes a few more
            // seconds; before 0.2.3 the notice waited for that, so it seemed the key worked 3-5 s late.
            Raise(new Notice("saved", Loc.T("clipSaved"), Loc.T("lastN", Loc.Duration(Math.Round(snap.Duration)))));
            var created = DateTime.Now;
            var item = NewClipItem("replay", created);
            var dir = item.DraftDir!;
            Directory.CreateDirectory(dir);
            double camOffset = 0;
            await Task.Run(() =>
            {
                using (snap) snap.WriteTs(Path.Combine(dir, "src.ts"));
                if (camSnap != null) using (camSnap) camSnap.WriteTs(Path.Combine(dir, "cam.ts"));
            });
            if (camSnap != null) camOffset = camSnap.WallStart - snap.WallStart;
            var audio = await Task.Run(() => ClipBuilder.DumpAudio(_audio, dir, snap.WallStart, snap.Duration));
            item.Duration = snap.Duration;
            var done = await ClipBuilder.FinalizeAsync(item, dir, Path.Combine(dir, "src.ts"), audio,
                camSnap != null ? Path.Combine(dir, "cam.ts") : null, camOffset, s);
            if (done == null) { Raise(new Notice("error", Loc.T("failed"), null)); TryDelete(dir); return; }
            _library.Add(done);
        }
        catch (Exception ex) { Log.Error("save replay", ex); Raise(new Notice("error", Loc.T("failed"), null)); }
        finally { Interlocked.Decrement(ref _savingCount); Publish(); }
    }

    private MediaItem NewClipItem(string origin, DateTime created)
    {
        var id = MediaLibrary.NewId();
        var w = _targetWindow;
        return new MediaItem
        {
            Id = id, Type = "clip", Origin = origin, Created = created, Folder = id,
            App = w != null ? AppTitle() : null, AppExe = w?.Exe, AppIcon = IconCache.DataUrl(w?.ExePath),
            Fps = _profile?.Fps ?? 0, Width = _profile?.Width ?? 0, Height = _profile?.Height ?? 0,
        };
    }

    public async Task ToggleRecordAsync()
    {
        RecordingWriter? rec; MediaItem? item;
        lock (_lock) { rec = _rec; item = _recItem; }
        if (rec != null)
        {
            lock (_lock) { if (_rec != rec) return; _rec = null; _recItem = null; }
            await FinishRecordingAsync(rec, item!, stopSessionAfter: true);
            return;
        }

        VideoSource? screen;
        lock (_lock)
        {
            if (_screen == null)
            {
                ResolveTarget();
                var t = S.Target;
                // Never fall back to the whole screen: if the chosen app isn't open there is nothing to record.
                if (t.Mode == "window" && t.Apps.Count == 0) { Raise(new Notice("info", Loc.T("noSource"), null)); return; }
                if (t.Mode == "window" && _targetHwnd == IntPtr.Zero)
                {
                    var names = t.Apps.Take(2).Select(a => a.Name ?? AudioSources.AppName(a.Exe, a.ExePath));
                    Raise(new Notice("info", Loc.T("notOpen", string.Join(", ", names)), null));
                    return;
                }
                if (!StartSessionLocked(forRecording: true)) { Raise(new Notice("error", Loc.T("failed"), null)); return; }
            }
            screen = _screen;
        }
        // wait until the encoder delivered its first keyframe
        for (int i = 0; i < 80 && screen != null && screen.Ring.Header.Length == 0; i++) await Task.Delay(50);
        lock (_lock)
        {
            if (_screen == null || _screen.Ring.Header.Length == 0) { Raise(new Notice("error", Loc.T("failed"), null)); return; }
            var created = DateTime.Now;
            var it = NewClipItem("recording", created);
            _rec = new RecordingWriter(it.DraftDir!, _screen, _cam, _audio);
            _recItem = it;
        }
        Raise(new Notice("recording", Loc.T("recording"), Loc.T("sub.record")));
        Publish();
    }

    private async Task FinishRecordingAsync(RecordingWriter rec, MediaItem item, bool stopSessionAfter)
    {
        Interlocked.Increment(ref _savingCount);
        Publish();
        try
        {
            var res = await Task.Run(rec.Stop);
            rec.Dispose();
            bool replayKeepsRunning;
            lock (_lock)
            {
                if (stopSessionAfter && _screen != null && (_sessionForRecordingOnly || !(S.Replay.Enabled && TargetAvailable)))
                    StopSessionLocked(notify: false);
                if (_pendingRestart && _screen != null) { StopSessionLocked(notify: false); _pendingRestart = false; }
                replayKeepsRunning = S.Replay.Enabled && TargetAvailable;
            }
            // Stopping a recording doesn't stop instant replay, which keeps capturing in the background. Say so,
            // otherwise the capture cost that remains looks like something left running by mistake.
            string clock = FormatClock(res.Duration);
            Raise(new Notice("stopped", Loc.T("stopped"), replayKeepsRunning ? Loc.T("stillOn", clock) : clock));
            item.Duration = res.Duration;
            var done = await ClipBuilder.FinalizeAsync(item, res.Dir, res.Ts, res.Audio, res.CamTs, res.CamOffset, S);
            if (done == null) { Raise(new Notice("error", Loc.T("failed"), null)); return; }
            _library.Add(done);
        }
        catch (Exception ex) { Log.Error("finish recording", ex); }
        finally { Interlocked.Decrement(ref _savingCount); Publish(); }
    }

    public async Task ScreenshotAsync()
    {
        try
        {
            ResolveTarget();
            IntPtr hwnd = S.Target.Mode == "window" && _targetHwnd != IntPtr.Zero && !Native.IsIconic(_targetHwnd) ? _targetHwnd : IntPtr.Zero;
            IntPtr hmon = IntPtr.Zero;
            if (hwnd == IntPtr.Zero)
            {
                Native.GetCursorPos(out var pt);
                hmon = Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTOPRIMARY);
            }
            var now = DateTime.Now;
            var folder = string.IsNullOrWhiteSpace(S.Output.ScreenshotFolder) ? Paths.DefaultScreenshotFolder : S.Output.ScreenshotFolder!;
            var path = Paths.UniqueFile(folder, MediaLibrary.ShotBaseName(now), ".png");
            var (w, h) = await ScreenshotTaker.CaptureAsync(hwnd, hmon, path);
            var win = hwnd != IntPtr.Zero ? _targetWindow : null;
            _library.Add(new MediaItem
            {
                Id = MediaLibrary.NewId(), Type = "image", Origin = "screenshot", Created = now, FilePath = path,
                Width = w, Height = h, App = win != null ? AppTitle() : null, AppExe = win?.Exe, AppIcon = IconCache.DataUrl(win?.ExePath),
                Bytes = new FileInfo(path).Length,
            });
            if (S.Output.ScreenshotToClipboard) CopyImageToClipboard?.Invoke(path);
            Raise(new Notice("shot", Loc.T("screenshot"), null));
        }
        catch (Exception ex)
        {
            Log.Error("screenshot", ex);
            Raise(new Notice("error", Loc.T("failed"), null));
        }
    }

    private readonly LivePreview _preview = new();

    /// <summary>Latest frame of the capture target as a small JPEG data URL, or null when the app isn't open.</summary>
    public async Task<string?> TargetFrameAsync()
    {
        // uses the target the tick resolved (every 1.5 s, and right after a settings change)
        IntPtr hwnd = IntPtr.Zero, hmon = IntPtr.Zero;
        if (S.Target.Mode == "window")
        {
            hwnd = _targetHwnd;
            if (hwnd == IntPtr.Zero || Native.IsIconic(hwnd)) { _preview.Stop(); return null; }
        }
        else
        {
            var mons = WindowList.Monitors();
            hmon = (mons.FirstOrDefault(m => m.Index == S.Target.Monitor) ?? mons.FirstOrDefault(m => m.Primary))?.Handle ?? IntPtr.Zero;
        }
        return await _preview.FrameAsync(hwnd, hmon);
    }

    // ------------------------------------------------------------------ meters (audio page)

    private double _metersUntil;

    /// <summary>Keeps audio capture alive for level meters while the audio page is open.</summary>
    public void KeepMetersAlive()
    {
        _metersUntil = Clock.Now + 4;
        lock (_lock)
        {
            if (!_audio.Running) _audio.Start(S.Audio, 30, _targetPid);
        }
        _meterStop ??= new Timer(_ =>
        {
            lock (_lock)
            {
                if (Clock.Now > _metersUntil && _screen == null && _audio.Running) _audio.Stop();
            }
        }, null, 2000, 2000);
    }
    private Timer? _meterStop;

    public List<object> Levels() => _audio.Tracks().Select(t => (object)new
    {
        id = t.Id, kind = t.Kind, name = t.Name, exe = t.Exe, level = t.Ring.Level, failed = t.Failed,
    }).ToList();

    // ------------------------------------------------------------------ state

    public EngineState State()
    {
        var s = S;
        var st = new EngineState { TargetMode = s.Target.Mode, Hotkeys = HotkeyStatus?.Invoke() ?? new() };
        lock (_lock)
        {
            if (s.Target.Mode == "window")
            {
                var first = s.Target.Apps.FirstOrDefault();
                st.Watching = s.Target.Apps.Select(a => a.Name ?? AudioSources.AppName(a.Exe, a.ExePath)).ToList();
                st.TargetExe = _targetWindow?.Exe ?? first?.Exe;
                st.TargetName = _targetWindow != null ? AppTitle() : st.Watching.FirstOrDefault();
                st.TargetIcon = IconCache.DataUrl(_targetWindow?.ExePath ?? first?.ExePath);
                st.TargetFound = _targetHwnd != IntPtr.Zero;
            }
            else st.TargetFound = true;
            st.Recording = _rec != null;
            st.RecordSeconds = _rec?.Elapsed ?? 0;
            st.Saving = _saving;
            if (_screen != null)
            {
                st.Phase = "buffering";
                st.BufferSeconds = Math.Min(_screen.Ring.BufferedSeconds, _screen.Ring.MaxSeconds);
                st.BufferTarget = s.Replay.Enabled ? s.Replay.Seconds : 0;
                st.BufferBytes = _screen.Ring.Bytes + (_cam?.Ring.Bytes ?? 0);
                st.AudioBytes = _audio.RingsSnapshot().Sum(r => r.ring.MemoryBytes);
                st.CamActive = _cam != null && _cam.GotData;
                if (_profile != null)
                {
                    st.Encoder = Encoders.FamilyLabel(_profile.Family);
                    st.Codec = _profile.Codec;
                    st.Width = _profile.Width; st.Height = _profile.Height; st.Fps = _profile.Fps;
                }
            }
            else if (_error != null) { st.Phase = "error"; st.Error = _error; }
            else if (s.Target.Mode == "window" && s.Target.Apps.Count == 0) st.Phase = "nosource";
            else if (s.Replay.Enabled && s.Target.Mode == "window" && !st.TargetFound) st.Phase = "waiting";
            else st.Phase = "idle";
        }
        return st;
    }

    private double _lastPublish;

    public void Publish()
    {
        _lastPublish = Clock.Now;
        try { StateChanged?.Invoke(State()); } catch (Exception ex) { Log.Error("publish", ex); }
    }

    private void Raise(Notice n)
    {
        try { Notify?.Invoke(n); } catch { }
    }

    public static string FormatClock(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    private static void TryDelete(string dir) { try { Directory.Delete(dir, true); } catch { } }

    public void Dispose()
    {
        _tick?.Dispose();
        _meterStop?.Dispose();
        _preview.Dispose();
        RecordingWriter? rec; MediaItem? item;
        lock (_lock) { rec = _rec; item = _recItem; _rec = null; }
        if (rec != null && item != null)
        {
            try { FinishRecordingAsync(rec, item, true).Wait(TimeSpan.FromSeconds(30)); } catch { }
        }
        lock (_lock) StopSessionLocked(notify: false);
    }
}
