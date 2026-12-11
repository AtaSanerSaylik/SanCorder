using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using SanCorder.Core;

namespace SanCorder.Interop;

/// <summary>
/// Global hotkeys. Two paths feed the same handlers:
/// RegisterHotKey on a message-only window, and a light poll of the keyboard state.
/// The poll exists because games that read the keyboard as raw input with RIDEV_NOHOTKEYS (League of Legends
/// among them) switch registered hotkeys off while they are in front; the key state still changes, so the poll
/// sees the press. A press caught by both paths runs once.
/// </summary>
public sealed class HotkeyManager : NativeWindow, IDisposable
{
    private const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_WIN = 8, MOD_NOREPEAT = 0x4000;
    private const int WM_POLLED = 0x8000 + 0x51; // WM_APP + n: a press seen by the poll, wParam = id
    private const int PollMs = 15;
    private const long DedupeMs = 600;

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);

    private sealed record Binding(int Id, string Name, uint Mods, uint Vk);

    private readonly Dictionary<int, Action> _handlers = new();
    private readonly Dictionary<string, int> _ids = new();
    private readonly Dictionary<int, long> _lastFired = new();
    private volatile Binding[] _bindings = Array.Empty<Binding>();
    private readonly Thread _poller;
    private volatile bool _disposed;
    private int _nextId = 1;

    /// <summary>Name -> registered ok</summary>
    public Dictionary<string, bool> Status { get; } = new();

    public HotkeyManager()
    {
        CreateHandle(new CreateParams { Caption = "SanCorderHotkeys", Parent = new IntPtr(-3) }); // HWND_MESSAGE
        _poller = new Thread(PollLoop) { IsBackground = true, Name = "hotkey-poll", Priority = ThreadPriority.BelowNormal };
        _poller.Start();
    }

    public void Register(string name, string? combo, Action handler)
    {
        Unregister(name);
        if (string.IsNullOrWhiteSpace(combo)) { Status[name] = true; return; }
        if (!TryParse(combo, out uint mods, out uint vk)) { Status[name] = false; return; }
        int id = _nextId++;
        bool ok = Native.RegisterHotKey(Handle, id, mods | MOD_NOREPEAT, vk);
        Status[name] = ok;
        // taken by another program: leave the combo to it rather than both reacting
        if (!ok) { Log.Warn($"hotkey {name}={combo} could not be registered"); return; }
        _handlers[id] = handler;
        _ids[name] = id;
        RebuildBindings(name, id, mods, vk);
    }

    public void Unregister(string name)
    {
        if (_ids.TryGetValue(name, out int id))
        {
            Native.UnregisterHotKey(Handle, id);
            _handlers.Remove(id);
            _ids.Remove(name);
            RebuildBindings(null, 0, 0, 0);
        }
    }

    private void RebuildBindings(string? addName, int addId, uint mods, uint vk)
    {
        var list = new List<Binding>();
        foreach (var b in _bindings) if (_handlers.ContainsKey(b.Id) && b.Id != addId) list.Add(b);
        if (addName != null) list.Add(new Binding(addId, addName, mods, vk));
        _bindings = list.ToArray();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_HOTKEY) { Fire(m.WParam.ToInt32(), "registered"); return; }
        if (m.Msg == WM_POLLED) { Fire(m.WParam.ToInt32(), "poll"); return; }
        base.WndProc(ref m);
    }

    private void Fire(int id, string via)
    {
        if (!_handlers.TryGetValue(id, out var h)) return;
        long now = Environment.TickCount64;
        if (_lastFired.TryGetValue(id, out long last) && now - last < DedupeMs) return;
        _lastFired[id] = now;
        string name = "?";
        foreach (var kv in _ids) if (kv.Value == id) name = kv.Key;
        Log.Info($"hotkey {name} ({via})");
        try { h(); } catch (Exception ex) { Log.Error("hotkey handler", ex); }
    }

    // ------------------------------------------------------------------ polling

    private static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private void PollLoop()
    {
        var wasDown = new Dictionary<int, bool>();
        while (!_disposed)
        {
            Thread.Sleep(PollMs);
            var bindings = _bindings;
            if (bindings.Length == 0) { wasDown.Clear(); continue; }
            try
            {
                bool alt = Down(0x12), ctrl = Down(0x11), shift = Down(0x10), win = Down(0x5B) || Down(0x5C);
                foreach (var b in bindings)
                {
                    bool mods = alt == ((b.Mods & MOD_ALT) != 0) && ctrl == ((b.Mods & MOD_CONTROL) != 0)
                             && shift == ((b.Mods & MOD_SHIFT) != 0) && win == ((b.Mods & MOD_WIN) != 0);
                    bool down = Down((int)b.Vk);
                    bool before = wasDown.TryGetValue(b.Id, out bool w) && w;
                    // fire on the moment the key goes down with exactly the right modifiers held
                    if (down && !before && mods) PostMessage(Handle, WM_POLLED, (IntPtr)b.Id, IntPtr.Zero);
                    wasDown[b.Id] = down;
                }
            }
            catch (Exception ex) { Log.Warn("hotkey poll: " + ex.Message); Thread.Sleep(1000); }
        }
    }

    // ------------------------------------------------------------------ parsing

    public static bool TryParse(string combo, out uint mods, out uint vk)
    {
        mods = 0; vk = 0;
        foreach (var raw in combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = raw.ToLowerInvariant();
            switch (p)
            {
                case "ctrl": case "control": mods |= MOD_CONTROL; continue;
                case "alt": mods |= MOD_ALT; continue;
                case "shift": mods |= MOD_SHIFT; continue;
                case "win": case "meta": mods |= MOD_WIN; continue;
            }
            vk = KeyToVk(raw);
            if (vk == 0) return false;
        }
        return vk != 0;
    }

    private static uint KeyToVk(string key)
    {
        var k = key.Trim();
        if (k.Length == 1)
        {
            char c = char.ToUpperInvariant(k[0]);
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9') return c;
        }
        if (k.StartsWith("F", StringComparison.OrdinalIgnoreCase) && int.TryParse(k[1..], out int f) && f is >= 1 and <= 24) return (uint)(0x70 + f - 1);
        if (k.StartsWith("Num", StringComparison.OrdinalIgnoreCase) && int.TryParse(k[3..], out int n) && n is >= 0 and <= 9) return (uint)(0x60 + n);
        return k.ToLowerInvariant() switch
        {
            "space" => 0x20, "enter" => 0x0D, "tab" => 0x09, "esc" or "escape" => 0x1B,
            "insert" or "ins" => 0x2D, "delete" or "del" => 0x2E, "home" => 0x24, "end" => 0x23,
            "pageup" or "pgup" => 0x21, "pagedown" or "pgdn" => 0x22, "up" => 0x26, "down" => 0x28, "left" => 0x25, "right" => 0x27,
            "printscreen" or "prtsc" => 0x2C, "pause" => 0x13, "scrolllock" => 0x91,
            "-" or "minus" => 0xBD, "=" or "plus" => 0xBB, "," => 0xBC, "." => 0xBE, "/" => 0xBF, ";" => 0xBA, "'" => 0xDE,
            "[" => 0xDB, "]" => 0xDD, "\\" => 0xDC, "`" => 0xC0,
            _ => 0,
        };
    }

    public void Dispose()
    {
        _disposed = true;
        _bindings = Array.Empty<Binding>();
        foreach (var id in _ids.Values) Native.UnregisterHotKey(Handle, id);
        _ids.Clear(); _handlers.Clear();
        DestroyHandle();
    }
}
