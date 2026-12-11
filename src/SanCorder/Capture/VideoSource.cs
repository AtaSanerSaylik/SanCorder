using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using SanCorder.Core;
using SanCorder.Media;

namespace SanCorder.Capture;

/// <summary>One ffmpeg capture process whose MPEG-TS output is kept in a <see cref="TsRing"/>.</summary>
public sealed class VideoSource : IDisposable
{
    private Process? _proc;
    private Thread? _reader;
    private volatile bool _stopping;
    private readonly Queue<string> _errors = new();

    public string Name { get; }
    public TsRing Ring { get; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int Fps { get; init; }
    public string Codec { get; init; } = "h264";
    /// <summary>
    /// Normal by default: the encoder works on the GPU's video engine and needs little CPU, so there is no reason
    /// to put its threads ahead of the game's (0.2.0 ran it above normal).
    /// </summary>
    public ProcessPriorityClass Priority { get; init; } = ProcessPriorityClass.Normal;
    public double StartedAt { get; private set; }
    public bool Running => _proc != null && !_proc.HasExited;
    public bool GotData => Ring.HasData;
    public event Action<VideoSource, bool>? Exited; // (source, unexpected)

    public VideoSource(string name, double bufferSeconds, int fps)
    {
        Name = name;
        Fps = fps;
        Ring = new TsRing(bufferSeconds, fps);
    }

    public string ErrorTail { get { lock (_errors) return string.Join("\n", _errors); } }

    public void Start(List<string> args)
    {
        Log.Info($"[{Name}] ffmpeg {string.Join(' ', args)}");
        StartedAt = Clock.Now;
        _proc = Ffmpeg.Start(args, stdin: true, stdout: true, priority: Priority, onStdErr: line =>
        {
            lock (_errors) { _errors.Enqueue(line); while (_errors.Count > 20) _errors.Dequeue(); }
            if (!line.Contains("Non-monotonic", StringComparison.Ordinal)) Log.Info($"[{Name}] {line}");
        });
        var proc = _proc;
        _reader = new Thread(() => ReadLoop(proc)) { IsBackground = true, Name = $"ts-{Name}" };
        _reader.Start();
    }

    private void ReadLoop(Process proc)
    {
        var buf = new byte[188 * 512];
        var stream = proc.StandardOutput.BaseStream;
        try
        {
            while (true)
            {
                int n = stream.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                Ring.Feed(buf.AsSpan(0, n), Clock.Now);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        catch (Exception ex) { Log.Error($"[{Name}] reader", ex); }
        try { proc.WaitForExit(3000); } catch { }
        bool unexpected = !_stopping;
        if (unexpected) Log.Warn($"[{Name}] capture ended unexpectedly. {ErrorTail}");
        Exited?.Invoke(this, unexpected);
    }

    public void Stop()
    {
        _stopping = true;
        var p = _proc;
        if (p == null) return;
        try
        {
            if (!p.HasExited)
            {
                try { p.StandardInput.Write('q'); p.StandardInput.Flush(); } catch { }
                if (!p.WaitForExit(2500)) p.Kill(true);
            }
        }
        catch { }
        _reader?.Join(3000);
    }

    public void Dispose()
    {
        Stop();
        Ring.Clear();
        _proc?.Dispose();
        _proc = null;
    }
}
