using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using SanCorder.Core;

namespace SanCorder.Library;

public sealed class TrackInfo
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "app";   // mic | app
    public string Name { get; set; } = "";
    public string? Exe { get; set; }
    public string File { get; set; } = "";
    public TrackMix Mix { get; set; } = new();
}

public sealed class CamInfo
{
    public string File { get; set; } = "cam.mp4";
    public double Offset { get; set; }          // seconds: cam time 0 == video time Offset
    public double Aspect { get; set; } = 16 / 9.0;
    public bool Enabled { get; set; } = true;
    public double X { get; set; } = 0.77;
    public double Y { get; set; } = 0.66;
    public double W { get; set; } = 0.2;
    public string Shape { get; set; } = "rounded";
    public bool Mirror { get; set; }
}

/// <summary>
/// The part of the picture the user keeps, as fractions of the full frame. Nothing is cut from the draft; exports apply it.
/// The webcam has its own place inside the crop, so removing the crop brings back the old layout.
/// </summary>
public sealed class CropInfo
{
    public const double MinSide = 0.1;

    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; } = 1;
    public double H { get; set; } = 1;
    /// <summary>What the editor shows as picked: 9:16, 1:1, 4:5, 16:9 or free.</summary>
    public string Aspect { get; set; } = "free";
    public double? CamX { get; set; }
    public double? CamY { get; set; }
    public double? CamW { get; set; }

    /// <summary>Values from the page, forced into the frame. Null when nothing is cut away.</summary>
    public static CropInfo? Clean(CropInfo? c)
    {
        if (c == null || !double.IsFinite(c.X + c.Y + c.W + c.H + (c.CamX ?? 0) + (c.CamY ?? 0) + (c.CamW ?? 0))) return null;
        double w = Math.Clamp(c.W, MinSide, 1), h = Math.Clamp(c.H, MinSide, 1);
        if (w > 0.999 && h > 0.999) return null;
        return new CropInfo
        {
            W = w, H = h, X = Math.Clamp(c.X, 0, 1 - w), Y = Math.Clamp(c.Y, 0, 1 - h),
            Aspect = c.Aspect is "9:16" or "1:1" or "4:5" or "16:9" ? c.Aspect : "free",
            CamX = c.CamX is { } x ? Math.Clamp(x, 0, 1) : null,
            CamY = c.CamY is { } y ? Math.Clamp(y, 0, 1) : null,
            CamW = c.CamW is { } cw ? Math.Clamp(cw, 0.06, 0.8) : null,
        };
    }

    /// <summary>The crop in source pixels. Everything is even because H.264 stores colour at half resolution.</summary>
    public (int x, int y, int w, int h) Pixels(int srcW, int srcH)
    {
        srcW = Math.Max(2, srcW & ~1); srcH = Math.Max(2, srcH & ~1);
        int w = Math.Clamp((int)Math.Round(W * srcW / 2) * 2, 2, srcW), h = Math.Clamp((int)Math.Round(H * srcH / 2) * 2, 2, srcH);
        int x = Math.Clamp((int)Math.Round(X * srcW / 2) * 2, 0, srcW - w), y = Math.Clamp((int)Math.Round(Y * srcH / 2) * 2, 0, srcH - h);
        return (x, y, w, h);
    }
}

public sealed class ExportRecord
{
    public string Path { get; set; } = "";
    public DateTime At { get; set; }
    public long Bytes { get; set; }
}

public sealed class MediaItem
{
    public string Id { get; set; } = "";
    /// <summary>clip = editable draft with separate tracks; video = a plain file; image = screenshot</summary>
    public string Type { get; set; } = "clip";
    public string Origin { get; set; } = "replay"; // replay | recording | screenshot | import
    public DateTime Created { get; set; } = DateTime.Now;
    public double Duration { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double Fps { get; set; }
    public string? App { get; set; }
    public string? AppExe { get; set; }
    public string? AppIcon { get; set; }          // data url
    public string? Folder { get; set; }           // draft folder name inside Library
    public string? FilePath { get; set; }         // for video/image
    public List<TrackInfo> Tracks { get; set; } = new();
    public CamInfo? Cam { get; set; }
    public CropInfo? Crop { get; set; }
    public double TrimIn { get; set; }
    public double TrimOut { get; set; }           // 0 = end
    public List<ExportRecord> Exports { get; set; } = new();
    public long Bytes { get; set; }
    public bool HasStrip { get; set; }
    /// <summary>The file is something the user exported. Deleting the gallery item leaves it where it is.</summary>
    public bool IsExport { get; set; }

    /// <summary>True when deleting this item must not touch <see cref="FilePath"/> (an exported file).</summary>
    public bool KeepsFile => IsExport || (FilePath != null && Exports.Any(e => string.Equals(e.Path, FilePath, StringComparison.OrdinalIgnoreCase)));

    public string? DraftDir => Folder == null ? null : Path.Combine(Paths.Library, Folder);
}

public sealed class LibraryFile
{
    public int Version { get; set; } = 1;
    public List<MediaItem> Items { get; set; } = new();
}

/// <summary>Everything the gallery shows: drafts kept inside the app, exported videos and screenshots.</summary>
public sealed class MediaLibrary
{
    private readonly object _lock = new();
    private LibraryFile _data = new();
    private Timer? _saveTimer;
    public event Action? Changed;

    public void Load()
    {
        bool readOk = true;
        try
        {
            if (File.Exists(Paths.LibraryIndex))
                _data = JsonSerializer.Deserialize<LibraryFile>(File.ReadAllText(Paths.LibraryIndex), Json.Options) ?? new();
        }
        catch (Exception ex)
        {
            // An unreadable index must never cost the user their clips: keep the file for recovery and leave every
            // draft folder alone (before 0.2.4 they were all taken for orphans and deleted).
            Log.Error("library load", ex);
            readOk = false;
            _data = new();
            try { File.Copy(Paths.LibraryIndex, Paths.LibraryIndex + $".unreadable-{DateTime.Now:yyyyMMdd-HHmmss}", true); } catch { }
        }
        Prune();
        DropExportedDrafts();
        if (readOk) DeleteOrphanDrafts();
        else RecoverDrafts();
    }

    /// <summary>After an unreadable index: put draft folders back in the gallery as clips (tracks and edits are lost, the media is not).</summary>
    private void RecoverDrafts()
    {
        try
        {
            if (!Directory.Exists(Paths.Library)) return;
            int n = 0;
            foreach (var dir in Directory.EnumerateDirectories(Paths.Library))
            {
                var name = Path.GetFileName(dir);
                if (!File.Exists(Path.Combine(dir, "video.mp4"))) continue;
                var it = new MediaItem { Id = name, Type = "clip", Folder = name, Created = Directory.GetCreationTime(dir), HasStrip = File.Exists(Path.Combine(dir, "strip.jpg")) };
                int i = 0;
                foreach (var f in Directory.GetFiles(dir).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".flac" or ".m4a").OrderBy(f => f))
                    it.Tracks.Add(new TrackInfo { Id = Path.GetFileNameWithoutExtension(f), Kind = i++ == 0 ? "mic" : "app", Name = i == 1 ? "mic" : "Track " + i, File = Path.GetFileName(f) });
                it.Bytes = Directory.EnumerateFiles(dir).Sum(f => new FileInfo(f).Length);
                // without a length and a picture size the clip could be played but not exported
                try
                {
                    var pr = System.Threading.Tasks.Task.Run(() => SanCorder.Media.Ffmpeg.ProbeAsync(Path.Combine(dir, "video.mp4"))).GetAwaiter().GetResult();
                    it.Duration = pr.duration; it.Width = pr.w; it.Height = pr.h; it.Fps = pr.fps;
                }
                catch (Exception ex) { Log.Warn("recover probe: " + ex.Message); }
                lock (_lock) _data.Items.Add(it);
                n++;
            }
            if (n > 0) { Log.Info($"library: recovered {n} drafts"); SaveSoon(); }
        }
        catch (Exception ex) { Log.Warn("recover drafts: " + ex.Message); }
    }

    /// <summary>
    /// A clip that was already exported keeps only the exported file; its working copy in AppData goes
    /// (clips exported by v0.1 with "keep the draft" still had both).
    /// </summary>
    private void DropExportedDrafts()
    {
        var dirs = new List<string>();
        lock (_lock)
        {
            foreach (var it in _data.Items.Where(i => i.Type == "clip"))
            {
                var ex = it.Exports.LastOrDefault(e => File.Exists(e.Path));
                if (ex == null || it.DraftDir == null) continue;
                dirs.Add(it.DraftDir);
                it.Type = "video"; it.FilePath = ex.Path; it.IsExport = true; it.Folder = null; it.Tracks.Clear(); it.Cam = null; it.Crop = null;
                it.TrimIn = 0; it.TrimOut = 0; it.Bytes = ex.Bytes; it.HasStrip = false; it.Duration = 0; // re-probed by the thumbnail pass
            }
        }
        foreach (var d in dirs) try { Directory.Delete(d, true); } catch (Exception e) { Log.Warn("drop draft: " + e.Message); }
        if (dirs.Count > 0) SaveSoon();
    }

    /// <summary>Startup only: draft folders no gallery item points at (a delete that hit a locked file, a crash mid-save).</summary>
    private void DeleteOrphanDrafts()
    {
        try
        {
            if (!Directory.Exists(Paths.Library)) return;
            HashSet<string> used;
            lock (_lock) used = new HashSet<string>(_data.Items.Where(i => i.Folder != null).Select(i => i.Folder!), StringComparer.OrdinalIgnoreCase);
            foreach (var dir in Directory.EnumerateDirectories(Paths.Library))
            {
                var name = Path.GetFileName(dir);
                if (used.Contains(name)) continue;
                // only folders that look like ours: media written by SanCorder and nothing else
                var files = Directory.GetFiles(dir);
                if (files.Length > 0 && !files.All(f => Path.GetExtension(f).ToLowerInvariant() is ".mp4" or ".m4a" or ".flac" or ".ts" or ".wav" or ".jpg" or ".json")) continue;
                try { Directory.Delete(dir, true); Log.Info("removed orphan draft " + name); } catch { }
            }
        }
        catch (Exception ex) { Log.Warn("orphan drafts: " + ex.Message); }
    }

    /// <summary>Drop entries whose files are gone (exported files moved/deleted outside the app).</summary>
    public void Prune()
    {
        bool changed = false;
        lock (_lock)
        {
            foreach (var it in _data.Items.ToList())
            {
                if (it.Type == "clip")
                {
                    if (it.DraftDir == null || !File.Exists(Path.Combine(it.DraftDir, "video.mp4")))
                    {
                        // draft vanished: keep the item only if an export still exists
                        var ex = it.Exports.LastOrDefault(e => File.Exists(e.Path));
                        if (ex != null) { it.Type = "video"; it.FilePath = ex.Path; it.IsExport = true; it.Folder = null; it.Tracks.Clear(); it.Cam = null; it.Crop = null; }
                        else _data.Items.Remove(it);
                        changed = true;
                    }
                }
                else if (it.FilePath == null || !File.Exists(it.FilePath))
                {
                    _data.Items.Remove(it); changed = true;
                }
                it.Exports.RemoveAll(e => !File.Exists(e.Path));
            }
        }
        if (changed) SaveSoon();
    }

    public List<MediaItem> All() { lock (_lock) return _data.Items.OrderByDescending(i => i.Created).ToList(); }

    public MediaItem? Get(string id) { lock (_lock) return _data.Items.FirstOrDefault(i => i.Id == id); }

    public void Add(MediaItem item)
    {
        lock (_lock) _data.Items.Add(item);
        SaveSoon();
        Changed?.Invoke();
    }

    public void Update(MediaItem item, bool notify = true)
    {
        SaveSoon();
        if (notify) Changed?.Invoke();
    }

    public void Remove(string id, bool deleteFiles)
    {
        MediaItem? it;
        lock (_lock)
        {
            it = _data.Items.FirstOrDefault(i => i.Id == id);
            if (it == null) return;
            _data.Items.Remove(it);
        }
        if (deleteFiles)
        {
            try { if (it.DraftDir != null && Directory.Exists(it.DraftDir)) Directory.Delete(it.DraftDir, true); } catch (Exception ex) { Log.Warn("delete draft: " + ex.Message); }
            // the working copy goes; an exported file stays in its folder (only the gallery entry is removed)
            try { if (it.Type != "clip" && !it.KeepsFile && it.FilePath != null && File.Exists(it.FilePath)) Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(it.FilePath, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin); } catch (Exception ex) { Log.Warn("delete file: " + ex.Message); }
        }
        SaveSoon();
        Changed?.Invoke();
    }

    public long DraftBytes()
    {
        long total = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(Paths.Library, "*", SearchOption.AllDirectories))
                try { total += new FileInfo(f).Length; } catch { }
        }
        catch { }
        return total;
    }

    public void SaveSoon()
    {
        _saveTimer?.Dispose();
        _saveTimer = new Timer(_ => SaveNow(), null, 400, Timeout.Infinite);
    }

    public void SaveNow()
    {
        try
        {
            string json;
            lock (_lock) json = JsonSerializer.Serialize(_data, Json.Options);
            var tmp = Paths.LibraryIndex + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, Paths.LibraryIndex, true);
        }
        catch (Exception ex) { Log.Error("library save", ex); }
    }

    public static string NewId() => DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6];

    public static string ClipBaseName(DateTime t) => $"Sancorder_clip_{t:dd.MM.yyyy}_{t:HH.mm}";
    public static string ShotBaseName(DateTime t) => $"Sancorder_ss_{t:dd.MM.yyyy}_{t:HH.mm.ss}";
}
