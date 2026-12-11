using System;
using System.Collections.Generic;
using System.Linq;
using SanCorder.Core;

namespace SanCorder.Media;

/// <summary>
/// "Auto" fine-tune: reads how a track actually sounds (its waveform data, 20 ms steps) and picks gate, leveler and
/// compressor settings for it, instead of one fixed preset for every microphone and every game.
/// </summary>
public static class AutoTune
{
    private static double Db(float v) => 20 * Math.Log10(Math.Max(v, 1e-4f));

    private static double Pct(List<double> sorted, double p)
    {
        if (sorted.Count == 0) return -100;
        double i = Math.Clamp(p, 0, 1) * (sorted.Count - 1);
        int a = (int)Math.Floor(i), b = Math.Min(sorted.Count - 1, a + 1);
        return sorted[a] + (sorted[b] - sorted[a]) * (i - a);
    }

    /// <summary>Settings for <paramref name="kind"/> ("mic" or an app) from the part [from, to) of the track, in seconds.</summary>
    public static FilterParams Suggest(PeakData d, string kind, double from = 0, double to = double.MaxValue)
    {
        bool mic = kind == "mic";
        var fallback = FilterParams.AutoFor(kind);
        if (d.Rate <= 0 || d.Rms.Length == 0) return fallback;
        int i0 = Math.Clamp((int)Math.Floor(from * d.Rate), 0, d.Rms.Length);
        int i1 = Math.Clamp((int)Math.Ceiling(Math.Min(to, 1e6) * d.Rate), i0, d.Rms.Length);
        if (i1 - i0 < d.Rate) { i0 = 0; i1 = d.Rms.Length; }   // under a second chosen: use the whole track

        var rms = new List<double>(i1 - i0);
        var pk = new List<double>(i1 - i0);
        for (int i = i0; i < i1; i++) { rms.Add(Db(d.Rms[i])); pk.Add(Db(i < d.Peak.Length ? d.Peak[i] : d.Rms[i])); }
        var rs = rms.OrderBy(x => x).ToList();
        double noise = Pct(rs, 0.10), loudest = Pct(rs, 0.97);
        if (loudest < -60)
        {
            // next to nothing on this track in this clip: leave it as it is rather than lift what little noise there is
            Log.Info($"autotune {kind}: quiet track (loudest {loudest:0} dBFS), left as is");
            return new FilterParams { Gate = false, Leveler = false, Comp = true, Threshold = -24, Ratio = mic ? 3 : 2,
                Attack = mic ? 5 : 15, Release = mic ? 140 : 250, Makeup = 0, Limiter = true, Ceiling = -1 };
        }

        // the "active" part: clearly above the floor (speech for a mic, the game's sound for an app)
        double activeFloor = Math.Max(noise + 10, -58);
        var act = Enumerable.Range(0, rms.Count).Where(i => rms[i] > activeFloor).ToList();
        if (act.Count < d.Rate / 2) act = Enumerable.Range(0, rms.Count).Where(i => rms[i] >= Pct(rs, 0.5)).ToList();
        var actRms = act.Select(i => rms[i]).OrderBy(x => x).ToList();
        var actPk = act.Select(i => pk[i]).OrderBy(x => x).ToList();
        double level = Pct(actRms, 0.5);                       // typical loudness while active
        double spread = Pct(actRms, 0.9) - Pct(actRms, 0.1);   // how much that loudness moves around
        double peakTyp = Pct(actPk, 0.9);                      // the loud moments
        var noisePk = pk.OrderBy(x => x).ToList();
        double floorPk = Pct(noisePk, 0.10);

        var f = new FilterParams { Limiter = true, Ceiling = -1 };
        if (mic)
        {
            double crest = Math.Clamp(peakTyp - level, 6, 20);
            f.Comp = true; f.Ratio = 3; f.Attack = 5; f.Release = 140; f.LevelerTarget = -20;
            if (level - noise < 12)
            {
                // No talking that stands out from the room in this clip (or one steady sound throughout): leave the
                // level alone. Lifting it would only make the fan, the keyboard or the hiss louder.
                f.Gate = false; f.GateThreshold = Math.Round(Math.Clamp(noise - 6, -80, -40));
                f.Leveler = false;
                f.Threshold = Math.Round(Math.Clamp(level + crest - 6, -45, -6));
                f.Makeup = 0;
            }
            else
            {
                // gate: opens a third of the way from the noise peaks up to typical speech peaks
                f.Gate = level - noise >= 15;
                f.GateThreshold = Math.Round(Math.Clamp(floorPk + 0.35 * (Pct(actPk, 0.5) - floorPk), -75, -28));
                // leveler: evens out loud and quiet talking, only in a quiet room (it would lift the noise too)
                f.Leveler = noise < -55 && level - noise >= 20 && spread > 8;
                double input = f.Leveler ? -20 : level;
                f.Threshold = Math.Round(Math.Clamp(input + crest - 9, -45, -6));
                // speech around -19 dBFS after about 3 dB of average gain reduction, never more than +12 dB, and
                // never so much that the room noise would end up above -60 dBFS
                double want = -19 - (input - 3);
                double noiseRoom = -60 - (noise + (f.Leveler ? -20 - level : 0)) + (f.Gate ? 30 : 0);
                f.Makeup = Math.Round(Math.Clamp(Math.Min(want, noiseRoom), 0, 12) * 2) / 2;
            }
        }
        else
        {
            // games and apps: no gate or leveler (they would cut quiet effects and pump the music);
            // a gentle compressor that only touches the loudest moments, then bring it to a sensible level
            f.Gate = false; f.GateThreshold = -52;
            f.Leveler = false; f.LevelerTarget = -20;
            f.Comp = true;
            f.Ratio = 2;
            f.Attack = 15;
            f.Release = 250;
            f.Threshold = Math.Round(Math.Clamp(Pct(actPk, 0.95) - 6, -40, -3));
            f.Makeup = Math.Round(Math.Clamp(-18 - (level - 1.5), 0, 9) * 2) / 2;
        }
        Log.Info($"autotune {kind}: noise {noise:0} level {level:0} spread {spread:0} peak {peakTyp:0} -> gate {(f.Gate ? f.GateThreshold : double.NaN):0} lev {f.Leveler} thr {f.Threshold:0} makeup {f.Makeup:0.#}");
        return f;
    }
}
