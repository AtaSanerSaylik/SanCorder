using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

namespace SanCorder.Interop;

public sealed record WindowEntry(IntPtr Hwnd, string Title, string ClassName, uint Pid, string Exe, string? ExePath, int Width, int Height);

public sealed record MonitorEntry(int Index, IntPtr Handle, string Device, int X, int Y, int Width, int Height, int Refresh, bool Primary);

public static class WindowList
{
    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
        "ApplicationManager_ImmersiveShellWindow", "Internet Explorer_Hidden", "NotifyIconOverflowWindow",
        "XamlExplorerHostIslandWindow", "TopLevelWindowForOverflowXamlIsland", "SanCorderToast",
    };

    private static readonly HashSet<string> IgnoredExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "textinputhost.exe", "shellexperiencehost.exe", "searchhost.exe", "startmenuexperiencehost.exe", "lockapp.exe",
        "systemsettings.exe_ignored",
    };

    public static List<WindowEntry> Enumerate()
    {
        var list = new List<WindowEntry>();
        uint self = Native.GetCurrentProcessId();
        Native.EnumWindows((h, _) =>
        {
            try
            {
                if (!Native.IsWindowVisible(h)) return true;
                if (Native.GetWindow(h, Native.GW_OWNER) != IntPtr.Zero) return true;
                long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
                if ((ex & Native.WS_EX_TOOLWINDOW) != 0 && (ex & Native.WS_EX_APPWINDOW) == 0) return true;
                if (Native.IsCloaked(h)) return true;
                var title = Native.GetText(h);
                if (string.IsNullOrWhiteSpace(title)) return true;
                var cls = Native.GetClass(h);
                if (IgnoredClasses.Contains(cls)) return true;
                Native.GetWindowThreadProcessId(h, out uint pid);
                if (pid == self) return true;
                Native.GetWindowRect(h, out var r);
                bool minimized = Native.IsIconic(h);
                if (!minimized && (r.Width < 120 || r.Height < 80)) return true;
                var path = Native.GetProcessPath(pid);
                var exe = path != null ? Path.GetFileName(path) : "";
                if (IgnoredExes.Contains(exe)) return true;
                list.Add(new WindowEntry(h, title, cls, pid, exe, path, r.Width, r.Height));
            }
            catch { }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>Find the best window matching a remembered target (exe first, then class/title).</summary>
    public static WindowEntry? FindTarget(string? exe, string? cls, string? title) => Pick(Enumerate(), exe, cls, title);

    public static WindowEntry? Pick(List<WindowEntry> windows, string? exe, string? cls, string? title)
    {
        if (string.IsNullOrEmpty(exe)) return null;
        var cands = windows.Where(w => string.Equals(w.Exe, exe, StringComparison.OrdinalIgnoreCase)).ToList();
        if (cands.Count == 0) return null;
        if (cands.Count == 1) return cands[0];
        var byClass = cands.Where(w => string.Equals(w.ClassName, cls, StringComparison.Ordinal)).ToList();
        if (byClass.Count > 0) cands = byClass;
        var byTitle = cands.FirstOrDefault(w => string.Equals(w.Title, title, StringComparison.Ordinal));
        if (byTitle != null) return byTitle;
        return cands.OrderByDescending(w => (long)w.Width * w.Height).First();
    }

    public static List<MonitorEntry> Monitors()
    {
        var list = new List<MonitorEntry>();
        int idx = 0;
        Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref Native.RECT rc, IntPtr d) =>
        {
            var info = new Native.MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFOEX>() };
            Native.GetMonitorInfo(hMon, ref info);
            var dm = new Native.DEVMODE { dmSize = (short)System.Runtime.InteropServices.Marshal.SizeOf<Native.DEVMODE>() };
            int hz = 60;
            if (Native.EnumDisplaySettings(info.szDevice, Native.ENUM_CURRENT_SETTINGS, ref dm) && dm.dmDisplayFrequency > 1) hz = dm.dmDisplayFrequency;
            list.Add(new MonitorEntry(idx++, hMon, info.szDevice, info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Width, info.rcMonitor.Height, hz, (info.dwFlags & 1) != 0));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public static int RefreshRateFor(IntPtr hwnd)
    {
        var mon = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
        foreach (var m in Monitors()) if (m.Handle == mon) return m.Refresh;
        return 60;
    }

    public static int PrimaryRefresh() => Monitors().FirstOrDefault(m => m.Primary)?.Refresh ?? 60;
}

public static class IconCache
{
    private static readonly ConcurrentDictionary<string, string?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns a data: URL (PNG) of the exe's icon, or null.</summary>
    public static string? DataUrl(string? exePath)
    {
        if (string.IsNullOrEmpty(exePath)) return null;
        return Cache.GetOrAdd(exePath, p =>
        {
            try
            {
                if (!File.Exists(p)) return null;
                using var ico = Icon.ExtractAssociatedIcon(p);
                if (ico == null) return null;
                using var bmp = ico.ToBitmap();
                using var ms = new MemoryStream();
                bmp.Save(ms, ImageFormat.Png);
                return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
            }
            catch { return null; }
        });
    }
}
