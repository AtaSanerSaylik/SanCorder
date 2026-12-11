using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using SanCorder.Core;

namespace SanCorder.Capture.Audio;

/// <summary>Owns all audio tracks: the microphone plus one track per application that plays sound.</summary>
public sealed class AudioEngine : IDisposable
{
    public const int MaxApps = 8;
    private readonly object _lock = new();
    private readonly Dictionary<string, AudioTrack> _tracks = new();
    private readonly Dictionary<string, AudioRing> _rings = new();
    private readonly Dictionary<string, double> _retryAt = new();
    private Timer? _scan;
    private AudioSettings _settings = new();
    private uint _targetPid;

    public double Epoch { get; private set; }
    public double RingSeconds { get; private set; }
    public bool Running { get; private set; }

    public void Start(AudioSettings settings, double ringSeconds, uint targetPid)
    {
        lock (_lock)
        {
            if (Running) { _settings = settings; _targetPid = targetPid; return; }
            Epoch = Clock.Now;
            RingSeconds = ringSeconds;
            _settings = settings;
            _targetPid = targetPid;
            Running = true;
        }
        Scan();
        _scan = new Timer(_ => Scan(), null, 2500, 2500);
    }

    public void Stop()
    {
        _scan?.Dispose(); _scan = null;
        List<AudioTrack> all;
        lock (_lock)
        {
            Running = false;
            all = _tracks.Values.ToList();
            _tracks.Clear();
            _rings.Clear();
            _retryAt.Clear();
        }
        foreach (var t in all) t.Dispose();
    }

    public void Update(AudioSettings settings, uint targetPid)
    {
        bool micChanged;
        lock (_lock)
        {
            micChanged = _settings.MicDeviceId != settings.MicDeviceId || _settings.MicEnabled != settings.MicEnabled;
            _settings = settings;
            _targetPid = targetPid;
        }
        if (micChanged) RemoveTrack("mic", keepRing: true);
        // drop tracks of apps that were just excluded
        foreach (var t in Tracks().Where(t => t.Kind == "app" && IsExcluded(t.Exe))) RemoveTrack(t.Id, keepRing: false);
        if (Running) Scan();
    }

    public List<AudioTrack> Tracks() { lock (_lock) return _tracks.Values.ToList(); }

    public AudioTrack? Mic { get { lock (_lock) return _tracks.GetValueOrDefault("mic"); } }

    private bool IsExcluded(string? exe) => exe != null && _settings.ExcludedApps.Any(e => string.Equals(e, exe, StringComparison.OrdinalIgnoreCase));

    private AudioRing RingFor(string id)
    {
        if (!_rings.TryGetValue(id, out var r)) _rings[id] = r = new AudioRing(Epoch, RingSeconds);
        return r;
    }

    private void RemoveTrack(string id, bool keepRing)
    {
        AudioTrack? t;
        lock (_lock)
        {
            _tracks.Remove(id, out t);
            if (!keepRing) _rings.Remove(id);
        }
        t?.Dispose();
    }

    private int _scanning;

    private void Scan()
    {
        if (Interlocked.Exchange(ref _scanning, 1) == 1) return;
        try
        {
            if (!Running) return;
            double now = Clock.Now;
            var toStart = new List<AudioTrack>();
            var toDispose = new List<AudioTrack>();

            // microphone
            lock (_lock)
            {
                if (_tracks.TryGetValue("mic", out var mic) && mic.Failed)
                {
                    _tracks.Remove("mic"); toDispose.Add(mic);
                    _retryAt["mic"] = now + 4;
                }
            }
            if (_settings.MicEnabled)
            {
                bool need; lock (_lock) need = !_tracks.ContainsKey("mic") && _retryAt.GetValueOrDefault("mic") <= now;
                if (need)
                {
                    var mics = AudioSources.Microphones();
                    var dev = mics.FirstOrDefault(m => m.Id == _settings.MicDeviceId) ?? mics.FirstOrDefault(m => m.IsDefault) ?? mics.FirstOrDefault();
                    if (dev != null)
                    {
                        lock (_lock)
                        {
                            var t = AudioTrack.Mic(_settings.MicDeviceId == dev.Id ? dev.Id : null, dev.Name, RingFor("mic"));
                            _tracks["mic"] = t; toStart.Add(t);
                        }
                    }
                }
            }

            // applications
            if (_settings.AppsEnabled)
            {
                var apps = AudioSources.Apps();
                if (_targetPid != 0)
                {
                    var target = AudioSources.ForProcess(_targetPid);
                    if (target != null && !apps.Any(a => string.Equals(a.Exe, target.Exe, StringComparison.OrdinalIgnoreCase)))
                        apps.Insert(0, target with { Active = true });
                }
                var alive = new System.Collections.Generic.HashSet<uint>(System.Diagnostics.Process.GetProcesses().Select(p => (uint)p.Id));
                var tree = new ProcessTree();
                lock (_lock)
                {
                    foreach (var t in _tracks.Values.Where(t => t.Kind == "app").ToList())
                    {
                        bool dead = !alive.Contains(t.Pid) || t.Failed;
                        if (!dead) continue;
                        _tracks.Remove(t.Id); toDispose.Add(t);
                        if (t.Failed) _retryAt[t.Id] = now + 6;
                    }
                    // forget rings of apps that have been gone longer than the replay window
                    foreach (var id in _rings.Keys.Where(k => k.StartsWith("app:") && !_tracks.ContainsKey(k)).ToList())
                    {
                        var ring = _rings[id];
                        if (ring.Head >= 0 && now - ring.TimeAt(ring.Head) > RingSeconds + 5 && !apps.Any(a => "app:" + a.Exe.ToLowerInvariant() == id))
                            _rings.Remove(id);
                    }
                    int count = _tracks.Values.Count(t => t.Kind == "app");
                    foreach (var a in apps)
                    {
                        if (count >= MaxApps) break;
                        if (IsExcluded(a.Exe)) continue;
                        var id = "app:" + a.Exe.ToLowerInvariant();
                        if (_tracks.ContainsKey(id) || _retryAt.GetValueOrDefault(id) > now) continue;
                        // loopback includes the whole process tree: an app inside another track's tree would be heard twice
                        var appTracks = _tracks.Values.Where(x => x.Kind == "app").ToList();
                        if (appTracks.Any(x => x.Pid == a.RootPid || tree.HasAncestor(a.RootPid, x.Pid))) continue;
                        foreach (var inner in appTracks.Where(x => tree.HasAncestor(x.Pid, a.RootPid)))
                        {
                            _tracks.Remove(inner.Id); toDispose.Add(inner); count--;
                        }
                        var t = AudioTrack.App(a.RootPid, a.Exe, a.ExePath, a.Name, RingFor(id));
                        _names[id] = (a.Name, a.ExePath);
                        _tracks[id] = t; toStart.Add(t); count++;
                    }
                }
            }
            foreach (var t in toDispose) t.Dispose();
            foreach (var t in toStart) t.Start();
        }
        catch (Exception ex) { Log.Error("audio scan", ex); }
        finally { Interlocked.Exchange(ref _scanning, 0); }
    }

    /// <summary>All rings that hold data in the window (including apps that already closed).</summary>
    public List<(string id, string kind, string name, string? exe, string? exePath, AudioRing ring)> RingsSnapshot()
    {
        lock (_lock)
        {
            var list = new List<(string, string, string, string?, string?, AudioRing)>();
            foreach (var (id, ring) in _rings)
            {
                _tracks.TryGetValue(id, out var t);
                string kind = id == "mic" ? "mic" : "app";
                _names.TryGetValue(id, out var nm);
                string name = t?.Name ?? nm.name ?? (id == "mic" ? "Mic" : id[4..]);
                list.Add((id, kind, name, t?.Exe ?? (kind == "app" ? id[4..] : null), t?.ExePath ?? nm.exePath, ring));
            }
            return list;
        }
    }

    private readonly Dictionary<string, (string name, string? exePath)> _names = new();

    public void Dispose() => Stop();
}
