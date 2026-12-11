using System;
using System.IO;

namespace SanCorder.Core;

public static class Paths
{
    public static readonly string AppDir = AppContext.BaseDirectory;
    public static readonly string Roaming = Ensure(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SanCorder"));
    public static readonly string Local = Ensure(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SanCorder"));
    public static readonly string Library = Ensure(Path.Combine(Local, "Library"));
    public static readonly string Temp = Ensure(Path.Combine(Local, "Temp"));
    public static readonly string Cache = Ensure(Path.Combine(Local, "Cache"));
    public static readonly string Logs = Ensure(Path.Combine(Local, "Logs"));
    public static readonly string WebViewData = Ensure(Path.Combine(Local, "WebView2"));
    public static readonly string SettingsFile = Path.Combine(Roaming, "settings.json");
    public static readonly string LibraryIndex = Path.Combine(Local, "library.json");
    public static readonly string UiDir = Path.Combine(AppDir, "ui");

    public static string DefaultVideoFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "SanCorder");

    public static string DefaultScreenshotFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "SanCorder");

    private static string? _ffmpeg;
    public static string FFmpeg => _ffmpeg ??= FindTool("ffmpeg.exe");

    private static string FindTool(string exe)
    {
        var candidates = new[]
        {
            Path.Combine(AppDir, exe),
            Path.Combine(AppDir, "ffmpeg", exe),
        };
        foreach (var c in candidates) if (File.Exists(c)) return c;
        // development fallback: walk up to repo root and look in _deps
        var dir = new DirectoryInfo(AppDir);
        for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
        {
            var deps = Path.Combine(dir.FullName, "_deps", "ffmpeg");
            if (Directory.Exists(deps))
            {
                foreach (var f in Directory.GetFiles(deps, exe, SearchOption.AllDirectories)) return f;
            }
        }
        return exe; // PATH
    }

    public static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string UniqueFile(string folder, string baseName, string ext)
    {
        Directory.CreateDirectory(folder);
        var p = Path.Combine(folder, baseName + ext);
        int n = 2;
        while (File.Exists(p)) p = Path.Combine(folder, $"{baseName}_{n++}{ext}");
        return p;
    }

    public static string SafeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = name.Trim().TrimEnd('.', ' ');
        // nothing left, only dots, or a reserved device name (CON, NUL, COM1...): not usable as a file name
        var stem = name.Split('.')[0].ToUpperInvariant();
        if (name.Length == 0 || stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3])))
            name = "_" + name;
        return name.Length > 120 ? name[..120] : name;
    }
}
