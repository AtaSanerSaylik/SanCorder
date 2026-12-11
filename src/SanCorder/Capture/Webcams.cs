using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using SanCorder.Core;

namespace SanCorder.Capture;

public static class Webcams
{
    private static List<string>? _cache;
    private static DateTime _cacheAt;

    public static async Task<List<string>> ListAsync()
    {
        if (_cache != null && (DateTime.Now - _cacheAt).TotalSeconds < 20) return _cache;
        var list = new List<string>();
        try
        {
            var psi = new ProcessStartInfo(Paths.FFmpeg)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var a in new[] { "-hide_banner", "-list_devices", "true", "-f", "dshow", "-i", "dummy" }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var err = await p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            foreach (Match m in Regex.Matches(err, "\"([^\"]+)\" \\(video\\)"))
            {
                var name = m.Groups[1].Value;
                if (!list.Contains(name)) list.Add(name);
            }
        }
        catch (Exception ex) { Log.Warn("webcam list: " + ex.Message); }
        _cache = list; _cacheAt = DateTime.Now;
        return list;
    }
}
