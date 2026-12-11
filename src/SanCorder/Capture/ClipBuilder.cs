using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SanCorder.Capture.Audio;
using SanCorder.Core;
using SanCorder.Library;
using SanCorder.Media;

namespace SanCorder.Capture;

public sealed class AudioSlice
{
    public string Id = "";
    public string Kind = "app";
    public string Name = "";
    public string? Exe;
    public string Wav = "";
}

/// <summary>Turns captured material (TS video + WAV tracks + webcam TS) into a draft clip folder.</summary>
public static class ClipBuilder
{
    public static TrackMix DefaultMix(AppSettings s, string kind, string? exe)
    {
        if (kind == "mic") return Json.Clone(s.Audio.MicMix);
        if (exe != null && s.Audio.AppMix.TryGetValue(exe.ToLowerInvariant(), out var m)) return Json.Clone(m);
        // fine-tune starts off for games and apps: their sound goes out the way it was heard
        return new TrackMix { Fx = false, Filters = FilterParams.AutoFor("app") };
    }

    /// <summary>
    /// Draft tracks are kept lossless (16-bit FLAC, about half the size of WAV), so the export's AAC is the only
    /// lossy step. Before 0.2.3 they were AAC already, and the export encoded them a second time.
    /// </summary>
    public static readonly string[] FlacArgs = { "-c:a", "flac", "-sample_fmt", "s16", "-compression_level", "5" };

    /// <summary>Writes audio rings for [wallStart, wallStart+duration) to WAVs. Silent app tracks are skipped.</summary>
    public static List<AudioSlice> DumpAudio(AudioEngine audio, string dir, double wallStart, double duration)
    {
        var list = new List<AudioSlice>();
        int idx = 0;
        foreach (var (id, kind, name, exe, _, ring) in audio.RingsSnapshot().OrderBy(r => r.kind == "mic" ? 0 : 1))
        {
            long start = ring.FrameAt(wallStart);
            long count = (long)Math.Round(duration * AudioRing.Rate);
            if (count <= 0) continue;
            if (kind == "app" && !ring.HadSignalSince(start)) continue;
            var wav = Path.Combine(dir, $"a{idx}.wav");
            ring.WriteWav(wav, start, count);
            list.Add(new AudioSlice { Id = $"a{idx}", Kind = kind, Name = name, Exe = exe, Wav = wav });
            idx++;
        }
        return list;
    }

    public static async Task<MediaItem?> FinalizeAsync(MediaItem item, string dir, string srcTs, List<AudioSlice> audio,
        string? camTs, double camOffset, AppSettings settings)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // Only apps that actually played something during the clip become tracks. All tracks are read at once.
        var peaks = new Dictionary<string, PeakData>();
        var computed = await Task.WhenAll(audio.Select(async a =>
        {
            try { return (a, d: await Peaks.ComputeAsync(a.Wav)); }
            catch (Exception ex) { Log.Error("peaks", ex); return (a, d: (PeakData?)null); }
        }));
        foreach (var (a, d) in computed)
        {
            if (d != null) peaks[a.Id] = d;
            if (a.Kind == "app" && d != null && !Peaks.IsAudible(d))
            {
                Log.Info($"clip: dropping silent track {a.Name}");
                try { File.Delete(a.Wav); } catch { }
                audio.Remove(a);
            }
        }

        var args = new List<string> { "-fflags", "+genpts", "-i", srcTs };
        foreach (var a in audio) args.AddRange(new[] { "-i", a.Wav });
        if (camTs != null) args.AddRange(new[] { "-i", camTs });

        args.AddRange(new[] { "-map", "0:v:0", "-c:v", "copy", "-movflags", "+faststart", Path.Combine(dir, "video.mp4") });
        for (int i = 0; i < audio.Count; i++)
            args.AddRange(new[] { "-map", $"{i + 1}:a:0" }.Concat(FlacArgs).Append(Path.Combine(dir, audio[i].Id + ".flac")));
        if (camTs != null)
            args.AddRange(new[] { "-map", $"{audio.Count + 1}:v:0", "-c:v", "copy", "-movflags", "+faststart", Path.Combine(dir, "cam.mp4") });

        var r = await Ffmpeg.RunAsync(args, priority: System.Diagnostics.ProcessPriorityClass.BelowNormal);
        if (!r.Ok || !File.Exists(Path.Combine(dir, "video.mp4")))
        {
            Log.Error("clip mux failed: " + r.StdErrTail);
            return null;
        }

        var probe = await Ffmpeg.ProbeAsync(Path.Combine(dir, "video.mp4"));
        if (probe.duration > 0) item.Duration = probe.duration;
        if (probe.w > 0) { item.Width = probe.w; item.Height = probe.h; }
        if (probe.fps > 0) item.Fps = probe.fps;

        item.Tracks = audio.Select(a => new TrackInfo
        {
            Id = a.Id, Kind = a.Kind, Name = a.Kind == "mic" ? "mic" : a.Name, Exe = a.Exe, File = a.Id + ".flac",
            Mix = DefaultMix(settings, a.Kind, a.Exe),
        }).Where(t => File.Exists(Path.Combine(dir, t.File))).ToList();
        foreach (var t in item.Tracks)
        {
            if (!peaks.TryGetValue(t.Id, out var d)) continue;
            try { await File.WriteAllTextAsync(Peaks.CachePath(dir, t.Id), System.Text.Json.JsonSerializer.Serialize(d, Json.Compact)); } catch { }
            // "Auto" fine-tune is worked out from this clip's own sound for each track that has it on
            if (t.Mix.Fx && t.Mix.Auto) t.Mix.Filters = AutoTune.Suggest(d, t.Kind);
        }

        if (camTs != null && File.Exists(Path.Combine(dir, "cam.mp4")))
        {
            var cp = await Ffmpeg.ProbeAsync(Path.Combine(dir, "cam.mp4"));
            var w = settings.Webcam;
            item.Cam = new CamInfo
            {
                File = "cam.mp4", Offset = camOffset, Aspect = cp.h > 0 ? cp.w / (double)cp.h : 16 / 9.0,
                X = w.X, Y = w.Y, W = w.W, Shape = w.Shape, Mirror = w.Mirror, Enabled = true,
            };
        }

        var thumb = Ffmpeg.MakeThumbAsync(Path.Combine(dir, "video.mp4"), Path.Combine(dir, "thumb.jpg"), Math.Min(item.Duration * 0.4, Math.Max(0, item.Duration - 0.5)));
        var strip = Ffmpeg.MakeFilmstripAsync(Path.Combine(dir, "video.mp4"), Path.Combine(dir, "strip.jpg"), item.Duration);
        await thumb;
        item.HasStrip = await strip;
        Log.Info($"clip ready in {sw.ElapsedMilliseconds} ms ({item.Duration:0} s, {item.Tracks.Count} tracks)");

        foreach (var tmp in new[] { srcTs, camTs }.Concat(audio.Select(a => a.Wav)))
            if (tmp != null) try { File.Delete(tmp); } catch { }

        item.Bytes = Directory.EnumerateFiles(dir).Sum(f => new FileInfo(f).Length);
        return item;
    }

    public static async Task RefreshPreviewsAsync(MediaItem item)
    {
        var dir = item.DraftDir;
        if (dir == null) return;
        var v = Path.Combine(dir, "video.mp4");
        await Ffmpeg.MakeThumbAsync(v, Path.Combine(dir, "thumb.jpg"), Math.Min(item.Duration * 0.4, Math.Max(0, item.Duration - 0.5)));
        item.HasStrip = await Ffmpeg.MakeFilmstripAsync(v, Path.Combine(dir, "strip.jpg"), item.Duration);
        item.Bytes = Directory.EnumerateFiles(dir).Sum(f => new FileInfo(f).Length);
    }
}
