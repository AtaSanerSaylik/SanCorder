using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SanCorder.Capture;
using SanCorder.Core;
using SanCorder.Library;

namespace SanCorder.Media;

public sealed class ExportOptions
{
    public string? Folder { get; set; }
    public string? FileName { get; set; }
    /// <summary>null = keep quality; otherwise target file size in MB (1 MB = 1,000,000 bytes).</summary>
    public double? TargetMB { get; set; }
    public bool IncludeCam { get; set; } = true;
    /// <summary>"tiktok" = vertical 1080x1920 for TikTok (see <see cref="TikTok"/>); TargetMB is ignored then.</summary>
    public string? Preset { get; set; }
    /// <summary>Crop for this export only (the page sends the middle 9:16 part when a clip has no vertical crop).</summary>
    public CropInfo? Crop { get; set; }
}

/// <summary>
/// TikTok takes MP4 with H.264 (both its recommendation), 23 to 60 fps, 360 to 4096 px a side, up to 4 GB and 10 minutes:
/// https://developers.tiktok.com/doc/content-posting-api-media-requirements
/// It publishes no bitrate and re-encodes every upload, so the file should be as clean as is practical: near-transparent
/// constant quality, with a ceiling that keeps even a 10-minute clip below the size limit.
/// </summary>
public static class TikTok
{
    public const int Width = 1080, Height = 1920, Crf = 17, MaxKbps = 25000, AudioKbps = 256;
    /// <summary>60 for anything recorded at 60 or more. Slower sources keep their rate; repeating frames adds nothing.</summary>
    public static int Fps(double src) => src > 0 ? Math.Clamp((int)Math.Round(src), 23, 60) : 60;
}

public sealed record CompressPlan(int Width, int Height, int Fps, int VideoKbps, int AudioKbps, bool TooSmall);

public static class Exporter
{
    private static string Inv(double v) => Ffmpeg.F(v);

    public static (double tin, double tout) Range(MediaItem it)
    {
        double tin = Math.Clamp(it.TrimIn, 0, Math.Max(0, it.Duration));
        double tout = it.TrimOut > 0 ? Math.Min(it.TrimOut, it.Duration) : it.Duration;
        if (tout - tin < 0.2) { tin = 0; tout = it.Duration; }
        return (tin, tout);
    }

    public static CompressPlan Plan(int srcW, int srcH, double srcFps, double targetMB, double duration, bool hasAudio)
    {
        double bits = targetMB * 1_000_000 * 8 * 0.965;
        double total = bits / Math.Max(0.5, duration) / 1000.0;
        // Sound gives way last: ffmpeg's AAC encoder smears and dulls game audio below ~128k, while the same few
        // hundred kbps barely change the picture. (0.2.2 and earlier went down to 96k for a 2-minute 10 MB clip.)
        int audio = !hasAudio ? 0 : total > 2500 ? 192 : total > 1200 ? 160 : total > 550 ? 128 : total > 300 ? 96 : 64;
        int video = (int)Math.Max(80, total - audio);
        srcW = Math.Max(2, srcW); srcH = Math.Max(2, srcH);
        if (srcFps <= 0) srcFps = 60;
        int fps = (int)Math.Round(Math.Min(srcFps, 60));
        if (fps > 30 && video < 3000) fps = 30;
        int[] heights = { srcH, 1440, 1080, 900, 720, 540, 480, 360, 240 };
        int h = 240;
        foreach (var cand in heights.Where(x => x <= srcH).Distinct().OrderByDescending(x => x))
        {
            int cw = (int)Math.Round(srcW * (cand / (double)srcH) / 2) * 2;
            double bpp = video * 1000.0 / (cw * (double)cand * fps);
            if (bpp >= 0.045) { h = cand; break; }
        }
        h = Math.Min(h, srcH) & ~1;
        int w = (int)Math.Round(srcW * (h / (double)srcH) / 2) * 2;
        return new CompressPlan(w, h, fps, video, audio, total - audio < 120);
    }

    public static string DefaultFolder(AppSettings s) =>
        string.IsNullOrWhiteSpace(s.Output.VideoFolder) ? Paths.DefaultVideoFolder : s.Output.VideoFolder!;

    // ------------------------------------------------------------------ audio mix

    /// <summary>Decodes every track for [tin, tout), runs the same DSP as the editor and writes a float WAV.</summary>
    public static async Task<string?> MixAsync(MediaItem it, double tin, double dur, CancellationToken ct, Action<double>? progress)
    {
        var dir = it.DraftDir!;
        var tracks = it.Tracks.Where(t => File.Exists(Path.Combine(dir, t.File)) && !t.Mix.Muted && t.Mix.Volume > 0.0001).ToList();
        if (tracks.Count == 0) return null;
        var outPath = Path.Combine(Paths.Temp, $"mix-{Guid.NewGuid():N}.wav");
        var procs = new List<Process>();
        try
        {
            foreach (var t in tracks)
            {
                var p = Ffmpeg.Start(new[]
                {
                    "-hide_banner", "-nostdin", "-loglevel", "error", "-ss", Inv(tin), "-t", Inv(dur), "-i", Path.Combine(dir, t.File),
                    "-f", "f32le", "-ac", "2", "-ar", "48000", "pipe:1",
                }, stdout: true, priority: ProcessPriorityClass.BelowNormal);
                procs.Add(p);
            }
            var dsps = tracks.Select(t => new TrackDsp(t.Mix, t.Kind)).ToList();
            var master = new MasterLimiter();
            const int block = 4800;
            var mix = new float[block * 2];
            var tbuf = new float[block * 2];
            var raw = new byte[block * 8];
            long totalFrames = (long)Math.Round(dur * 48000), done = 0;
            await using var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
            WriteFloatWavHeader(fs, totalFrames);
            var bytes = new byte[block * 8];
            while (done < totalFrames)
            {
                ct.ThrowIfCancellationRequested();
                int n = (int)Math.Min(block, totalFrames - done);
                Array.Clear(mix, 0, n * 2);
                for (int k = 0; k < procs.Count; k++)
                {
                    int need = n * 8, got = 0;
                    var st = procs[k].StandardOutput.BaseStream;
                    while (got < need)
                    {
                        int r = await st.ReadAsync(raw.AsMemory(got, need - got), ct);
                        if (r <= 0) break;
                        got += r;
                    }
                    if (got < need) Array.Clear(raw, got, need - got);
                    Buffer.BlockCopy(raw, 0, tbuf, 0, need);
                    dsps[k].Process(tbuf, n, tin + done / 48000.0);
                    for (int i = 0; i < n * 2; i++) mix[i] += tbuf[i];
                }
                master.Process(mix, n);
                Buffer.BlockCopy(mix, 0, bytes, 0, n * 8);
                await fs.WriteAsync(bytes.AsMemory(0, n * 8), ct);
                done += n;
                progress?.Invoke(done / (double)totalFrames);
            }
            return outPath;
        }
        catch
        {
            try { File.Delete(outPath); } catch { }
            throw;
        }
        finally
        {
            foreach (var p in procs) { try { if (!p.HasExited) p.Kill(); } catch { } p.Dispose(); }
        }
    }

    private static void WriteFloatWavHeader(Stream s, long frames)
    {
        long data = frames * 8;
        using var w = new BinaryWriter(s, System.Text.Encoding.ASCII, true);
        w.Write("RIFF"u8.ToArray()); w.Write((uint)Math.Min(uint.MaxValue, 36 + data)); w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)3); w.Write((short)2); w.Write(48000); w.Write(48000 * 8); w.Write((short)8); w.Write((short)32);
        w.Write("data"u8.ToArray()); w.Write((uint)Math.Min(uint.MaxValue, data));
    }

    // ------------------------------------------------------------------ webcam overlay

    private sealed class CamPlan
    {
        public string File = "";
        public string? Mask;
        public int W, H, X, Y;
        public bool Circle, Mirror;
        public double SeekIn;     // seconds into cam.mp4 to start
        public double Delay;      // seconds of video before cam starts
    }

    private static CamPlan? PlanCam(MediaItem it, CropInfo? crop, int outW, int outH, double tin)
    {
        var c = it.Cam;
        if (c == null || !c.Enabled || it.DraftDir == null) return null;
        var file = Path.Combine(it.DraftDir, c.File);
        if (!System.IO.File.Exists(file)) return null;
        bool circle = c.Shape == "circle";
        int w = (int)Math.Round(outW * (crop?.CamW ?? c.W) / 2) * 2;
        int h = circle ? w : (int)Math.Round(w / Math.Max(0.3, c.Aspect) / 2) * 2;
        int x = (int)Math.Round(Math.Clamp(crop?.CamX ?? c.X, 0, 1) * outW), y = (int)Math.Round(Math.Clamp(crop?.CamY ?? c.Y, 0, 1) * outH);
        x = Math.Clamp(x, 0, Math.Max(0, outW - w)); y = Math.Clamp(y, 0, Math.Max(0, outH - h));
        double camIn = tin - c.Offset;
        var plan = new CamPlan { File = file, W = w, H = h, X = x, Y = y, Circle = circle, Mirror = c.Mirror,
            SeekIn = Math.Max(0, camIn), Delay = Math.Max(0, -camIn) };
        if (c.Shape != "rect") plan.Mask = MakeMask(w, h, circle);
        return plan;
    }

    private static string MakeMask(int w, int h, bool circle)
    {
        var path = Path.Combine(Paths.Temp, $"mask-{w}x{h}-{(circle ? "c" : "r")}.png");
        if (System.IO.File.Exists(path)) return path;
        using var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Black);
        if (circle) g.FillEllipse(Brushes.White, 0, 0, w - 1, h - 1);
        else
        {
            float r = Math.Max(4, Math.Min(w, h) * 0.08f);
            using var p = new GraphicsPath();
            p.AddArc(0, 0, 2 * r, 2 * r, 180, 90); p.AddArc(w - 1 - 2 * r, 0, 2 * r, 2 * r, 270, 90);
            p.AddArc(w - 1 - 2 * r, h - 1 - 2 * r, 2 * r, 2 * r, 0, 90); p.AddArc(0, h - 1 - 2 * r, 2 * r, 2 * r, 90, 90);
            p.CloseFigure();
            g.FillPath(Brushes.White, p);
        }
        bmp.Save(path, ImageFormat.Png);
        return path;
    }

    // ------------------------------------------------------------------ export

    /// <summary>
    /// The typed name without an ".mp4" at the end. Only that: names are full of dots ("..._18.12.2026_21.14") and up to
    /// 0.2.4 everything after the last one was dropped.
    /// </summary>
    public static string BaseName(string? typed, DateTime created)
    {
        var n = (typed ?? "").Trim();
        if (n.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) n = n[..^4].TrimEnd();
        return n.Length == 0 ? MediaLibrary.ClipBaseName(created) : Paths.SafeFileName(n);
    }

    public static async Task<string> ExportAsync(MediaItem it, ExportOptions o, AppSettings s, Action<double> progress, CancellationToken ct)
    {
        var (tin, tout) = Range(it);
        double dur = tout - tin;
        var folder = string.IsNullOrWhiteSpace(o.Folder) ? DefaultFolder(s) : o.Folder!;
        Directory.CreateDirectory(folder);
        var baseName = BaseName(o.FileName, it.Created);
        var outPath = Paths.UniqueFile(folder, baseName, ".mp4");
        var tmpOut = Path.Combine(folder, "." + Path.GetFileNameWithoutExtension(outPath) + ".part.mp4");

        string? mixWav = null;
        string videoFile; bool embeddedAudio = false;
        double mixWeight = it.Type == "clip" && it.Tracks.Count > 0 ? 0.15 : 0;
        if (it.Type == "clip")
        {
            videoFile = Path.Combine(it.DraftDir!, "video.mp4");
            mixWav = await MixAsync(it, tin, dur, ct, p => progress(p * mixWeight));
        }
        else
        {
            videoFile = it.FilePath!;
            embeddedAudio = true;
        }

        try
        {
            bool tiktok = o.Preset == "tiktok";
            bool compress = !tiktok && o.TargetMB is > 0;
            var crop = CropInfo.Clean(o.Crop ?? it.Crop);
            int picW = it.Width, picH = it.Height;   // the picture after cropping
            var mods = new List<string>();
            if (crop != null)
            {
                var (cx, cy, cw, ch) = crop.Pixels(it.Width, it.Height);
                mods.Add($"crop={cw}:{ch}:{cx}:{cy}");
                picW = cw; picH = ch;
            }
            bool trimmed = tin > 0.01 || tout < it.Duration - 0.01;
            bool hasAudio = mixWav != null || embeddedAudio;

            if (!compress)
            {
                var args = new List<string>();
                int outW = picW, outH = picH;
                if (tiktok)
                {
                    outW = TikTok.Width; outH = TikTok.Height;
                    // fills the frame whatever comes in; a picture that is already 9:16 loses nothing here
                    mods.Add($"scale={outW}:{outH}:force_original_aspect_ratio=increase:flags=lanczos,crop={outW}:{outH},setsar=1");
                    mods.Add($"fps={TikTok.Fps(it.Fps)}");
                }
                var cam = o.IncludeCam ? PlanCam(it, crop, outW, outH, tin) : null;
                bool copyVideo = cam == null && !trimmed && mods.Count == 0;
                if (!copyVideo) args.AddRange(new[] { "-ss", Inv(tin), "-t", Inv(dur) });
                args.AddRange(new[] { "-i", videoFile });
                int nextInput = 1;
                int audioInput = embeddedAudio ? 0 : -1;
                if (mixWav != null) { args.AddRange(new[] { "-i", mixWav }); audioInput = nextInput++; }
                var (filter, vlabel, camInputs) = BuildVideoFilter(cam, mods, ref nextInput);
                args.InsertRange(args.Count, camInputs);
                if (filter != null) args.AddRange(new[] { "-filter_complex", filter, "-map", vlabel! });
                else args.AddRange(new[] { "-map", "0:v:0" });
                if (copyVideo) args.AddRange(new[] { "-c:v", "copy" });
                else if (tiktok) args.AddRange(TikTokEncoder(TikTok.Fps(it.Fps)));
                else args.AddRange(HqEncoder(outW, outH, it.Fps));
                if (audioInput >= 0) args.AddRange(new[] { "-map", $"{audioInput}:a:0?" }.Concat(AacArgs(256)));
                args.AddRange(new[] { "-t", Inv(dur), "-movflags", "+faststart", tmpOut });
                var r = await Ffmpeg.RunAsync(args, ct, t => progress(mixWeight + (1 - mixWeight) * Math.Clamp(t / dur, 0, 1)));
                if (!r.Ok) throw new Exception(r.StdErrTail);
            }
            else
            {
                var plan = Plan(picW, picH, it.Fps, o.TargetMB!.Value, dur, hasAudio);
                var cam = o.IncludeCam ? PlanCam(it, crop, plan.Width, plan.Height, tin) : null;
                mods.Add($"scale={plan.Width}:{plan.Height}:flags=lanczos,setsar=1");
                mods.Add($"fps={plan.Fps}");
                var log = Path.Combine(Paths.Temp, "x264-" + Guid.NewGuid().ToString("N"));
                string preset = dur * plan.Width * plan.Height * plan.Fps < 180.0 * 1280 * 720 * 60 ? "medium" : "fast";
                int vk = plan.VideoKbps;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    for (int pass = 1; pass <= 2; pass++)
                    {
                        var args = new List<string> { "-ss", Inv(tin), "-t", Inv(dur), "-i", videoFile };
                        int nextInput = 1;
                        int audioInput = embeddedAudio ? 0 : -1;
                        if (mixWav != null && pass == 2) { args.AddRange(new[] { "-i", mixWav }); audioInput = nextInput++; }
                        var (filter, vlabel, camInputs) = BuildVideoFilter(cam, mods, ref nextInput);
                        args.AddRange(camInputs);
                        args.AddRange(new[] { "-filter_complex", filter!, "-map", vlabel! });
                        // every video option names the video stream, so none of them reaches the audio encoder
                        args.AddRange(new[] { "-c:v", "libx264", "-preset:v", preset, "-b:v", $"{vk}k", "-maxrate:v", $"{(int)(vk * 1.6)}k", "-bufsize:v", $"{vk * 2}k",
                            "-pix_fmt", "yuv420p", "-pass:v", pass.ToString(), "-passlogfile:v", log });
                        if (pass == 1) args.AddRange(new[] { "-an", "-t", Inv(dur), "-f", "null", "NUL" });
                        else
                        {
                            if (audioInput >= 0 && plan.AudioKbps > 0) args.AddRange(new[] { "-map", $"{audioInput}:a:0?" }.Concat(AacArgs(plan.AudioKbps)));
                            args.AddRange(new[] { "-t", Inv(dur), "-movflags", "+faststart", tmpOut });
                        }
                        double baseP = mixWeight + (1 - mixWeight) * (pass == 1 ? 0 : 0.4);
                        double span = (1 - mixWeight) * (pass == 1 ? 0.4 : 0.6);
                        var r = await Ffmpeg.RunAsync(args, ct, t => progress(baseP + span * Math.Clamp(t / dur, 0, 1)));
                        if (!r.Ok) throw new Exception(r.StdErrTail);
                    }
                    long limit = (long)(o.TargetMB.Value * 1_000_000);
                    long size = new FileInfo(tmpOut).Length;
                    if (size <= limit || attempt == 1) break;
                    vk = (int)Math.Max(60, vk * (limit / (double)size) * 0.96);
                    Log.Info($"export over target ({size} > {limit}), retrying at {vk}k");
                }
                foreach (var f in Directory.GetFiles(Paths.Temp, Path.GetFileName(log) + "*")) try { File.Delete(f); } catch { }
            }
            File.Move(tmpOut, outPath, true);
            return outPath;
        }
        finally
        {
            if (mixWav != null) try { File.Delete(mixWav); } catch { }
            try { if (File.Exists(tmpOut)) File.Delete(tmpOut); } catch { }
        }
    }

    /// <summary>Builds the -filter_complex graph: the given filters (crop, scale, fps) on the main video, then the webcam overlay.</summary>
    private static (string? filter, string? label, List<string> inputs) BuildVideoFilter(CamPlan? cam, List<string> mods, ref int nextInput)
    {
        var inputs = new List<string>();
        var parts = new List<string>();
        string baseChain = "[0:v:0]";
        if (cam == null && mods.Count == 0) return (null, null, inputs);

        if (cam != null)
        {
            if (cam.SeekIn > 0) inputs.AddRange(new[] { "-ss", Inv(cam.SeekIn) });
            if (cam.Delay > 0) inputs.AddRange(new[] { "-itsoffset", Inv(cam.Delay) });
            inputs.AddRange(new[] { "-i", cam.File });
            int camIdx = nextInput++;
            int maskIdx = -1;
            if (cam.Mask != null) { inputs.AddRange(new[] { "-loop", "1", "-i", cam.Mask }); maskIdx = nextInput++; }
            parts.Add($"{baseChain}{(mods.Count > 0 ? string.Join(",", mods) : "null")}[base]");
            var c = new List<string>();
            if (cam.Mirror) c.Add("hflip");
            if (cam.Circle) c.Add("crop='min(iw,ih)':'min(iw,ih)'");
            c.Add($"scale={cam.W}:{cam.H}:flags=bicubic");
            c.Add("format=yuva420p");
            parts.Add($"[{camIdx}:v:0]{string.Join(",", c)}[cam0]");
            if (maskIdx >= 0)
            {
                parts.Add($"[{maskIdx}:v:0]format=gray,scale={cam.W}:{cam.H}[mask]");
                parts.Add("[cam0][mask]alphamerge[cam]");
            }
            else parts.Add("[cam0]null[cam]");
            parts.Add($"[base][cam]overlay={cam.X}:{cam.Y}:eof_action=pass:shortest=0,format=yuv420p[vout]");
            return (string.Join(";", parts), "[vout]", inputs);
        }
        parts.Add($"{baseChain}{string.Join(",", mods)},format=yuv420p[vout]");
        return (string.Join(";", parts), "[vout]", inputs);
    }

    /// <summary>Stereo 48 kHz AAC. The mix is float, so it is handed over as is and only rounded once, here.</summary>
    public static string[] AacArgs(int kbps) => new[] { "-c:a", "aac", "-b:a", $"{kbps}k", "-ar", "48000", "-ac", "2" };

    /// <summary>x264 rather than the GPU: at the same size it keeps visibly more detail, and here nothing is waiting for it.</summary>
    private static IEnumerable<string> TikTokEncoder(int fps) => new[]
    {
        "-c:v", "libx264", "-preset:v", "medium", "-crf:v", TikTok.Crf.ToString(), "-maxrate:v", $"{TikTok.MaxKbps}k", "-bufsize:v", $"{TikTok.MaxKbps * 2}k",
        "-profile:v", "high", "-level:v", "4.2", "-g:v", (fps * 2).ToString(), "-pix_fmt", "yuv420p",
    };

    private static IEnumerable<string> HqEncoder(MediaItem it) => HqEncoder(it.Width, it.Height, it.Fps);

    private static IEnumerable<string> HqEncoder(int w, int h, double fps)
    {
        string codec = "h264";
        string fam = Encoders.ResolveFamily("auto", codec);
        var p = new VideoProfile(fam, codec, Encoders.EncoderName(fam, codec), w, h, (int)Math.Round(fps > 0 ? fps : 60),
            "quality", 60000, 18, w, h);
        var a = Encoders.EncoderArgs(p, lowLatency: false, gop: Math.Max(30, p.Fps * 2));
        if (fam is "qsv" or "nvenc" or "amf") a.AddRange(new[] { "-pix_fmt", "nv12" });
        return a;
    }

    // ------------------------------------------------------------------ trim in place

    /// <summary>Cuts a draft (all tracks + webcam) or a plain video file to [TrimIn, TrimOut] and overwrites it.</summary>
    public static async Task TrimInPlaceAsync(MediaItem it, Action<double> progress, CancellationToken ct)
    {
        var (tin, tout) = Range(it);
        double dur = tout - tin;
        if (it.Type == "clip")
        {
            var dir = it.DraftDir!;
            var jobs = new List<(string src, string dst, List<string> args)>();
            var v = Path.Combine(dir, "video.mp4");
            var vTmp = Path.Combine(dir, "video.trim.mp4");
            var vArgs = new List<string> { "-ss", Inv(tin), "-t", Inv(dur), "-i", v, "-map", "0:v:0" };
            vArgs.AddRange(HqEncoder(it));
            vArgs.AddRange(new[] { "-movflags", "+faststart", vTmp });
            jobs.Add((v, vTmp, vArgs));
            foreach (var t in it.Tracks)
            {
                var src = Path.Combine(dir, t.File);
                if (!File.Exists(src)) continue;
                // lossless drafts stay lossless; older AAC drafts are re-encoded generously
                bool flac = src.EndsWith(".flac", StringComparison.OrdinalIgnoreCase);
                var dst = Path.Combine(dir, t.Id + (flac ? ".trim.flac" : ".trim.m4a"));
                var tArgs = new List<string> { "-ss", Inv(tin), "-t", Inv(dur), "-i", src };
                tArgs.AddRange(flac ? ClipBuilder.FlacArgs : AacArgs(256));
                tArgs.Add(dst);
                jobs.Add((src, dst, tArgs));
            }
            CamInfo? newCam = null;
            if (it.Cam != null && File.Exists(Path.Combine(dir, it.Cam.File)))
            {
                double camIn = tin - it.Cam.Offset;
                double camDur = camIn >= 0 ? dur : dur + camIn;
                if (camDur > 0.2)
                {
                    var src = Path.Combine(dir, it.Cam.File);
                    var dst = Path.Combine(dir, "cam.trim.mp4");
                    var cArgs = new List<string> { "-ss", Inv(Math.Max(0, camIn)), "-t", Inv(camDur), "-i", src, "-map", "0:v:0" };
                    cArgs.AddRange(HqEncoder(new MediaItem { Width = 1280, Height = 720, Fps = 30 }));
                    cArgs.AddRange(new[] { "-movflags", "+faststart", dst });
                    jobs.Add((src, dst, cArgs));
                    newCam = Json.Clone(it.Cam);
                    newCam.Offset = camIn >= 0 ? 0 : -camIn;
                }
            }
            for (int i = 0; i < jobs.Count; i++)
            {
                int idx = i;
                var r = await Ffmpeg.RunAsync(jobs[i].args, ct, t => progress((idx + Math.Clamp(t / dur, 0, 1)) / jobs.Count));
                if (!r.Ok)
                {
                    foreach (var j in jobs) try { File.Delete(j.dst); } catch { }
                    throw new Exception(r.StdErrTail);
                }
            }
            foreach (var j in jobs) await MoveRetryAsync(j.dst, j.src);
            if (it.Cam != null && newCam == null) { try { File.Delete(Path.Combine(dir, it.Cam.File)); } catch { } it.Cam = null; }
            else if (newCam != null) it.Cam = newCam;
            foreach (var t in it.Tracks)
            {
                // range edits move with the cut; waveforms are rebuilt on the next open
                t.Mix.Segments = (t.Mix.Segments ?? new())
                    .Select(s => new GainSegment { Start = Math.Max(0, s.Start - tin), End = Math.Min(dur, s.End - tin), Gain = s.Gain })
                    .Where(s => s.End - s.Start > 0.01).ToList();
                try { File.Delete(Peaks.CachePath(dir, t.Id)); } catch { }
            }
            it.Duration = dur;
            it.TrimIn = 0; it.TrimOut = 0;
            await ClipBuilder.RefreshPreviewsAsync(it);
        }
        else
        {
            var src = it.FilePath!;
            var tmp = Path.Combine(Path.GetDirectoryName(src)!, "." + Path.GetFileNameWithoutExtension(src) + ".trim.mp4");
            var args = new List<string> { "-ss", Inv(tin), "-t", Inv(dur), "-i", src, "-map", "0:v:0" };
            args.AddRange(HqEncoder(it));
            args.AddRange(new[] { "-map", "0:a:0?" }.Concat(AacArgs(256)));
            args.AddRange(new[] { "-movflags", "+faststart", tmp });
            var r = await Ffmpeg.RunAsync(args, ct, t => progress(Math.Clamp(t / dur, 0, 1)));
            if (!r.Ok) { try { File.Delete(tmp); } catch { } throw new Exception(r.StdErrTail); }
            await MoveRetryAsync(tmp, src);
            it.Duration = dur; it.TrimIn = 0; it.TrimOut = 0;
            it.Bytes = new FileInfo(src).Length;
            await RefreshFileThumbAsync(it);
        }
    }

    /// <summary>The page may still hold the old file open for a moment; retry the replace.</summary>
    private static async Task MoveRetryAsync(string from, string to)
    {
        for (int i = 0; ; i++)
        {
            try { File.Move(from, to, true); return; }
            catch (IOException) when (i < 25) { await Task.Delay(200); }
            catch (UnauthorizedAccessException) when (i < 25) { await Task.Delay(200); }
        }
    }

    public static string ThumbFor(MediaItem it) => Path.Combine(Paths.Cache, it.Id + ".jpg");
    public static string StripFor(MediaItem it) => Path.Combine(Paths.Cache, it.Id + "-strip.jpg");

    public static async Task RefreshFileThumbAsync(MediaItem it)
    {
        if (it.FilePath == null) return;
        if (it.Type == "image")
        {
            try
            {
                using var img = Image.FromFile(it.FilePath);
                int w = 480, h = Math.Max(1, (int)(img.Height * (480.0 / img.Width)));
                using var small = new Bitmap(img, w, h);
                small.Save(ThumbFor(it), ImageFormat.Jpeg);
            }
            catch { }
            return;
        }
        await Ffmpeg.MakeThumbAsync(it.FilePath, ThumbFor(it), Math.Min(it.Duration * 0.4, Math.Max(0, it.Duration - 0.5)));
        it.HasStrip = await Ffmpeg.MakeFilmstripAsync(it.FilePath, StripFor(it), it.Duration);
    }
}
