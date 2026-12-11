using System;
using System.Collections.Generic;
using System.IO;
using SanCorder.Core;

namespace SanCorder.UI;

/// <summary>Virtual https hosts that WebView2 maps onto local folders (range requests work, so video seeking is smooth).</summary>
public static class MediaHosts
{
    public const string App = "app.sancorder";
    public const string Lib = "lib.sancorder";
    public const string Cache = "cache.sancorder";

    private static readonly object Lock = new();
    private static readonly Dictionary<string, string> Folders = new(StringComparer.OrdinalIgnoreCase); // dir -> host
    public static event Action<string, string>? Added; // host, dir

    public static string LibUrl(string folder, string file) => $"https://{Lib}/{Uri.EscapeDataString(folder)}/{Uri.EscapeDataString(file)}{Stamp(Path.Combine(Paths.Library, folder, file))}";

    public static string CacheUrl(string file) => $"https://{Cache}/{Uri.EscapeDataString(file)}{Stamp(Path.Combine(Paths.Cache, file))}";

    public static string FileUrl(string path)
    {
        var dir = Path.GetDirectoryName(path)!;
        string host;
        bool added = false;
        lock (Lock)
        {
            if (!Folders.TryGetValue(dir, out host!))
            {
                host = $"f{Folders.Count + 1}.sancorder";
                Folders[dir] = host;
                added = true;
            }
        }
        if (added) Added?.Invoke(host, dir);
        return $"https://{host}/{Uri.EscapeDataString(Path.GetFileName(path))}{Stamp(path)}";
    }

    public static List<(string host, string dir)> All()
    {
        lock (Lock)
        {
            var l = new List<(string, string)>();
            foreach (var (dir, host) in Folders) l.Add((host, dir));
            return l;
        }
    }

    private static string Stamp(string path)
    {
        try { return "?v=" + File.GetLastWriteTimeUtc(path).Ticks.ToString("x"); } catch { return ""; }
    }
}
