using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace SanCorder.Capture;

/// <summary>Fixed-size byte blocks reused across chunks so the replay buffer never churns the large-object heap.</summary>
public static class BlockPool
{
    public const int BlockSize = 256 * 1024;
    private static readonly ConcurrentBag<byte[]> Free = new();
    private static long _allocated;
    public static long AllocatedBytes => Interlocked.Read(ref _allocated) * BlockSize;
    public static long FreeBytes => (long)Free.Count * BlockSize;

    public static byte[] Rent()
    {
        if (Free.TryTake(out var b)) return b;
        Interlocked.Increment(ref _allocated);
        return new byte[BlockSize];
    }

    public static void Return(byte[] b) => Free.Add(b);

    /// <summary>Drop pooled blocks beyond what's needed (after a session ends).</summary>
    public static void Trim(long keepBytes)
    {
        while (FreeBytes > keepBytes && Free.TryTake(out _)) Interlocked.Decrement(ref _allocated);
    }
}

/// <summary>A run of MPEG-TS packets that starts at a video keyframe (a GOP).</summary>
public sealed class Chunk
{
    private readonly List<byte[]> _blocks = new();
    private int _pins;
    private bool _evicted;
    public long Length { get; private set; }
    public long Pts { get; init; }            // 90 kHz, unwrapped
    public long EndPts { get; set; }          // pts of last frame seen (+1 frame when finished)
    public bool Finished { get; set; }

    public void Append(ReadOnlySpan<byte> data)
    {
        while (data.Length > 0)
        {
            int inBlock = (int)(Length % BlockPool.BlockSize);
            if (inBlock == 0 && Length / BlockPool.BlockSize >= _blocks.Count) _blocks.Add(BlockPool.Rent());
            var block = _blocks[(int)(Length / BlockPool.BlockSize)];
            int n = Math.Min(data.Length, BlockPool.BlockSize - inBlock);
            data[..n].CopyTo(block.AsSpan(inBlock, n));
            Length += n;
            data = data[n..];
        }
    }

    /// <summary>Writes the first <paramref name="length"/> bytes (snapshot-safe for the growing chunk when called under the ring lock).</summary>
    public void WriteTo(Stream s, long length)
    {
        long left = length; int i = 0;
        while (left > 0)
        {
            int n = (int)Math.Min(left, BlockPool.BlockSize);
            s.Write(_blocks[i++], 0, n);
            left -= n;
        }
    }

    public void CopyTo(byte[] dest, long length)
    {
        long off = 0; int i = 0;
        while (off < length)
        {
            int n = (int)Math.Min(length - off, BlockPool.BlockSize);
            Buffer.BlockCopy(_blocks[i++], 0, dest, (int)off, n);
            off += n;
        }
    }

    public void Pin() => Interlocked.Increment(ref _pins);

    public void Unpin()
    {
        if (Interlocked.Decrement(ref _pins) == 0 && Volatile.Read(ref _evicted)) Release();
    }

    internal void Evict()
    {
        Volatile.Write(ref _evicted, true);
        if (Volatile.Read(ref _pins) == 0) Release();
    }

    private void Release()
    {
        lock (_blocks)
        {
            foreach (var b in _blocks) BlockPool.Return(b);
            _blocks.Clear();
        }
    }
}

/// <summary>A frozen copy of part of the ring, safe to write out while capture keeps running.</summary>
public sealed class RingSnapshot : IDisposable
{
    public byte[] Header = Array.Empty<byte>();
    public List<Chunk> Chunks = new();
    public byte[]? Tail;              // bytes of the still-growing chunk
    public double WallStart;          // engine time of the first frame
    public double WallEnd;
    public long FirstPts;
    public double Duration => WallEnd - WallStart;

    public void WriteTs(string path)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20);
        fs.Write(Header);
        foreach (var c in Chunks) c.WriteTo(fs, c.Length);
        if (Tail != null) fs.Write(Tail);
    }

    public void Dispose()
    {
        foreach (var c in Chunks) c.Unpin();
        Chunks.Clear();
    }
}

/// <summary>
/// Parses the MPEG-TS byte stream that ffmpeg writes to stdout, splits it at video keyframes and keeps the
/// most recent N seconds in memory. Maps stream PTS to the engine clock (QPC seconds) so audio can be aligned.
/// </summary>
public sealed class TsRing
{
    private readonly object _lock = new();
    private readonly LinkedList<Chunk> _chunks = new();
    private Chunk? _current;
    private readonly byte[] _partial = new byte[188];
    private int _partialLen;
    private byte[]? _pat, _pmt;
    private int _pmtPid = -1, _videoPid = -1;
    private long _lastPts = -1, _ptsWrap;
    private double _minOffset = double.MaxValue;   // min(arrival - pts) ~ capture clock origin
    private long _bytes;
    private double _fps = 60;

    public double MaxSeconds { get; set; }
    /// <summary>Subtracted from the PTS->clock mapping to account for encoder latency.</summary>
    public double LatencyCompensation { get; set; } = 0.012;
    public event Action<Chunk>? ChunkFinished;

    public TsRing(double maxSeconds, double fps)
    {
        MaxSeconds = maxSeconds;
        _fps = fps > 0 ? fps : 60;
    }

    public long Bytes { get { lock (_lock) return _bytes + (_current?.Length ?? 0); } }

    public bool HasData { get { lock (_lock) return _chunks.Count > 0 || _current != null; } }

    public double BufferedSeconds
    {
        get
        {
            lock (_lock)
            {
                var first = _chunks.First?.Value ?? _current;
                var lastEnd = _current?.EndPts ?? _chunks.Last?.Value.EndPts;
                if (first == null || lastEnd == null) return 0;
                return Math.Max(0, (lastEnd.Value - first.Pts) / 90000.0);
            }
        }
    }

    public double PtsToWall(long pts) => pts / 90000.0 + _minOffset - LatencyCompensation;

    /// <summary>Feed raw stdout bytes. Called from the reader thread only.</summary>
    public void Feed(ReadOnlySpan<byte> data, double arrival)
    {
        if (_partialLen > 0)
        {
            int need = 188 - _partialLen;
            if (data.Length < need)
            {
                data.CopyTo(_partial.AsSpan(_partialLen));
                _partialLen += data.Length;
                return;
            }
            data[..need].CopyTo(_partial.AsSpan(_partialLen));
            data = data[need..];
            _partialLen = 0;
            HandlePacket(_partial, arrival);
        }
        while (data.Length >= 188)
        {
            if (data[0] != 0x47)
            {
                int idx = data.IndexOf((byte)0x47);
                if (idx < 0) return;
                data = data[idx..];
                continue;
            }
            HandlePacket(data[..188], arrival);
            data = data[188..];
        }
        if (data.Length > 0)
        {
            data.CopyTo(_partial);
            _partialLen = data.Length;
        }
    }

    private void HandlePacket(ReadOnlySpan<byte> p, double arrival)
    {
        bool pusi = (p[1] & 0x40) != 0;
        int pid = ((p[1] & 0x1F) << 8) | p[2];
        int afc = (p[3] >> 4) & 3;
        int payload = 4;
        bool rai = false;
        if ((afc & 2) != 0)
        {
            int alen = p[4];
            if (alen > 0) rai = (p[5] & 0x40) != 0;
            payload = 5 + alen;
        }
        if (payload >= 188) { AppendToCurrent(p); return; }

        if (pid == 0 && _pat == null && pusi)
        {
            var sec = p[(payload + 1 + p[payload])..];
            if (sec.Length > 12) _pmtPid = ((sec[10] & 0x1F) << 8) | sec[11];
            _pat = p.ToArray();
        }
        else if (pid == _pmtPid && _pmt == null && pusi)
        {
            var sec = p[(payload + 1 + p[payload])..];
            if (sec.Length > 16)
            {
                int pil = ((sec[10] & 0x0F) << 8) | sec[11];
                var es = sec[(12 + pil)..];
                if (es.Length >= 3) _videoPid = ((es[1] & 0x1F) << 8) | es[2];
            }
            _pmt = p.ToArray();
        }
        else if (pid == _videoPid && pusi)
        {
            long pts = ReadPts(p[payload..]);
            if (pts >= 0)
            {
                if (_lastPts >= 0 && pts + _ptsWrap < _lastPts - (1L << 32)) _ptsWrap += 1L << 33;
                pts += _ptsWrap;
                _lastPts = pts;
                double off = arrival - pts / 90000.0;
                if (off < _minOffset) _minOffset = off;

                if (rai) StartChunk(pts);
                else if (_current != null) lock (_lock) _current.EndPts = pts;
            }
        }
        AppendToCurrent(p);
    }

    private void AppendToCurrent(ReadOnlySpan<byte> p)
    {
        var c = _current;
        if (c == null) return; // drop until the first keyframe
        lock (_lock) c.Append(p);
    }

    private void StartChunk(long pts)
    {
        Chunk? finished = null;
        lock (_lock)
        {
            if (_current != null)
            {
                _current.EndPts = pts;
                _current.Finished = true;
                _chunks.AddLast(_current);
                _bytes += _current.Length;
                finished = _current;
            }
            _current = new Chunk { Pts = pts, EndPts = pts + (long)(90000 / _fps) };
            // evict beyond the window (keep at least one finished chunk)
            while (_chunks.Count > 1 && (pts - _chunks.First!.Value.Pts) / 90000.0 > MaxSeconds + 1.0)
            {
                var old = _chunks.First!.Value;
                _chunks.RemoveFirst();
                _bytes -= old.Length;
                old.Evict();
            }
        }
        if (finished != null) ChunkFinished?.Invoke(finished);
    }

    private static long ReadPts(ReadOnlySpan<byte> pes)
    {
        if (pes.Length < 14 || pes[0] != 0 || pes[1] != 0 || pes[2] != 1) return -1;
        if ((pes[7] & 0x80) == 0) return -1;
        var b = pes.Slice(9, 5);
        return ((long)((b[0] >> 1) & 7) << 30) | ((long)b[1] << 22) | ((long)(b[2] >> 1) << 15) | ((long)b[3] << 7) | (long)(b[4] >> 1);
    }

    public byte[] Header
    {
        get
        {
            if (_pat == null || _pmt == null) return Array.Empty<byte>();
            var h = new byte[376];
            _pat.CopyTo(h, 0); _pmt.CopyTo(h, 188);
            return h;
        }
    }

    /// <summary>Everything from the keyframe at/just before <paramref name="fromWall"/> up to now (including the growing chunk).</summary>
    public RingSnapshot? Snapshot(double fromWall, bool includeTail = true)
    {
        lock (_lock)
        {
            var all = new List<Chunk>(_chunks);
            if (all.Count == 0 && _current == null) return null;
            var snap = new RingSnapshot { Header = Header };
            int start = 0;
            for (int i = 0; i < all.Count; i++)
                if (PtsToWall(all[i].Pts) <= fromWall) start = i;
            for (int i = start; i < all.Count; i++) { all[i].Pin(); snap.Chunks.Add(all[i]); }
            Chunk? first = snap.Chunks.Count > 0 ? snap.Chunks[0] : null;
            long endPts;
            if (includeTail && _current != null && _current.Length > 0)
            {
                if (first == null || PtsToWall(_current.Pts) <= fromWall) { foreach (var c in snap.Chunks) c.Unpin(); snap.Chunks.Clear(); first = null; }
                var tail = new byte[_current.Length];
                _current.CopyTo(tail, tail.Length);
                snap.Tail = tail;
                first ??= _current;
                endPts = _current.EndPts;
            }
            else
            {
                if (first == null) return null;
                endPts = snap.Chunks[^1].EndPts;
            }
            snap.FirstPts = first.Pts;
            snap.WallStart = PtsToWall(first.Pts);
            snap.WallEnd = PtsToWall(endPts);
            return snap;
        }
    }

    /// <summary>Finished chunks with PTS greater than <paramref name="afterPts"/>, plus the growing tail.</summary>
    public RingSnapshot SnapshotAfter(long afterPts)
    {
        lock (_lock)
        {
            var snap = new RingSnapshot { Header = Header };
            foreach (var c in _chunks)
                if (c.Pts > afterPts) { c.Pin(); snap.Chunks.Add(c); }
            long endPts = snap.Chunks.Count > 0 ? snap.Chunks[^1].EndPts : afterPts;
            if (_current != null && _current.Pts > afterPts && _current.Length > 0)
            {
                var tail = new byte[_current.Length];
                _current.CopyTo(tail, tail.Length);
                snap.Tail = tail;
                endPts = _current.EndPts;
            }
            snap.FirstPts = snap.Chunks.Count > 0 ? snap.Chunks[0].Pts : _current?.Pts ?? afterPts;
            snap.WallStart = PtsToWall(snap.FirstPts);
            snap.WallEnd = PtsToWall(endPts);
            return snap;
        }
    }

    /// <summary>The chunk currently being written (for recordings that start mid-GOP).</summary>
    public Chunk? CurrentChunk { get { lock (_lock) return _current; } }

    public void Clear()
    {
        lock (_lock)
        {
            foreach (var c in _chunks) c.Evict();
            _chunks.Clear();
            _current?.Evict();
            _current = null;
            _bytes = 0;
        }
    }
}
