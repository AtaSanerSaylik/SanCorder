using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using SanCorder.Capture.Audio;
using SanCorder.Core;

namespace SanCorder.Capture;

/// <summary>
/// Manual recording: streams finished GOPs and audio to disk inside the draft folder while capture keeps running,
/// so long recordings never have to fit in memory.
/// </summary>
public sealed class RecordingWriter : IDisposable
{
    private sealed class AudioOut
    {
        public string RingId = "";
        public string Kind = "";
        public string Name = "";
        public string? Exe;
        public AudioRing Ring = null!;
        public FileStream Fs = null!;
        public long Next;
        public long Start;
        public string File = "";
        public bool Signal;
    }

    private readonly VideoSource _screen;
    private readonly VideoSource? _cam;
    private readonly AudioEngine _audio;
    private readonly BlockingCollection<(bool cam, Chunk chunk)> _queue = new();
    private readonly Dictionary<string, AudioOut> _outs = new();
    private readonly Thread _videoThread;
    private readonly Timer _audioTimer;
    private readonly object _audioLock = new();
    private FileStream _ts = null!;
    private FileStream? _camTs;
    private long _lastPts = -1, _lastCamPts = -1;
    private bool _stopped;

    public string Dir { get; }
    public DateTime StartedAt { get; } = DateTime.Now;
    public double WallStart { get; private set; } = double.NaN;
    public double CamWallStart { get; private set; } = double.NaN;
    public double Elapsed => double.IsNaN(WallStart) ? 0 : Clock.Now - WallStart;

    public RecordingWriter(string dir, VideoSource screen, VideoSource? cam, AudioEngine audio)
    {
        Dir = dir;
        _screen = screen; _cam = cam; _audio = audio;
        // never reach back further than the GOP that is being written right now
        _lastPts = (screen.Ring.CurrentChunk?.Pts ?? long.MinValue / 2) - 1;
        _lastCamPts = (cam?.Ring.CurrentChunk?.Pts ?? long.MinValue / 2) - 1;
        Directory.CreateDirectory(dir);
        _ts = new FileStream(Path.Combine(dir, "src.ts"), FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20);
        _ts.Write(screen.Ring.Header);
        if (cam != null)
        {
            _camTs = new FileStream(Path.Combine(dir, "cam.ts"), FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 18);
            _camTs.Write(cam.Ring.Header);
            cam.Ring.ChunkFinished += OnCamChunk;
        }
        screen.Ring.ChunkFinished += OnChunk;
        _videoThread = new Thread(VideoLoop) { IsBackground = true, Name = "rec-video" };
        _videoThread.Start();
        _audioTimer = new Timer(_ => PumpAudio(Clock.Now - 0.4), null, 500, 500);
    }

    private void OnChunk(Chunk c) { c.Pin(); _queue.Add((false, c)); }
    private void OnCamChunk(Chunk c) { c.Pin(); _queue.Add((true, c)); }

    private void VideoLoop()
    {
        foreach (var (cam, c) in _queue.GetConsumingEnumerable())
        {
            try
            {
                if (!cam)
                {
                    if (double.IsNaN(WallStart)) { WallStart = _screen.Ring.PtsToWall(c.Pts); StartAudio(); }
                    c.WriteTo(_ts, c.Length);
                    _lastPts = c.Pts;
                }
                else if (_camTs != null)
                {
                    if (!double.IsNaN(WallStart))
                    {
                        if (double.IsNaN(CamWallStart)) CamWallStart = _cam!.Ring.PtsToWall(c.Pts);
                        c.WriteTo(_camTs, c.Length);
                    }
                    _lastCamPts = c.Pts;
                }
            }
            catch (Exception ex) { Log.Error("recording write", ex); }
            finally { c.Unpin(); }
        }
    }

    private void StartAudio()
    {
        lock (_audioLock)
        {
            foreach (var r in _audio.RingsSnapshot()) EnsureOut(r.id, r.kind, r.name, r.exe, r.ring);
        }
    }

    private void EnsureOut(string id, string kind, string name, string? exe, AudioRing ring)
    {
        if (_outs.ContainsKey(id) || double.IsNaN(WallStart)) return;
        var file = Path.Combine(Dir, $"rec_{_outs.Count}.wav");
        var fs = new FileStream(file, FileMode.Create, FileAccess.ReadWrite, FileShare.Read, 1 << 18);
        WavWriter.WriteHeader(fs, 0);
        long start = ring.FrameAt(WallStart);
        _outs[id] = new AudioOut { RingId = id, Kind = kind, Name = name, Exe = exe, Ring = ring, Fs = fs, Start = start, Next = start, File = file };
    }

    private readonly short[] _buf = new short[AudioRing.Rate * 2];
    private readonly byte[] _bytes = new byte[AudioRing.Rate * 4];

    private void PumpAudio(double until)
    {
        if (double.IsNaN(WallStart)) return;
        lock (_audioLock)
        {
            if (_stopped && until < 0) return;
            foreach (var r in _audio.RingsSnapshot()) EnsureOut(r.id, r.kind, r.name, r.exe, r.ring);
            foreach (var o in _outs.Values)
            {
                long target = o.Ring.FrameAt(until);
                if (!o.Signal && o.Ring.HadSignalSince(o.Start)) o.Signal = true;
                while (o.Next < target)
                {
                    int n = (int)Math.Min(AudioRing.Rate, target - o.Next);
                    o.Ring.Read(o.Next, n, _buf);
                    Buffer.BlockCopy(_buf, 0, _bytes, 0, n * 4);
                    o.Fs.Write(_bytes, 0, n * 4);
                    o.Next += n;
                }
            }
        }
    }

    public sealed class Result
    {
        public string Dir = "";
        public string Ts = "";
        public string? CamTs;
        public double Duration;
        public double CamOffset;
        public List<AudioSlice> Audio = new();
        public DateTime StartedAt;
    }

    /// <summary>Stops writing; the caller turns the result into a clip with <see cref="ClipBuilder.FinalizeAsync"/>.</summary>
    public Result Stop()
    {
        _screen.Ring.ChunkFinished -= OnChunk;
        if (_cam != null) _cam.Ring.ChunkFinished -= OnCamChunk;
        _queue.CompleteAdding();
        _videoThread.Join(10000);

        // remaining frames that never closed a GOP
        double wallEnd;
        using (var tail = _screen.Ring.SnapshotAfter(_lastPts))
        {
            if (double.IsNaN(WallStart)) WallStart = tail.WallStart;
            foreach (var c in tail.Chunks) c.WriteTo(_ts, c.Length);
            if (tail.Tail != null) _ts.Write(tail.Tail);
            wallEnd = tail.Chunks.Count > 0 || tail.Tail != null ? tail.WallEnd : Clock.Now;
        }
        if (_cam != null && _camTs != null)
        {
            using var ct = _cam.Ring.SnapshotAfter(_lastCamPts);
            if (double.IsNaN(CamWallStart) && (ct.Chunks.Count > 0 || ct.Tail != null)) CamWallStart = ct.WallStart;
            foreach (var c in ct.Chunks) c.WriteTo(_camTs, c.Length);
            if (ct.Tail != null) _camTs.Write(ct.Tail);
        }
        _ts.Dispose();
        _camTs?.Dispose();

        _audioTimer.Dispose();
        // let late audio packets land, then flush to the exact end
        Thread.Sleep(350);
        PumpAudio(wallEnd);
        var res = new Result { Dir = Dir, Ts = Path.Combine(Dir, "src.ts"), Duration = Math.Max(0, wallEnd - WallStart), StartedAt = StartedAt };
        lock (_audioLock)
        {
            _stopped = true;
            int idx = 0;
            foreach (var o in _outs.Values.OrderBy(o => o.Kind == "mic" ? 0 : 1))
            {
                WavWriter.Patch(o.Fs, o.Next - o.Start);
                o.Fs.Dispose();
                if (o.Kind == "app" && !o.Signal) { try { File.Delete(o.File); } catch { } continue; }
                var final = Path.Combine(Dir, $"a{idx}.wav");
                File.Move(o.File, final, true);
                res.Audio.Add(new AudioSlice { Id = $"a{idx}", Kind = o.Kind, Name = o.Name, Exe = o.Exe, Wav = final });
                idx++;
            }
            _outs.Clear();
        }
        if (_cam != null && !double.IsNaN(CamWallStart) && File.Exists(Path.Combine(Dir, "cam.ts")))
        {
            res.CamTs = Path.Combine(Dir, "cam.ts");
            res.CamOffset = CamWallStart - WallStart;
        }
        return res;
    }

    public void Dispose()
    {
        try { _audioTimer.Dispose(); } catch { }
        try { _ts.Dispose(); _camTs?.Dispose(); } catch { }
        lock (_audioLock) { foreach (var o in _outs.Values) o.Fs.Dispose(); _outs.Clear(); }
    }
}
