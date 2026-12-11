using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SanCorder.Core;
using SanCorder.Interop;

namespace SanCorder.Media;

public sealed class FfResult
{
    public int ExitCode;
    public string StdErrTail = "";
    public bool Ok => ExitCode == 0;
}

public static class Ffmpeg
{
    public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string F(double v) => v.ToString("0.######", Inv);

    public static Process Start(IEnumerable<string> args, bool stdin = false, bool stdout = false,
        ProcessPriorityClass priority = ProcessPriorityClass.Normal, Action<string>? onStdErr = null)
    {
        var psi = new ProcessStartInfo(Paths.FFmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = stdin,
            RedirectStandardOutput = stdout,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Paths.Temp,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) onStdErr?.Invoke(e.Data); };
        p.Start();
        JobObject.Add(p);
        try { p.PriorityClass = priority; } catch { }
        p.BeginErrorReadLine();
        return p;
    }

    /// <summary>Runs ffmpeg to completion. Progress is reported in seconds of output time.</summary>
    public static async Task<FfResult> RunAsync(IEnumerable<string> args, CancellationToken ct = default,
        Action<double>? progress = null, ProcessPriorityClass priority = ProcessPriorityClass.BelowNormal, Func<Stream, Task>? feedStdin = null)
    {
        var list = new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", "error" };
        if (progress != null) { list.AddRange(new[] { "-progress", "pipe:1", "-nostats" }); }
        list.AddRange(args);
        if (feedStdin != null) list.Remove("-nostdin");
        var tail = new Queue<string>();
        var psi = new ProcessStartInfo(Paths.FFmpeg)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = progress != null, RedirectStandardError = true,
            RedirectStandardInput = feedStdin != null,
            StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Paths.Temp,
        };
        foreach (var a in list) psi.ArgumentList.Add(a);
        using var p = new Process { StartInfo = psi };
        p.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            lock (tail) { tail.Enqueue(e.Data); while (tail.Count > 30) tail.Dequeue(); }
        };
        p.Start();
        JobObject.Add(p);
        try { p.PriorityClass = priority; } catch { }
        p.BeginErrorReadLine();
        using var reg = ct.Register(() => { try { if (!p.HasExited) p.Kill(true); } catch { } });

        Task feeder = Task.CompletedTask;
        if (feedStdin != null)
        {
            feeder = Task.Run(async () =>
            {
                try { await feedStdin(p.StandardInput.BaseStream); }
                catch (IOException) { }
                finally { try { p.StandardInput.Close(); } catch { } }
            });
        }

        if (progress != null)
        {
            string? line;
            while ((line = await p.StandardOutput.ReadLineAsync()) != null)
            {
                if (line.StartsWith("out_time_us=") && long.TryParse(line.AsSpan(12), out long us) && us >= 0)
                    progress(us / 1_000_000.0);
            }
        }
        await p.WaitForExitAsync(CancellationToken.None);
        try { await feeder; } catch { }
        var res = new FfResult { ExitCode = p.ExitCode };
        lock (tail) res.StdErrTail = string.Join("\n", tail);
        if (!res.Ok && !ct.IsCancellationRequested) Log.Warn($"ffmpeg failed ({p.ExitCode}): {string.Join(' ', list)}\n{res.StdErrTail}");
        ct.ThrowIfCancellationRequested();
        return res;
    }

    /// <summary>Reads the duration (seconds) of a media file from ffmpeg's banner.</summary>
    public static async Task<(double duration, int w, int h, double fps)> ProbeAsync(string file)
    {
        var psi = new ProcessStartInfo(Paths.FFmpeg)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "-hide_banner", "-nostdin", "-i", file }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string err = await p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        double dur = 0; int w = 0, h = 0; double fps = 0;
        var m = System.Text.RegularExpressions.Regex.Match(err, @"Duration: (\d+):(\d+):(\d+(?:\.\d+)?)");
        if (m.Success) dur = int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + double.Parse(m.Groups[3].Value, Inv);
        var v = System.Text.RegularExpressions.Regex.Match(err, @"Video: .*?, (\d{2,5})x(\d{2,5})");
        if (v.Success) { w = int.Parse(v.Groups[1].Value); h = int.Parse(v.Groups[2].Value); }
        var f = System.Text.RegularExpressions.Regex.Match(err, @"(\d+(?:\.\d+)?) fps");
        if (f.Success) fps = double.Parse(f.Groups[1].Value, Inv);
        return (dur, w, h, fps);
    }

    public static async Task<bool> MakeThumbAsync(string video, string outJpg, double at, int width = 480)
    {
        var r = await RunAsync(new[] { "-ss", F(Math.Max(0, at)), "-i", video, "-frames:v", "1", "-vf", $"scale={width}:-2", "-q:v", "4", outJpg });
        return r.Ok && File.Exists(outJpg);
    }

    /// <summary>A horizontal sprite of <paramref name="count"/> frames for the editor timeline.</summary>
    public static async Task<bool> MakeFilmstripAsync(string video, string outJpg, double duration, int count = 24)
    {
        if (duration <= 0) return false;
        double rate = count / duration;
        var r = await RunAsync(new[]
        {
            "-skip_frame", "nokey", "-i", video, "-an",
            "-vf", $"fps={F(rate)}:round=down,scale=-2:90,tile={count}x1:padding=0:color=black",
            "-frames:v", "1", "-q:v", "5", outJpg,
        });
        if (!r.Ok || !File.Exists(outJpg))
        {
            r = await RunAsync(new[]
            {
                "-i", video, "-an", "-vf", $"fps={F(rate)},scale=-2:90,tile={count}x1", "-frames:v", "1", "-q:v", "5", outJpg,
            });
        }
        return r.Ok && File.Exists(outJpg);
    }
}
