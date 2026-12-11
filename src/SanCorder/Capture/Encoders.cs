using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using SanCorder.Core;
using SanCorder.Media;

namespace SanCorder.Capture;

public static class Clock
{
    public static double Now => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
}

public sealed class EncoderInfo
{
    public List<string> Available { get; set; } = new();
    public string Key { get; set; } = "";
    public bool Has(string name) => Available.Contains(name);
    public bool HasFamily(string fam) => Available.Any(a => a.EndsWith("_" + fam));
}

public sealed record VideoProfile(string Family, string Codec, string Encoder, int Width, int Height, int Fps,
    string RateControl, int BitrateKbps, int Quality, int NativeWidth, int NativeHeight);

public static class Encoders
{
    public static EncoderInfo Info { get; private set; } = new();
    private static readonly string CacheFile = Path.Combine(Paths.Local, "encoders.json");
    private static readonly string[] Candidates =
    {
        "h264_qsv", "hevc_qsv", "av1_qsv", "h264_nvenc", "hevc_nvenc", "av1_nvenc", "h264_amf", "hevc_amf", "av1_amf",
    };

    public static async Task ProbeAsync()
    {
        string key = "";
        try
        {
            var fi = new FileInfo(Paths.FFmpeg);
            key = $"{fi.Length}-{fi.LastWriteTimeUtc.Ticks}-{GpuKey()}";
            if (File.Exists(CacheFile))
            {
                var cached = JsonSerializer.Deserialize<EncoderInfo>(File.ReadAllText(CacheFile), Json.Options);
                if (cached != null && cached.Key == key) { Info = cached; return; }
            }
        }
        catch { }

        var found = new List<string>();
        var tasks = Candidates.Select(async enc =>
        {
            var r = await Ffmpeg.RunAsync(new[]
            {
                "-f", "lavfi", "-i", "color=c=black:s=640x360:r=30", "-frames:v", "4", "-pix_fmt", "nv12", "-c:v", enc, "-f", "null", "-",
            }, priority: System.Diagnostics.ProcessPriorityClass.Normal);
            if (r.Ok) lock (found) found.Add(enc);
        });
        await Task.WhenAll(tasks);
        var info = new EncoderInfo { Available = Candidates.Where(found.Contains).ToList(), Key = key };
        Info = info;
        Log.Info("hardware encoders: " + string.Join(", ", info.Available));
        try { File.WriteAllText(CacheFile, JsonSerializer.Serialize(info, Json.Options)); } catch { }
    }

    private static string GpuKey()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (k == null) return "";
            var parts = new List<string>();
            foreach (var sub in k.GetSubKeyNames())
            {
                using var s = k.OpenSubKey(sub);
                var d = s?.GetValue("DriverDesc") as string;
                var v = s?.GetValue("DriverVersion") as string;
                if (d != null) parts.Add(d + v);
            }
            return string.Join("|", parts).GetHashCode().ToString("x");
        }
        catch { return ""; }
    }

    /// <summary>Best hardware family for the requested codec, "cpu" when none.</summary>
    public static string ResolveFamily(string pref, string codec)
    {
        if (pref != "auto")
        {
            if (pref == "cpu") return "cpu";
            if (Info.Has($"{codec}_{pref}")) return pref;
        }
        foreach (var fam in new[] { "qsv", "nvenc", "amf" })
            if (Info.Has($"{codec}_{fam}")) return fam;
        return "cpu";
    }

    public static string EncoderName(string family, string codec) => family == "cpu"
        ? codec switch { "hevc" => "libx265", "av1" => "libaom-av1", _ => "libx264" }
        : $"{codec}_{family}";

    public static string FamilyLabel(string fam) => fam switch
    {
        "qsv" => "Intel", "nvenc" => "NVIDIA", "amf" => "AMD", _ => "CPU",
    };

    // Potato, Light, Balanced, Smooth, High, Best ("as you see it": full resolution, display refresh rate, constant quality)
    private static readonly (string res, int fps, string rc, int kbps, int q)[] Presets =
    {
        ("480", 30, "vbr", 2500, 28),
        ("720", 30, "vbr", 5000, 26),
        ("1080", 30, "vbr", 9000, 24),
        ("1080", 60, "vbr", 16000, 22),
        ("native", 60, "vbr", 35000, 20),
        ("native", 0, "quality", 90000, 18),
    };

    public static VideoProfile Resolve(QualitySettings q, int nativeW, int nativeH, int refresh)
    {
        string res = q.Resolution; int fps = q.Fps; string rc = q.RateControl; int kbps = q.BitrateKbps; int ql = q.QualityLevel;
        if (q.Preset >= 1 && q.Preset <= Presets.Length)
        {
            var p = Presets[q.Preset - 1];
            (res, fps, rc, kbps, ql) = p;
            // "High" at native size: keep the bitrate in step with very large screens (1440p, 4K)
            if (res == "native" && rc == "vbr") kbps = Math.Max(kbps, (int)(nativeW * (double)nativeH * fps * 0.13 / 1000));
        }
        string codec = q.Codec is "hevc" or "av1" ? q.Codec : "h264";
        string fam = ResolveFamily(q.Encoder, codec);
        if (fam == "cpu" && codec != "h264") codec = "h264"; // software HEVC/AV1 would cripple games
        if (fps <= 0) fps = Math.Clamp(refresh, 30, 144);
        nativeW = Math.Max(2, nativeW & ~1); nativeH = Math.Max(2, nativeH & ~1);
        int h = res == "native" || !int.TryParse(res, out int rh) ? nativeH : Math.Min(rh, nativeH);
        h &= ~1;
        int w = (int)Math.Round(nativeW * (h / (double)nativeH) / 2.0) * 2;
        return new VideoProfile(fam, codec, EncoderName(fam, codec), w, h, fps, rc, kbps, ql, nativeW, nativeH);
    }

    public static PresetInfo[] PresetTable() => Presets.Select((p, i) => new PresetInfo(i + 1, p.res, p.fps, p.rc, p.kbps, p.q)).ToArray();

    public sealed record PresetInfo(int Id, string Resolution, int Fps, string RateControl, int BitrateKbps, int Quality);

    // ---------------------------------------------------------------- ffmpeg arguments

    /// <summary>
    /// Every option names the video stream (:v). Without it ffmpeg applies an option to all streams: in 0.2.2
    /// -global_quality 18 also reached the AAC encoder of exports, which then ignored its bitrate and came out
    /// around 80 kbps with clearly audible damage.
    /// </summary>
    public static List<string> EncoderArgs(VideoProfile p, bool lowLatency, int gop)
    {
        var a = new List<string> { "-c:v", p.Encoder };
        int max = (int)(p.BitrateKbps * 1.5), buf = p.BitrateKbps * 2;
        switch (p.Family)
        {
            case "qsv":
                a.AddRange(new[] { "-preset:v", lowLatency ? "veryfast" : "medium", "-look_ahead:v", "0", "-async_depth:v", "2", "-g:v", gop.ToString(), "-bf:v", "0" });
                if (p.Codec == "h264") a.AddRange(new[] { "-profile:v", "high" });
                if (p.Codec == "hevc") a.AddRange(new[] { "-profile:v", "main" });
                if (p.RateControl == "quality") a.AddRange(new[] { "-global_quality:v", p.Quality.ToString() });
                else a.AddRange(new[] { "-b:v", $"{p.BitrateKbps}k", "-maxrate:v", $"{max}k", "-bufsize:v", $"{buf}k" });
                break;
            case "nvenc":
                a.AddRange(new[] { "-preset:v", lowLatency ? "p4" : "p6", "-tune:v", lowLatency ? "ll" : "hq", "-g:v", gop.ToString(), "-bf:v", "0" });
                if (p.RateControl == "quality") a.AddRange(new[] { "-rc:v", "vbr", "-cq:v", p.Quality.ToString(), "-b:v", "0", "-maxrate:v", $"{p.BitrateKbps}k" });
                else a.AddRange(new[] { "-rc:v", "vbr", "-b:v", $"{p.BitrateKbps}k", "-maxrate:v", $"{max}k", "-bufsize:v", $"{buf}k" });
                break;
            case "amf":
                a.AddRange(new[] { "-usage:v", lowLatency ? "lowlatency" : "transcoding", "-quality:v", lowLatency ? "speed" : "quality", "-g:v", gop.ToString(), "-bf:v", "0" });
                if (p.RateControl == "quality") a.AddRange(new[] { "-rc:v", "cqp", "-qp_i:v", p.Quality.ToString(), "-qp_p:v", (p.Quality + 2).ToString() });
                else a.AddRange(new[] { "-rc:v", "vbr_peak", "-b:v", $"{p.BitrateKbps}k", "-maxrate:v", $"{max}k", "-bufsize:v", $"{buf}k" });
                break;
            default:
                a.AddRange(new[] { "-preset:v", lowLatency ? "veryfast" : "medium", "-g:v", gop.ToString() });
                if (lowLatency) a.AddRange(new[] { "-tune:v", "zerolatency" });
                if (p.RateControl == "quality") a.AddRange(new[] { "-crf:v", p.Quality.ToString() });
                else a.AddRange(new[] { "-b:v", $"{p.BitrateKbps}k", "-maxrate:v", $"{max}k", "-bufsize:v", $"{buf}k" });
                a.AddRange(new[] { "-pix_fmt", "yuv420p" });
                break;
        }
        return a;
    }

    private const string Bt709 = "out_range=tv:out_color_matrix=bt709:out_color_primaries=bt709:out_color_transfer=bt709";

    /// <summary>gfxcapture -> GPU encoder -> MPEG-TS on stdout.</summary>
    public static List<string> ScreenCaptureArgs(VideoProfile p, ulong hwnd, ulong hmonitor, bool cursor)
    {
        bool scale = p.Width != p.NativeWidth || p.Height != p.NativeHeight;
        var src = new List<string>();
        src.Add(hwnd != 0 ? $"hwnd={hwnd}" : $"hmonitor={hmonitor}");
        src.Add($"max_framerate={p.Fps}");
        src.Add($"capture_cursor={(cursor ? 1 : 0)}");
        src.Add("resize_mode=scale_aspect");
        string vf;
        switch (p.Family)
        {
            case "qsv":
                src.Add("width=-2"); src.Add("height=-2");
                vf = "hwmap=derive_device=qsv,format=qsv,vpp_qsv=format=nv12" + (scale ? $":w={p.Width}:h={p.Height}" : "") + ":" + Bt709;
                break;
            case "nvenc":
            case "amf":
                src.Add($"width={p.Width}"); src.Add($"height={p.Height}");
                vf = "null";
                break;
            default:
                src.Add("width=-2"); src.Add("height=-2");
                vf = "hwdownload,format=bgra,scale=" + $"{p.Width}:{p.Height}:flags=bilinear:out_color_matrix=bt709:out_range=tv" + ",format=yuv420p";
                break;
        }
        var a = new List<string>
        {
            "-hide_banner", "-loglevel", "warning", "-nostats",
            "-f", "lavfi", "-i", "gfxcapture=" + string.Join(":", src),
            "-vf", vf,
            "-fps_mode", "cfr", "-r", p.Fps.ToString(),
        };
        a.AddRange(EncoderArgs(p, true, p.Fps));
        a.AddRange(new[] { "-an", "-f", "mpegts", "-flush_packets", "1", "-muxdelay", "0", "-muxpreload", "0", "pipe:1" });
        return a;
    }

    public static List<string> WebcamArgs(string device, int w, int h, int fps, bool mjpeg)
    {
        string fam = ResolveFamily("auto", "h264");
        var prof = new VideoProfile(fam, "h264", EncoderName(fam, "h264"), w, h, fps, "vbr", h >= 1080 ? 6000 : 3500, 23, w, h);
        var a = new List<string> { "-hide_banner", "-loglevel", "warning", "-nostats", "-f", "dshow", "-rtbufsize", "128M" };
        a.AddRange(new[] { "-video_size", $"{w}x{h}", "-framerate", fps.ToString() });
        if (mjpeg) a.AddRange(new[] { "-vcodec", "mjpeg" });
        a.AddRange(new[] { "-i", "video=" + device, "-vf", "format=nv12", "-fps_mode", "cfr", "-r", fps.ToString() });
        var enc = EncoderArgs(prof, true, fps);
        if (fam == "cpu") { enc[enc.IndexOf("veryfast")] = "ultrafast"; }
        a.AddRange(enc);
        a.AddRange(new[] { "-an", "-f", "mpegts", "-flush_packets", "1", "-muxdelay", "0", "-muxpreload", "0", "pipe:1" });
        return a;
    }
}
