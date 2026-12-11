using System;
using System.IO;
using System.Text;
using System.Threading;

namespace SanCorder.Core;

public static class Log
{
    private static readonly object Gate = new();
    private static StreamWriter? _w;

    public static void Init()
    {
        try
        {
            var file = Path.Combine(Paths.Logs, $"sancorder-{DateTime.Now:yyyyMMdd}.log");
            _w = new StreamWriter(new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false)) { AutoFlush = true };
            // keep only the last 7 log files
            var files = Directory.GetFiles(Paths.Logs, "sancorder-*.log");
            Array.Sort(files);
            for (int i = 0; i < files.Length - 7; i++) { try { File.Delete(files[i]); } catch { } }
        }
        catch { }
    }

    public static void Info(string msg) => Write("INF", msg);
    public static void Warn(string msg) => Write("WRN", msg);
    public static void Error(string msg, Exception? ex = null) => Write("ERR", ex == null ? msg : $"{msg}: {ex}");

    private static void Write(string level, string msg)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} [{level}] [{Thread.CurrentThread.ManagedThreadId}] {msg}";
        System.Diagnostics.Debug.WriteLine(line);
        lock (Gate)
        {
            try { _w?.WriteLine(line); } catch { }
        }
    }
}
