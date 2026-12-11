using System;
using System.Linq;
using SanCorder.Core;

namespace SanCorder.Media;

/// <summary>
/// Per-track processing: gate -> leveler -> compressor(+makeup) -> volume x range gain -> limiter.
/// The chain can be switched off (Fx = false); volume and range gains still apply.
/// ui/js/dsp-worklet.js is a line-for-line port so what you hear in the editor is what gets exported.
/// </summary>
public sealed class TrackDsp
{
    private const double Sr = 48000;
    private FilterParams? _f = new();
    private double _vol = 1; private bool _mute;
    private GainSegment[] _segs = Array.Empty<GainSegment>();
    private double _segGain = 1; private bool _segInit;

    // gate
    private double _gEnv, _gGain = 1; private int _gHold;
    // leveler
    private double _lMs, _lGainDb;
    // compressor
    private double _cEnv;
    // limiter
    private double _limGain = 1;

    public TrackDsp(TrackMix mix, string kind) => Configure(mix, kind);

    public void Configure(TrackMix mix, string kind)
    {
        // Auto or not, the track's own filter values apply: "Auto" means they were worked out from this clip's sound
        _f = !mix.Fx ? null : (mix.Filters ?? FilterParams.AutoFor(kind));
        _vol = mix.Volume;
        _mute = mix.Muted;
        _segs = (mix.Segments ?? new()).Where(s => s.End > s.Start).OrderBy(s => s.Start).ToArray();
    }

    private static double Db2Lin(double db) => Math.Pow(10, db / 20);
    private static double Coef(double ms) => Math.Exp(-1.0 / (Math.Max(0.05, ms) * 0.001 * Sr));

    public static double SegmentGain(GainSegment[] segs, double t)
    {
        foreach (var s in segs) if (t >= s.Start && t < s.End) return s.Gain;
        return 1;
    }

    /// <summary>Processes interleaved stereo in place. <paramref name="t0"/> is the clip time of the first frame.</summary>
    public void Process(float[] buf, int frames, double t0)
    {
        if (_mute) { Array.Clear(buf, 0, frames * 2); return; }
        var f = _f ?? Off;
        bool fx = _f != null;
        double gThr = Db2Lin(f.GateThreshold), gAtk = Coef(1), gRel = Coef(60), gOpen = Coef(2), gClose = Coef(90);
        int holdN = (int)(0.12 * Sr);
        double lCoef = Coef(400), lUp = Coef(2500), lDown = Coef(500);
        double cAtk = Coef(f.Attack), cRel = Coef(f.Release), thr = f.Threshold, ratio = Math.Max(1, f.Ratio), knee = 6, makeup = Db2Lin(f.Makeup);
        double ceil = Db2Lin(f.Ceiling), limRel = Coef(80);
        double segCoef = Coef(12);
        if (!_segInit) { _segGain = SegmentGain(_segs, t0); _segInit = true; }

        for (int i = 0; i < frames; i++)
        {
            double l = buf[i * 2], r = buf[i * 2 + 1];
            double a = Math.Max(Math.Abs(l), Math.Abs(r));

            if (fx && f.Gate)
            {
                _gEnv = a > _gEnv ? gAtk * _gEnv + (1 - gAtk) * a : gRel * _gEnv + (1 - gRel) * a;
                if (_gEnv > gThr) _gHold = holdN; else if (_gHold > 0) _gHold--;
                double target = _gHold > 0 ? 1 : 0.02;
                _gGain = target > _gGain ? gOpen * _gGain + (1 - gOpen) * target : gClose * _gGain + (1 - gClose) * target;
                l *= _gGain; r *= _gGain;
            }

            if (fx && f.Leveler)
            {
                double p = (l * l + r * r) * 0.5;
                _lMs = lCoef * _lMs + (1 - lCoef) * p;
                double lev = 10 * Math.Log10(_lMs + 1e-12);
                if (lev > -50)
                {
                    double want = Math.Clamp(f.LevelerTarget - lev, -12, 12);
                    double k = want < _lGainDb ? lDown : lUp;
                    _lGainDb = k * _lGainDb + (1 - k) * want;
                }
                double g = Db2Lin(_lGainDb);
                l *= g; r *= g;
            }

            if (fx && f.Comp)
            {
                double x = Math.Max(Math.Abs(l), Math.Abs(r));
                _cEnv = x > _cEnv ? cAtk * _cEnv + (1 - cAtk) * x : cRel * _cEnv + (1 - cRel) * x;
                double xDb = 20 * Math.Log10(_cEnv + 1e-9);
                double over = xDb - thr, yDb;
                if (2 * over < -knee) yDb = xDb;
                else if (2 * Math.Abs(over) <= knee) yDb = xDb + (1 / ratio - 1) * (over + knee / 2) * (over + knee / 2) / (2 * knee);
                else yDb = thr + over / ratio;
                double g = Db2Lin(yDb - xDb) * makeup;
                l *= g; r *= g;
            }

            double segWant = _segs.Length == 0 ? 1 : SegmentGain(_segs, t0 + i / Sr);
            _segGain = segCoef * _segGain + (1 - segCoef) * segWant;
            double gv = _vol * _segGain;
            l *= gv; r *= gv;

            if (fx && f.Limiter)
            {
                double pk = Math.Max(Math.Abs(l), Math.Abs(r));
                double want = pk > ceil ? ceil / pk : 1;
                _limGain = want < _limGain ? want : limRel * _limGain + (1 - limRel) * want;
                l *= _limGain; r *= _limGain;
                if (l > ceil) l = ceil; else if (l < -ceil) l = -ceil;
                if (r > ceil) r = ceil; else if (r < -ceil) r = -ceil;
            }

            buf[i * 2] = (float)l; buf[i * 2 + 1] = (float)r;
        }
    }

    private static readonly FilterParams Off = new() { Comp = false, Limiter = false };
}

/// <summary>Final safety limiter on the sum of all tracks.</summary>
public sealed class MasterLimiter
{
    private double _g = 1;
    private readonly double _ceil = Math.Pow(10, -0.5 / 20);
    private readonly double _rel = Math.Exp(-1.0 / (0.1 * 48000));

    public void Process(float[] buf, int frames)
    {
        for (int i = 0; i < frames; i++)
        {
            double l = buf[i * 2], r = buf[i * 2 + 1];
            double pk = Math.Max(Math.Abs(l), Math.Abs(r));
            double want = pk > _ceil ? _ceil / pk : 1;
            _g = want < _g ? want : _rel * _g + (1 - _rel) * want;
            l *= _g; r *= _g;
            buf[i * 2] = (float)Math.Clamp(l, -_ceil, _ceil);
            buf[i * 2 + 1] = (float)Math.Clamp(r, -_ceil, _ceil);
        }
    }
}
