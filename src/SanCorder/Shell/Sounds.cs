using System;
using System.Collections.Generic;
using System.IO;
using System.Media;
using SanCorder.Core;

namespace SanCorder.UI;

/// <summary>
/// Short cues synthesized at startup (no audio files to ship): a bright two-note chime when a clip is saved,
/// a rising pair when a recording starts, a falling pair when it stops, a soft tick for screenshots.
/// </summary>
public static class Sounds
{
    private const int Rate = 44100;
    private static readonly Dictionary<string, byte[]> Cache = new();
    private static SoundPlayer? _player;

    public static void Play(string kind)
    {
        try
        {
            if (!Cache.TryGetValue(kind, out var wav))
            {
                wav = kind switch
                {
                    "saved" => Build((1318.5, 0.00, 0.55, 0.50), (1975.5, 0.075, 0.70, 0.42)),   // E6 then B6
                    "recording" => Build((880.0, 0.00, 0.28, 0.40), (1318.5, 0.09, 0.36, 0.40)),  // A5 -> E6
                    "stopped" => Build((1318.5, 0.00, 0.28, 0.36), (880.0, 0.09, 0.40, 0.40)),    // E6 -> A5
                    "shot" => Build((2637.0, 0.00, 0.09, 0.30), (1760.0, 0.012, 0.12, 0.22)),
                    _ => Array.Empty<byte>(),
                };
                Cache[kind] = wav;
            }
            if (wav.Length == 0) return;
            _player?.Dispose();
            _player = new SoundPlayer(new MemoryStream(wav, false));
            _player.Play();
        }
        catch (Exception ex) { Log.Warn("sound: " + ex.Message); }
    }

    /// <summary>Each note: frequency (Hz), start (s), length (s), level (0..1). Sine with a soft 2nd harmonic and an exponential tail.</summary>
    private static byte[] Build(params (double f, double at, double len, double lvl)[] notes)
    {
        double total = 0;
        foreach (var n in notes) total = Math.Max(total, n.at + n.len);
        int frames = (int)(total * Rate) + Rate / 50;
        var buf = new double[frames];
        foreach (var (f, at, len, lvl) in notes)
        {
            int start = (int)(at * Rate), count = (int)(len * Rate);
            double attack = 0.004 * Rate, tau = len / 4.2;
            for (int i = 0; i < count && start + i < frames; i++)
            {
                double t = i / (double)Rate;
                double env = Math.Min(1, i / attack) * Math.Exp(-t / tau);
                double v = Math.Sin(2 * Math.PI * f * t) + 0.18 * Math.Sin(4 * Math.PI * f * t) + 0.05 * Math.Sin(6 * Math.PI * f * t);
                buf[start + i] += v * env * lvl;
            }
        }
        double peak = 0;
        foreach (var v in buf) peak = Math.Max(peak, Math.Abs(v));
        double norm = peak > 0.9 ? 0.9 / peak : 1;

        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        int data = frames * 2;
        w.Write("RIFF"u8.ToArray()); w.Write(36 + data); w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8.ToArray()); w.Write(data);
        foreach (var v in buf) w.Write((short)Math.Round(Math.Clamp(v * norm, -1, 1) * 32767 * 0.8));
        w.Flush();
        return ms.ToArray();
    }
}
