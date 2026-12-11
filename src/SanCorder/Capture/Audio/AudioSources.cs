using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SanCorder.Interop;

namespace SanCorder.Capture.Audio;

public sealed record AudioApp(uint RootPid, string Exe, string? ExePath, string Name, bool Active);
public sealed record AudioDevice(string Id, string Name, bool IsDefault);

/// <summary>Process snapshot with parent links, used to map an audio session to the top of its app's process tree.</summary>
internal sealed class ProcessTree
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID; public IntPtr th32DefaultHeapID; public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase; public uint dwFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W e);

    private readonly Dictionary<uint, (uint parent, string exe)> _map = new();

    public ProcessTree()
    {
        var snap = CreateToolhelp32Snapshot(2, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return;
        try
        {
            var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (!Process32FirstW(snap, ref e)) return;
            do { _map[e.th32ProcessID] = (e.th32ParentProcessID, e.szExeFile); } while (Process32NextW(snap, ref e));
        }
        finally { Native.CloseHandle(snap); }
    }

    public bool Exists(uint pid) => _map.ContainsKey(pid);
    public string? ExeOf(uint pid) => _map.TryGetValue(pid, out var v) ? v.exe : null;

    public bool HasAncestor(uint pid, uint ancestor)
    {
        for (int i = 0; i < 32 && _map.TryGetValue(pid, out var v); i++)
        {
            if (v.parent == ancestor) return true;
            if (v.parent == pid || v.parent == 0) break;
            pid = v.parent;
        }
        return false;
    }

    /// <summary>Climbs while the parent runs the same executable; hops out of WebView2 hosts to the owning app.</summary>
    public uint Root(uint pid)
    {
        if (!_map.TryGetValue(pid, out var cur)) return pid;
        string exe = cur.exe;
        for (int i = 0; i < 32; i++)
        {
            if (!_map.TryGetValue(pid, out var v) || !_map.TryGetValue(v.parent, out var p)) break;
            if (string.Equals(p.exe, exe, StringComparison.OrdinalIgnoreCase)) { pid = v.parent; continue; }
            if (string.Equals(exe, "msedgewebview2.exe", StringComparison.OrdinalIgnoreCase))
            {
                pid = v.parent; exe = p.exe; continue;
            }
            break;
        }
        return pid;
    }
}

public static class AudioSources
{
    private static readonly HashSet<string> AlwaysIgnore = new(StringComparer.OrdinalIgnoreCase)
    {
        "sancorder.exe", "audiodg.exe", "svchost.exe", "explorer.exe_", "ffmpeg.exe",
    };

    public static List<AudioDevice> Microphones()
    {
        var list = new List<AudioDevice>();
        try
        {
            var en = CoreAudio.Enumerator();
            string? defId = null;
            if (en.GetDefaultAudioEndpoint(EDataFlow.Capture, ERole.Console, out var def) == 0) def.GetId(out defId);
            if (en.EnumAudioEndpoints(EDataFlow.Capture, CoreAudio.DEVICE_STATE_ACTIVE, out var col) != 0) return list;
            col.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                if (col.Item(i, out var dev) != 0) continue;
                dev.GetId(out var id);
                list.Add(new AudioDevice(id, CoreAudio.FriendlyName(dev), id == defId));
            }
        }
        catch { }
        return list;
    }

    public static string DefaultMicName()
    {
        var m = Microphones();
        return (m.FirstOrDefault(x => x.IsDefault) ?? m.FirstOrDefault())?.Name ?? "";
    }

    /// <summary>Applications that own an audio session on any active output device, grouped per app tree.</summary>
    public static List<AudioApp> Apps()
    {
        var tree = new ProcessTree();
        uint self = (uint)Environment.ProcessId;
        var byExe = new Dictionary<string, AudioApp>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var en = CoreAudio.Enumerator();
            if (en.EnumAudioEndpoints(EDataFlow.Render, CoreAudio.DEVICE_STATE_ACTIVE, out var col) != 0) return new();
            col.GetCount(out uint count);
            for (uint d = 0; d < count; d++)
            {
                if (col.Item(d, out var dev) != 0) continue;
                var iid = CoreAudio.IID_IAudioSessionManager2;
                if (dev.Activate(ref iid, CoreAudio.CLSCTX_ALL, IntPtr.Zero, out var mgrObj) != 0) continue;
                var mgr = (IAudioSessionManager2)mgrObj;
                if (mgr.GetSessionEnumerator(out var sessions) != 0) continue;
                sessions.GetCount(out int sc);
                for (int s = 0; s < sc; s++)
                {
                    try
                    {
                        if (sessions.GetSession(s, out var ctl) != 0) continue;
                        if (ctl.IsSystemSoundsSession() == 0) continue;
                        ctl.GetProcessId(out uint pid);
                        ctl.GetState(out int state); // 0 inactive, 1 active, 2 expired
                        if (pid == 0 || state == 2 || !tree.Exists(pid)) continue;
                        if (pid == self || tree.HasAncestor(pid, self)) continue;
                        uint root = tree.Root(pid);
                        if (root == self) continue;
                        var exe = tree.ExeOf(root) ?? "";
                        if (exe.Length == 0 || AlwaysIgnore.Contains(exe)) continue;
                        string? path = Native.GetProcessPath(root);
                        bool active = state == 1;
                        if (byExe.TryGetValue(exe, out var existing))
                        {
                            if (active && !existing.Active) byExe[exe] = existing with { Active = true };
                            continue;
                        }
                        byExe[exe] = new AudioApp(root, exe, path, AppName(exe, path), active);
                    }
                    catch { }
                }
            }
        }
        catch { }
        return byExe.Values.OrderByDescending(a => a.Active).ThenBy(a => a.Name).ToList();
    }

    public static AudioApp? ForProcess(uint pid)
    {
        var tree = new ProcessTree();
        if (!tree.Exists(pid)) return null;
        uint root = tree.Root(pid);
        var exe = tree.ExeOf(root) ?? "";
        var path = Native.GetProcessPath(root);
        return new AudioApp(root, exe, path, AppName(exe, path), false);
    }

    public static string AppName(string exe, string? path)
    {
        try
        {
            if (path != null && File.Exists(path))
            {
                var vi = FileVersionInfo.GetVersionInfo(path);
                var d = vi.FileDescription?.Trim();
                if (!string.IsNullOrEmpty(d) && d.Length < 48) return d;
                var pn = vi.ProductName?.Trim();
                if (!string.IsNullOrEmpty(pn) && pn.Length < 48) return pn;
            }
        }
        catch { }
        return Path.GetFileNameWithoutExtension(exe);
    }
}
