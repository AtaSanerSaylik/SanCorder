using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SanCorder.Capture;
using SanCorder.Capture.Audio;
using SanCorder.Core;
using SanCorder.Interop;
using SanCorder.Library;
using SanCorder.Media;

namespace SanCorder.UI;

/// <summary>JSON-RPC between the page (window.chrome.webview) and the native side.</summary>
public sealed class Api
{
    private readonly SettingsStore _settings;
    private readonly MediaLibrary _lib;
    private readonly CaptureEngine _engine;
    private readonly List<Action<string>> _sinks = new();
    private readonly ConcurrentDictionary<string, Job> _jobs = new();
    private readonly ConcurrentDictionary<string, bool> _thumbQueue = new();

    public Func<Func<object?>, Task<object?>> RunOnUi { get; set; } = f => Task.FromResult(f());
    public Func<System.Windows.Forms.IWin32Window?> Owner { get; set; } = () => null;
    public Action<bool>? SuspendHotkeys { get; set; }
    public Func<Dictionary<string, bool>>? HotkeyStatus { get; set; }
    public Action<string>? CopyImage { get; set; }

    private sealed class Job
    {
        public string Id = Guid.NewGuid().ToString("N")[..10];
        public string ItemId = "";
        public string Kind = "";
        public CancellationTokenSource Cts = new();
        public double Progress;
        public DateTime LastEmit;
    }

    public Api(SettingsStore settings, MediaLibrary lib, CaptureEngine engine)
    {
        _settings = settings; _lib = lib; _engine = engine;
        _engine.StateChanged += st => Emit("state", st);
        _engine.Notify += n => Emit("notice", n);
        _lib.Changed += () => Emit("library", null);
        // changes made on this side (picked app, migration) reach the page; its own saves come back identical and are ignored there
        _settings.Changed += (_, now) => Emit("settings", now);
    }

    public void Attach(Action<string> sink) { lock (_sinks) _sinks.Add(sink); }
    public void Detach(Action<string> sink) { lock (_sinks) _sinks.Remove(sink); }
    public bool HasSinks { get { lock (_sinks) return _sinks.Count > 0; } }

    public void Emit(string name, object? data)
    {
        List<Action<string>> sinks;
        lock (_sinks) { if (_sinks.Count == 0) return; sinks = _sinks.ToList(); }
        var json = JsonSerializer.Serialize(new { t = "evt", n = name, d = data }, Json.Compact);
        foreach (var s in sinks) s(json);
    }

    public async Task HandleAsync(string message, Action<string> reply)
    {
        string? id = null;
        try
        {
            using var doc = JsonDocument.Parse(message);
            var root = doc.RootElement;
            id = root.GetProperty("id").GetString();
            var method = root.GetProperty("m").GetString() ?? "";
            var p = root.TryGetProperty("p", out var pe) ? pe.Clone() : default;
            var result = await Dispatch(method, p);
            reply(JsonSerializer.Serialize(new { t = "res", id, ok = true, r = result }, Json.Compact));
        }
        catch (Exception ex)
        {
            Log.Error("api " + message[..Math.Min(80, message.Length)], ex);
            reply(JsonSerializer.Serialize(new { t = "res", id, ok = false, e = ex.Message }, Json.Compact));
        }
    }

    private static string Str(JsonElement p, string name, string def = "") =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : def;

    private static double Num(JsonElement p, string name, double def = 0) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : def;

    private static bool Bool(JsonElement p, string name, bool def = false) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False) ? v.GetBoolean() : def;

    private async Task<object?> Dispatch(string m, JsonElement p)
    {
        switch (m)
        {
            case "app.init": return Init();
            case "settings.save":
            {
                var next = p.Deserialize<AppSettings>(Json.Options) ?? throw new ArgumentException("settings");
                // The source (remembered apps, screen) is only changed through target.set / target.forget. A page save
                // that was already on its way carries an older copy, so it must not overwrite a pick made meanwhile.
                next.Target = Json.Clone(_settings.Current.Target);
                _settings.Replace(next);
                return _settings.Current;
            }
            case "engine.state": return _engine.State();
            case "engine.saveReplay": _ = _engine.SaveReplayAsync(); return true;
            case "engine.toggleRecord": _ = _engine.ToggleRecordAsync(); return true;
            case "engine.screenshot": await _engine.ScreenshotAsync(); return true;
            case "windows.list": return await Task.Run(WindowsList);
            case "monitors.list": return WindowList.Monitors().Select(x => new { x.Index, x.Width, x.Height, x.Refresh, x.Primary }).ToList();
            case "target.set": SetTarget(p); return _engine.State();
            case "target.forget": ForgetTarget(Str(p, "exe")); return _engine.State();
            case "target.frame": return await _engine.TargetFrameAsync();
            case "target.apps": return TargetApps();
            case "audio.sources": return await Task.Run(AudioSourcesDto);
            case "audio.levels": _engine.KeepMetersAlive(); return _engine.Levels();
            case "webcam.list": return await Webcams.ListAsync();
            case "library.list": return _lib.All().Select(Dto).ToList();
            case "library.stats": return new { draftBytes = await Task.Run(_lib.DraftBytes), count = _lib.All().Count };
            case "item.get": return Get(Str(p, "id")) is { } it ? Dto(it) : null;
            case "item.update": return UpdateItem(p);
            case "item.delete": _lib.Remove(Str(p, "id"), true); return true;
            case "item.deleteMany":
            {
                int n = 0;
                if (p.TryGetProperty("ids", out var ids) && ids.ValueKind == JsonValueKind.Array)
                    foreach (var x in ids.EnumerateArray())
                        if (x.GetString() is { } did && _lib.Get(did) != null) { _lib.Remove(did, true); n++; }
                return n;
            }
            case "item.peaks": return await Task.Run(() => TrackPeaks(Str(p, "id")));
            case "item.autoTune":
            {
                var tuneIt = Get(Str(p, "id"));
                var track = tuneIt.Tracks.FirstOrDefault(x => x.Id == Str(p, "trackId")) ?? throw new ArgumentException("track");
                var d = tuneIt.DraftDir == null ? null : await Peaks.ForTrackAsync(tuneIt.DraftDir, track.Id, track.File);
                if (d == null) return FilterParams.AutoFor(track.Kind);
                return AutoTune.Suggest(d, track.Kind, Num(p, "from", 0), Num(p, "to", double.MaxValue));
            }
            case "item.reveal": Reveal(Str(p, "id")); return true;
            case "item.copyImage":
            {
                var img = Get(Str(p, "id"));
                if (img.FilePath != null && File.Exists(img.FilePath)) CopyImage?.Invoke(img.FilePath);
                return true;
            }
            case "item.estimate": return Estimate(p);
            case "item.export": return StartExport(p);
            case "item.trim": return StartTrim(p);
            case "job.cancel": if (_jobs.TryGetValue(Str(p, "id"), out var j)) j.Cts.Cancel(); return true;
            case "dialog.folder": return await PickFolder(Str(p, "initial"));
            case "app.openFolder": OpenFolder(Str(p, "path")); return true;
            case "hotkeys.suspend": SuspendHotkeys?.Invoke(Bool(p, "on")); return true;
            case "hotkeys.status": return HotkeyStatus?.Invoke();
            case "app.sound": Sounds.Play(Str(p, "kind", "saved")); return true;
            default: throw new InvalidOperationException("unknown method " + m);
        }
    }

    private MediaItem Get(string id) => _lib.Get(id) ?? throw new InvalidOperationException("item not found");

    private object Init()
    {
        var mem = new Microsoft.VisualBasic.Devices.ComputerInfo();
        return new
        {
            version = typeof(Api).Assembly.GetName().Version?.ToString(3),
            settings = _settings.Current,
            state = _engine.State(),
            presets = Encoders.PresetTable(),
            encoders = Encoders.Info.Available,
            monitors = WindowList.Monitors().Select(x => new { x.Index, x.Width, x.Height, x.Refresh, x.Primary }).ToList(),
            totalRamMB = (long)(mem.TotalPhysicalMemory / (1024 * 1024)),
            cpuCores = Environment.ProcessorCount,
            defaults = new { videoFolder = Paths.DefaultVideoFolder, screenshotFolder = Paths.DefaultScreenshotFolder, library = Paths.Library },
            hotkeys = HotkeyStatus?.Invoke(),
        };
    }

    private object WindowsList()
    {
        return WindowList.Enumerate()
            .Where(w => w.Exe.Length > 0)
            .Select(w => new
            {
                hwnd = w.Hwnd.ToInt64(), title = w.Title, exe = w.Exe, className = w.ClassName,
                name = AudioSources.AppName(w.Exe, w.ExePath), icon = IconCache.DataUrl(w.ExePath), width = w.Width, height = w.Height,
            }).ToList();
    }

    /// <summary>
    /// Picking a window remembers its app (most recent first) and switches to app mode; from then on SanCorder
    /// records whichever remembered app is open. Picking a screen records that monitor and keeps the list.
    /// </summary>
    private void SetTarget(JsonElement p)
    {
        var mode = Str(p, "mode", "monitor");
        if (mode == "window")
        {
            double hw = Num(p, "hwnd");
            if (hw == 0)
            {
                // back to watching the remembered apps
                _settings.Mutate(s => { var t = Json.Clone(s.Target); t.Mode = "window"; s.Target = t; });
                return;
            }
            var hwnd = new IntPtr((long)hw);
            var w = WindowList.Enumerate().FirstOrDefault(x => x.Hwnd == hwnd) ?? throw new InvalidOperationException("window closed");
            var app = new TargetApp { Exe = w.Exe, ExePath = w.ExePath, ClassName = w.ClassName, Title = w.Title, Name = AudioSources.AppName(w.Exe, w.ExePath) };
            _engine.PreferWindow(hwnd);
            _settings.Mutate(s =>
            {
                var t = Json.Clone(s.Target);
                t.Apps.RemoveAll(a => string.Equals(a.Exe, w.Exe, StringComparison.OrdinalIgnoreCase));
                t.Apps.Insert(0, app);
                if (t.Apps.Count > 24) t.Apps.RemoveRange(24, t.Apps.Count - 24);
                t.Mode = "window"; t.Exe = w.Exe; t.Title = w.Title; t.ClassName = w.ClassName; t.ExePath = w.ExePath;
                s.Target = t;
            });
        }
        else
        {
            int idx = (int)Num(p, "monitor");
            _settings.Mutate(s => { var t = Json.Clone(s.Target); t.Mode = "monitor"; t.Monitor = idx; s.Target = t; });
        }
    }

    private void ForgetTarget(string exe)
    {
        _settings.Mutate(s =>
        {
            var t = Json.Clone(s.Target);
            t.Apps.RemoveAll(a => string.Equals(a.Exe, exe, StringComparison.OrdinalIgnoreCase));
            var first = t.Apps.FirstOrDefault();
            t.Exe = first?.Exe; t.ExePath = first?.ExePath; t.Title = first?.Title; t.ClassName = first?.ClassName;
            s.Target = t;
        });
    }

    /// <summary>Remembered apps with icons and whether each one is open right now.</summary>
    private object TargetApps()
    {
        var wins = WindowList.Enumerate();
        var st = _engine.State();
        return _settings.Current.Target.Apps.Select(a => new
        {
            exe = a.Exe,
            name = a.Name ?? AudioSources.AppName(a.Exe, a.ExePath),
            icon = IconCache.DataUrl(a.ExePath),
            open = wins.Any(w => string.Equals(w.Exe, a.Exe, StringComparison.OrdinalIgnoreCase)),
            // being captured right now (a minimized window is found but not captured)
            active = st.TargetFound && (st.Phase == "buffering" || st.Recording) && string.Equals(st.TargetExe, a.Exe, StringComparison.OrdinalIgnoreCase),
        }).ToList();
    }

    private object TrackPeaks(string id)
    {
        var it = Get(id);
        if (it.Type != "clip" || it.DraftDir == null) return Array.Empty<object>();
        var list = new List<object>();
        foreach (var t in it.Tracks)
        {
            PeakData? d = null;
            try { d = Peaks.ForTrackAsync(it.DraftDir, t.Id, t.File).GetAwaiter().GetResult(); } catch (Exception ex) { Log.Warn("peaks: " + ex.Message); }
            if (d != null) list.Add(new { id = t.Id, rate = d.Rate, peak = d.Peak });
        }
        return list;
    }

    private object AudioSourcesDto()
    {
        _engine.KeepMetersAlive();
        var s = _settings.Current;
        var apps = AudioSources.Apps().Select(a => new AppDto(a.Exe, a.Name, IconCache.DataUrl(a.ExePath), a.Active,
            s.Audio.ExcludedApps.Any(e => string.Equals(e, a.Exe, StringComparison.OrdinalIgnoreCase)))).ToList();
        foreach (var ex in s.Audio.ExcludedApps)
            if (!apps.Any(a => string.Equals(a.Exe, ex, StringComparison.OrdinalIgnoreCase)))
                apps.Add(new AppDto(ex, Path.GetFileNameWithoutExtension(ex), null, false, true));
        return new
        {
            mics = AudioSources.Microphones().Select(d => new { id = d.Id, name = d.Name, isDefault = d.IsDefault }).ToList(),
            apps,
            levels = _engine.Levels(),
        };
    }

    private sealed record AppDto(string Exe, string Name, string? Icon, bool Active, bool Excluded);

    // ------------------------------------------------------------------ library

    public object Dto(MediaItem it)
    {
        string? thumb = null, strip = null, video = null, image = null, cam = null;
        object[] tracks = Array.Empty<object>();
        if (it.Type == "clip" && it.Folder != null)
        {
            var dir = it.DraftDir!;
            if (File.Exists(Path.Combine(dir, "thumb.jpg"))) thumb = MediaHosts.LibUrl(it.Folder, "thumb.jpg");
            if (it.HasStrip && File.Exists(Path.Combine(dir, "strip.jpg"))) strip = MediaHosts.LibUrl(it.Folder, "strip.jpg");
            video = MediaHosts.LibUrl(it.Folder, "video.mp4");
            tracks = it.Tracks.Select(t => (object)new { id = t.Id, kind = t.Kind, name = t.Name, exe = t.Exe, url = MediaHosts.LibUrl(it.Folder, t.File), mix = t.Mix }).ToArray();
            if (it.Cam != null && File.Exists(Path.Combine(dir, it.Cam.File))) cam = MediaHosts.LibUrl(it.Folder, it.Cam.File);
        }
        else if (it.FilePath != null)
        {
            var th = Exporter.ThumbFor(it);
            if (File.Exists(th)) thumb = MediaHosts.CacheUrl(Path.GetFileName(th));
            else QueueThumb(it);
            var st = Exporter.StripFor(it);
            if (File.Exists(st)) strip = MediaHosts.CacheUrl(Path.GetFileName(st));
            if (it.Type == "image") image = MediaHosts.FileUrl(it.FilePath); else video = MediaHosts.FileUrl(it.FilePath);
        }
        return new
        {
            id = it.Id, type = it.Type, origin = it.Origin, created = it.Created, duration = it.Duration,
            width = it.Width, height = it.Height, fps = it.Fps, app = it.App, appExe = it.AppExe, appIcon = it.AppIcon, bytes = it.Bytes,
            filePath = it.FilePath, keepsFile = it.KeepsFile, exports = it.Exports, thumb, strip, video, image, tracks,
            cam = it.Cam == null || cam == null ? null : new { url = cam, it.Cam.Offset, it.Cam.Aspect, it.Cam.Enabled, it.Cam.X, it.Cam.Y, it.Cam.W, it.Cam.Shape, it.Cam.Mirror },
            trimIn = it.TrimIn, trimOut = it.TrimOut, crop = it.Crop,
            baseName = MediaLibrary.ClipBaseName(it.Created),
        };
    }

    private void QueueThumb(MediaItem it)
    {
        if (!_thumbQueue.TryAdd(it.Id, true)) return;
        Task.Run(async () =>
        {
            try
            {
                if (it.Type == "video" && it.Duration <= 0)
                {
                    var pr = await Ffmpeg.ProbeAsync(it.FilePath!);
                    it.Duration = pr.duration; it.Width = pr.w; it.Height = pr.h; it.Fps = pr.fps;
                }
                await Exporter.RefreshFileThumbAsync(it);
                _lib.Update(it);
            }
            catch (Exception ex) { Log.Warn("thumb: " + ex.Message); }
            finally { _thumbQueue.TryRemove(it.Id, out _); }
        });
    }

    private object? UpdateItem(JsonElement p)
    {
        var it = Get(Str(p, "id"));
        if (p.TryGetProperty("trimIn", out var ti) && ti.ValueKind == JsonValueKind.Number) it.TrimIn = Math.Max(0, ti.GetDouble());
        if (p.TryGetProperty("trimOut", out var to) && to.ValueKind == JsonValueKind.Number) it.TrimOut = Math.Max(0, to.GetDouble());
        if (p.TryGetProperty("tracks", out var tr) && tr.ValueKind == JsonValueKind.Array)
        {
            foreach (var t in tr.EnumerateArray())
            {
                var tid = Str(t, "id");
                var track = it.Tracks.FirstOrDefault(x => x.Id == tid);
                if (track != null && t.TryGetProperty("mix", out var mix)) track.Mix = mix.Deserialize<TrackMix>(Json.Options) ?? track.Mix;
            }
        }
        if (p.TryGetProperty("cam", out var c) && c.ValueKind == JsonValueKind.Object && it.Cam != null)
        {
            it.Cam.Enabled = Bool(c, "enabled", it.Cam.Enabled);
            it.Cam.X = Math.Clamp(Num(c, "x", it.Cam.X), 0, 1);
            it.Cam.Y = Math.Clamp(Num(c, "y", it.Cam.Y), 0, 1);
            it.Cam.W = Math.Clamp(Num(c, "w", it.Cam.W), 0.06, 0.8);
            it.Cam.Shape = Str(c, "shape", it.Cam.Shape);
            it.Cam.Mirror = Bool(c, "mirror", it.Cam.Mirror);
        }
        if (p.TryGetProperty("crop", out var cr))
            it.Crop = cr.ValueKind == JsonValueKind.Object ? CropInfo.Clean(cr.Deserialize<CropInfo>(Json.Options)) : null;
        _lib.Update(it, notify: false);
        return true;
    }

    private object Estimate(JsonElement p)
    {
        var it = Get(Str(p, "id"));
        var (tin, tout) = Exporter.Range(it);
        double dur = tout - tin;
        double mb = Num(p, "targetMB", 0);
        bool hasAudio = it.Type == "clip" ? it.Tracks.Any(t => !t.Mix.Muted) : it.Type == "video";
        if (Str(p, "preset") == "tiktok")
        {
            // constant quality: the real size depends on the footage, so this is the most it can be
            double max = (TikTok.MaxKbps + (hasAudio ? TikTok.AudioKbps : 0)) * 1000.0 / 8 * dur;
            return new { duration = dur, width = TikTok.Width, height = TikTok.Height, fps = TikTok.Fps(it.Fps), estimatedBytes = (long)max, upTo = true, tooSmall = false, tooLong = dur > 600 };
        }
        var (_, _, w, h) = it.Crop?.Pixels(it.Width, it.Height) ?? (0, 0, it.Width, it.Height);
        if (mb <= 0)
        {
            double share = w * (double)h / Math.Max(1, it.Width * (double)it.Height);
            double est = it.Bytes * (dur / Math.Max(0.1, it.Duration)) * share;
            return new { duration = dur, width = w, height = h, fps = Math.Round(it.Fps), estimatedBytes = (long)est, tooSmall = false };
        }
        var plan = Exporter.Plan(w, h, it.Fps, mb, dur, hasAudio);
        return new { duration = dur, width = plan.Width, height = plan.Height, fps = plan.Fps, videoKbps = plan.VideoKbps, audioKbps = plan.AudioKbps, estimatedBytes = (long)(mb * 1_000_000), tooSmall = plan.TooSmall };
    }

    private object StartExport(JsonElement p)
    {
        var it = Get(Str(p, "id"));
        var opts = p.TryGetProperty("options", out var o) ? o.Deserialize<ExportOptions>(Json.Options) ?? new() : new ExportOptions();
        var job = new Job { ItemId = it.Id, Kind = "export" };
        _jobs[job.Id] = job;
        Task.Run(async () =>
        {
            try
            {
                EmitJob(job, "running", null, null, force: true);
                var path = await Exporter.ExportAsync(it, opts, _settings.Current, pr => { job.Progress = pr; EmitJob(job, "running", null, null); }, job.Cts.Token);
                var rec = new ExportRecord { Path = path, At = DateTime.Now, Bytes = new FileInfo(path).Length };
                string resultId = it.Id;
                // A cropped export lacks part of the picture, so the clip it came from stays editable next to it.
                bool cropped = opts.Preset == "tiktok" || CropInfo.Clean(opts.Crop ?? it.Crop) != null;
                if (it.Type == "clip" && !cropped)
                {
                    // The exported file becomes the gallery item and the working copy in AppData is removed,
                    // so a saved clip never takes up space twice.
                    it.Exports.Add(rec);
                    var dir = it.DraftDir;
                    it.Type = "video"; it.FilePath = path; it.IsExport = true; it.Folder = null; it.Tracks.Clear(); it.Cam = null; it.TrimIn = 0; it.TrimOut = 0;
                    it.Bytes = rec.Bytes;
                    var pr = await Ffmpeg.ProbeAsync(path);
                    it.Duration = pr.duration; it.Width = pr.w; it.Height = pr.h; if (pr.fps > 0) it.Fps = pr.fps;
                    it.HasStrip = false;
                    _lib.Update(it);
                    await Task.Delay(400); // the editor lets go of the draft's media first
                    for (int i = 0; i < 10 && dir != null && Directory.Exists(dir); i++)
                    {
                        try { Directory.Delete(dir, true); }
                        catch { await Task.Delay(500); }
                    }
                }
                else
                {
                    var pr = await Ffmpeg.ProbeAsync(path);
                    var nit = new MediaItem
                    {
                        Id = MediaLibrary.NewId(), Type = "video", Origin = it.Origin, Created = DateTime.Now, FilePath = path, IsExport = true,
                        Duration = pr.duration, Width = pr.w, Height = pr.h, Fps = pr.fps, App = it.App, AppExe = it.AppExe, AppIcon = it.AppIcon, Bytes = rec.Bytes,
                    };
                    _lib.Add(nit);
                    resultId = nit.Id;
                }
                EmitJob(job, "done", path, null, force: true, resultId: resultId);
            }
            catch (OperationCanceledException) { EmitJob(job, "canceled", null, null, force: true); }
            catch (Exception ex) { Log.Error("export", ex); EmitJob(job, "error", null, ShortError(ex), force: true); }
            finally { _jobs.TryRemove(job.Id, out _); }
        });
        return job.Id;
    }

    private object StartTrim(JsonElement p)
    {
        var it = Get(Str(p, "id"));
        it.TrimIn = Math.Max(0, Num(p, "in", it.TrimIn));
        it.TrimOut = Math.Max(0, Num(p, "out", it.TrimOut));
        var job = new Job { ItemId = it.Id, Kind = "trim" };
        _jobs[job.Id] = job;
        Task.Run(async () =>
        {
            try
            {
                EmitJob(job, "running", null, null, force: true);
                await Task.Delay(250); // let the page release the media files
                await Exporter.TrimInPlaceAsync(it, pr => { job.Progress = pr; EmitJob(job, "running", null, null); }, job.Cts.Token);
                _lib.Update(it);
                EmitJob(job, "done", null, null, force: true);
            }
            catch (OperationCanceledException) { EmitJob(job, "canceled", null, null, force: true); }
            catch (Exception ex) { Log.Error("trim", ex); EmitJob(job, "error", null, ShortError(ex), force: true); }
            finally { _jobs.TryRemove(job.Id, out _); }
        });
        return job.Id;
    }

    private static string ShortError(Exception ex)
    {
        var m = ex.Message.Split('\n').LastOrDefault(l => l.Trim().Length > 0) ?? ex.Message;
        return m.Length > 200 ? m[..200] : m;
    }

    private void EmitJob(Job job, string state, string? result, string? error, bool force = false, string? resultId = null)
    {
        var now = DateTime.Now;
        if (!force && (now - job.LastEmit).TotalMilliseconds < 120) return;
        job.LastEmit = now;
        Emit("job", new { id = job.Id, itemId = job.ItemId, kind = job.Kind, state, progress = job.Progress, result, error, resultId });
    }

    private void Reveal(string id)
    {
        var it = _lib.Get(id);
        if (it == null) return;
        string? path = it.Exports.LastOrDefault(e => File.Exists(e.Path))?.Path ?? it.FilePath;
        if (path != null && File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
        else if (it.DraftDir != null && Directory.Exists(it.DraftDir)) Process.Start("explorer.exe", $"\"{it.DraftDir}\"");
    }

    /// <summary>Shows a folder in Explorer. Folders only: the page can never make the app run or open a file by path.</summary>
    private static void OpenFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var full = Path.GetFullPath(path);
        if (Directory.Exists(full)) Process.Start("explorer.exe", $"\"{full}\"");
    }

    private async Task<object?> PickFolder(string initial)
    {
        return await RunOnUi(() =>
        {
            using var dlg = new System.Windows.Forms.FolderBrowserDialog { UseDescriptionForTitle = true, ShowNewFolderButton = true };
            if (Directory.Exists(initial)) dlg.InitialDirectory = initial;
            return dlg.ShowDialog(Owner()) == System.Windows.Forms.DialogResult.OK ? dlg.SelectedPath : null;
        });
    }
}
