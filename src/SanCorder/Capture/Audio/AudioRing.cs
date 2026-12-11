using System;
using System.IO;

namespace SanCorder.Capture.Audio;

/// <summary>
/// 48 kHz stereo 16-bit ring indexed by absolute frame number on the shared engine clock.
/// Packets are placed by their QPC timestamp, so tracks stay aligned with video and with each other;
/// gaps (apps that stay silent deliver no packets) read back as silence.
/// </summary>
public sealed class AudioRing
{
    public const int Rate = 48000;
    private readonly short[] _buf;
    private readonly long _cap;
    private readonly object _lock = new();
    private long _head = -1;          // next absolute frame to write
    private long _firstWritten = -1;
    private float _peak; private double _peakAt;
    private long _nonSilentUntil = -1; // last frame index that carried signal

    public double Epoch { get; }

    public AudioRing(double epoch, double seconds)
    {
        Epoch = epoch;
        _cap = (long)(seconds * Rate);
        _buf = new short[_cap * 2];
    }

    public long FrameAt(double t) => (long)Math.Round((t - Epoch) * Rate);
    public double TimeAt(long frame) => Epoch + frame / (double)Rate;
    public long Head { get { lock (_lock) return _head; } }
    public long MemoryBytes => _buf.Length * 2L;

    /// <summary>Peak of the last ~150 ms (linear 0..1) for level meters.</summary>
    public float Level => Clock.Now - _peakAt < 0.15 ? _peak : 0f;

    public void Write(double t, ReadOnlySpan<float> stereo, int frames, bool silent)
    {
        long pos = FrameAt(t);
        lock (_lock)
        {
            if (_head < 0) { _head = pos; _firstWritten = pos; }
            long drift = pos - _head;
            const long tolerance = Rate * 30 / 1000;
            if (Math.Abs(drift) <= tolerance) pos = _head;
            else if (drift > 0)
            {
                // gap: fill with silence (bounded by ring size)
                long from = Math.Max(_head, pos - _cap);
                for (long f = from; f < pos; f++) { long i = (f % _cap) * 2; _buf[i] = 0; _buf[i + 1] = 0; }
            }
            else
            {
                long skip = _head - pos;
                if (skip >= frames) return;
                stereo = stereo[(int)(skip * 2)..];
                frames -= (int)skip;
                pos = _head;
            }

            float peak = 0;
            for (int n = 0; n < frames; n++)
            {
                long i = ((pos + n) % _cap) * 2;
                if (silent) { _buf[i] = 0; _buf[i + 1] = 0; continue; }
                float l = stereo[n * 2], r = stereo[n * 2 + 1];
                float al = Math.Abs(l), ar = Math.Abs(r);
                if (al > peak) peak = al;
                if (ar > peak) peak = ar;
                _buf[i] = ToShort(l); _buf[i + 1] = ToShort(r);
            }
            _head = pos + frames;
            if (peak > 0.0015f) _nonSilentUntil = _head;
            double now = Clock.Now;
            if (now - _peakAt > 0.12 || peak > _peak) { _peak = peak; _peakAt = now; }
        }
    }

    private static short ToShort(float v)
    {
        v *= 32767f;
        if (v > 32767f) return 32767;
        if (v < -32768f) return -32768;
        return (short)v;
    }

    /// <summary>Copies frames [start, start+count) into dest (interleaved). Missing data is silence.</summary>
    public void Read(long start, int count, Span<short> dest)
    {
        lock (_lock)
        {
            long oldest = Math.Max(_firstWritten, _head - _cap);
            for (int n = 0; n < count; n++)
            {
                long f = start + n;
                if (_head < 0 || f < oldest || f >= _head) { dest[n * 2] = 0; dest[n * 2 + 1] = 0; continue; }
                long i = (f % _cap) * 2;
                dest[n * 2] = _buf[i]; dest[n * 2 + 1] = _buf[i + 1];
            }
        }
    }

    /// <summary>True when the track carried any audible signal after <paramref name="sinceFrame"/>.</summary>
    public bool HadSignalSince(long sinceFrame) { lock (_lock) return _nonSilentUntil > sinceFrame; }

    public void WriteWav(string path, long start, long count)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 18);
        WavWriter.WriteHeader(fs, count);
        var block = new short[Rate * 2];
        var bytes = new byte[block.Length * 2];
        long done = 0;
        while (done < count)
        {
            int n = (int)Math.Min(Rate, count - done);
            Read(start + done, n, block);
            Buffer.BlockCopy(block, 0, bytes, 0, n * 4);
            fs.Write(bytes, 0, n * 4);
            done += n;
        }
    }
}

public static class WavWriter
{
    public static void WriteHeader(Stream s, long frames, int channels = 2, int rate = 48000, int bits = 16)
    {
        long data = frames * channels * (bits / 8);
        using var w = new BinaryWriter(s, System.Text.Encoding.ASCII, leaveOpen: true);
        w.Write("RIFF"u8.ToArray()); w.Write((uint)Math.Min(uint.MaxValue, 36 + data)); w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)1); w.Write((short)channels); w.Write(rate);
        w.Write(rate * channels * bits / 8); w.Write((short)(channels * bits / 8)); w.Write((short)bits);
        w.Write("data"u8.ToArray()); w.Write((uint)Math.Min(uint.MaxValue, data));
    }

    /// <summary>Rewrites sizes after a progressive write.</summary>
    public static void Patch(FileStream fs, long frames, int channels = 2, int bits = 16)
    {
        long data = frames * channels * (bits / 8);
        long pos = fs.Position;
        fs.Seek(4, SeekOrigin.Begin); fs.Write(BitConverter.GetBytes((uint)Math.Min(uint.MaxValue, 36 + data)));
        fs.Seek(40, SeekOrigin.Begin); fs.Write(BitConverter.GetBytes((uint)Math.Min(uint.MaxValue, data)));
        fs.Seek(pos, SeekOrigin.Begin);
    }
}
