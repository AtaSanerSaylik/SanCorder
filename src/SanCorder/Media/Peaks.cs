using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SanCorder.Core;

namespace SanCorder.Media;

/// <summary>Loudness overview of an audio file: waveform lanes in the editor and the "did this app make a sound" check.</summary>
public sealed class PeakData
{
    /// <summary>Bins per second.</summary>
    public int Rate { get; set; }
    /// <summary>Peak per bin, 0..1, three decimals.</summary>
    public float[] Peak { get; set; } = Array.Empty<float>();
    /// <summary>RMS per bin, 0..1.</summary>
    public float[] Rms { get; set; } = Array.Empty<float>();
}

public static class Peaks
{
    private const int DecodeRate = 8000;

    public static string CachePath(string dir, string trackId) => Path.Combine(dir, trackId + ".peaks.json");

    /// <summary>Decodes the file to mono at a low rate and reduces it to <paramref name="rate"/> bins per second.</summary>
    public static async Task<PeakData?> ComputeAsync(string file, int rate = 50, CancellationToken ct = default)
    {
        if (!File.Exists(file)) return null;
        int per = Math.Max(1, DecodeRate / rate);
        var peaks = new List<float>(4096);
        var rms = new List<float>(4096);
        using var p = Ffmpeg.Start(new[]
        {
            "-hide_banner", "-nostdin", "-loglevel", "error", "-i", file,
            "-vn", "-ac", "1", "-ar", DecodeRate.ToString(), "-f", "f32le", "pipe:1",
        }, stdout: true, priority: ProcessPriorityClass.BelowNormal);
        try
        {
            var st = p.StandardOutput.BaseStream;
            var buf = new byte[per * 4 * 64];
            int carry = 0;
            float pk = 0; double sq = 0; int n = 0;
            while (true)
            {
                int r = await st.ReadAsync(buf.AsMemory(carry, buf.Length - carry), ct);
                if (r <= 0) break;
                int len = carry + r;
                int whole = len / 4 * 4;
                for (int i = 0; i < whole; i += 4)
                {
                    float v = Math.Abs(BitConverter.ToSingle(buf, i));
                    if (v > pk) pk = v;
                    sq += v * v; n++;
                    if (n == per) { peaks.Add(pk); rms.Add((float)Math.Sqrt(sq / n)); pk = 0; sq = 0; n = 0; }
                }
                carry = len - whole;
                if (carry > 0) Buffer.BlockCopy(buf, whole, buf, 0, carry);
            }
            if (n > per / 4) { peaks.Add(pk); rms.Add((float)Math.Sqrt(sq / n)); }
            await p.WaitForExitAsync(ct);
        }
        finally { try { if (!p.HasExited) p.Kill(); } catch { } }
        // five decimals keep levels down to about -100 dBFS (three stopped at -60, so room noise read as silence)
        static float R(float v) => MathF.Round(Math.Min(1f, v), 5);
        return new PeakData { Rate = rate, Peak = peaks.Select(R).ToArray(), Rms = rms.Select(R).ToArray() };
    }

    /// <summary>Waveform for a clip track, cached next to it.</summary>
    public static async Task<PeakData?> ForTrackAsync(string dir, string trackId, string file)
    {
        var cache = CachePath(dir, trackId);
        var src = Path.Combine(dir, file);
        try
        {
            if (File.Exists(cache) && File.GetLastWriteTimeUtc(cache) >= File.GetLastWriteTimeUtc(src))
                return JsonSerializer.Deserialize<PeakData>(await File.ReadAllTextAsync(cache), Json.Options);
        }
        catch { }
        var d = await ComputeAsync(src);
        if (d == null) return null;
        try { await File.WriteAllTextAsync(cache, JsonSerializer.Serialize(d, Json.Compact)); } catch { }
        return d;
    }

    /// <summary>
    /// True when the audio has, in total, more than half a second of real sound. A notification blip, a click
    /// or the hiss of an idle stream stays under it, so background apps don't become tracks.
    /// </summary>
    public static bool IsAudible(PeakData d)
    {
        if (d.Rms.Length == 0) return false;
        const float rmsFloor = 0.006f;   // about -44 dBFS
        int need = Math.Max(3, (int)Math.Ceiling(d.Rate * 0.6));
        int loud = 0;
        foreach (var v in d.Rms) if (v >= rmsFloor && ++loud >= need) return true;
        return false;
    }
}
