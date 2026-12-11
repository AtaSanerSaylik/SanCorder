using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SanCorder.Core;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = null,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.AllowNamedFloatingPointLiterals,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static readonly JsonSerializerOptions Compact = new(Options) { WriteIndented = false };

    public static T Clone<T>(T obj) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(obj, Compact), Compact)!;
}

public sealed class AppSettings
{
    public const int CurrentVersion = 3;
    public int Version { get; set; } = CurrentVersion;
    public string Language { get; set; } = DefaultLanguage();
    public TargetSettings Target { get; set; } = new();
    public ReplaySettings Replay { get; set; } = new();
    public QualitySettings Quality { get; set; } = new();
    public AudioSettings Audio { get; set; } = new();
    public WebcamSettings Webcam { get; set; } = new();
    public HotkeySettings Hotkeys { get; set; } = new();
    public OutputSettings Output { get; set; } = new();
    public GeneralSettings General { get; set; } = new();

    /// <summary>The app opens in English; Turkish and Spanish are a click away in Settings.</summary>
    public static string DefaultLanguage() => "en";
}

/// <summary>An app the user chose to record once; SanCorder watches for it from then on.</summary>
public sealed class TargetApp
{
    public string Exe { get; set; } = "";
    public string? ExePath { get; set; }
    public string? ClassName { get; set; }
    public string? Title { get; set; }
    public string? Name { get; set; }
}

public sealed class TargetSettings
{
    /// <summary>"window" = watch the remembered apps, "monitor" = whole screen</summary>
    public string Mode { get; set; } = "window";
    /// <summary>Most recently chosen app (also the first entry of <see cref="Apps"/>).</summary>
    public string? Exe { get; set; }
    public string? Title { get; set; }
    public string? ClassName { get; set; }
    public string? ExePath { get; set; }
    public int Monitor { get; set; } = 0;
    /// <summary>Remembered apps, most recent first. Whichever of them opens is recorded.</summary>
    public List<TargetApp> Apps { get; set; } = new();
}

public sealed class ReplaySettings
{
    public bool Enabled { get; set; } = true;
    public int Seconds { get; set; } = 120;
    /// <summary>Start buffering automatically when the chosen window appears.</summary>
    public bool AutoStart { get; set; } = true;
}

public sealed class QualitySettings
{
    /// <summary>1..6 preset (potato .. best); 0 = custom</summary>
    public int Preset { get; set; } = 4;
    public string Codec { get; set; } = "h264";        // h264 | hevc | av1
    public string Encoder { get; set; } = "auto";      // auto | qsv | nvenc | amf | cpu
    public string Resolution { get; set; } = "1080";   // native | 1440 | 1080 | 900 | 720
    public int Fps { get; set; } = 60;                 // 0 = monitor refresh rate
    public string RateControl { get; set; } = "vbr";   // vbr | quality
    public int BitrateKbps { get; set; } = 16000;
    public int QualityLevel { get; set; } = 20;        // ICQ/CQ level, lower = better
    public bool CaptureCursor { get; set; } = true;
}

public sealed class FilterParams
{
    public bool Leveler { get; set; }
    public double LevelerTarget { get; set; } = -20;
    public bool Gate { get; set; }
    public double GateThreshold { get; set; } = -52;
    public bool Comp { get; set; } = true;
    public double Threshold { get; set; } = -22;
    public double Ratio { get; set; } = 3;
    public double Attack { get; set; } = 8;
    public double Release { get; set; } = 160;
    public double Makeup { get; set; } = 6;
    public bool Limiter { get; set; } = true;
    public double Ceiling { get; set; } = -1;

    public static FilterParams AutoFor(string kind) => kind == "mic"
        ? new FilterParams { Leveler = true, LevelerTarget = -20, Gate = true, GateThreshold = -55, Comp = true, Threshold = -24, Ratio = 3.5, Attack = 5, Release = 140, Makeup = 7, Limiter = true, Ceiling = -1 }
        : new FilterParams { Leveler = false, Gate = false, Comp = true, Threshold = -18, Ratio = 2, Attack = 10, Release = 220, Makeup = 3, Limiter = true, Ceiling = -1 };
}

/// <summary>A stretch of a track played at a different level (Gain 0 = muted). Times are seconds into the clip.</summary>
public sealed class GainSegment
{
    public double Start { get; set; }
    public double End { get; set; }
    public double Gain { get; set; } = 1;
}

public sealed class TrackMix
{
    public double Volume { get; set; } = 1.0;
    public bool Muted { get; set; }
    /// <summary>Processing chain on/off (gate, leveler, compressor, limiter).</summary>
    public bool Fx { get; set; } = true;
    public bool Auto { get; set; } = true;
    public FilterParams Filters { get; set; } = new();
    public List<GainSegment> Segments { get; set; } = new();
}

public sealed class AudioSettings
{
    public bool MicEnabled { get; set; } = true;
    public string? MicDeviceId { get; set; }
    public bool AppsEnabled { get; set; } = true;
    public List<string> ExcludedApps { get; set; } = new();
    public TrackMix MicMix { get; set; } = new() { Filters = FilterParams.AutoFor("mic") };
    /// <summary>Per-application default mix, keyed by lower-case exe name.</summary>
    public Dictionary<string, TrackMix> AppMix { get; set; } = new();
}

public sealed class WebcamSettings
{
    public bool Enabled { get; set; }
    public string? Device { get; set; }
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;
    public int Fps { get; set; } = 30;
    /// <summary>Overlay rectangle, normalized to the video frame (0..1). H is derived from aspect.</summary>
    public double X { get; set; } = 0.77;
    public double Y { get; set; } = 0.66;
    public double W { get; set; } = 0.20;
    public string Shape { get; set; } = "rounded"; // rounded | circle | rect
    public bool Mirror { get; set; }
}

public sealed class HotkeySettings
{
    public string SaveReplay { get; set; } = "Alt+F10";
    public string ToggleRecord { get; set; } = "Alt+F9";
    public string Screenshot { get; set; } = "Alt+F1";
    public string ToggleReplay { get; set; } = "Alt+Shift+F10";
}

public sealed class OutputSettings
{
    public string? VideoFolder { get; set; }
    public string? ScreenshotFolder { get; set; }
    public bool ScreenshotToClipboard { get; set; } = true;
}

public sealed class GeneralSettings
{
    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool Notifications { get; set; } = true;
    /// <summary>Short sound when a clip is saved, a recording starts or stops, or a screenshot is taken.</summary>
    public bool Sounds { get; set; } = true;
    /// <summary>Small red dot in a corner of the game while instant replay runs.</summary>
    public bool Indicator { get; set; } = true;
    public string IndicatorCorner { get; set; } = "top-right"; // top-left | top-right | bottom-left | bottom-right
    public bool FirstRunDone { get; set; }
}

public sealed class SettingsStore
{
    public AppSettings Current { get; private set; } = new();
    public event Action<AppSettings, AppSettings>? Changed; // (old, new)

    public void Load()
    {
        try
        {
            if (File.Exists(Paths.SettingsFile))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Paths.SettingsFile), Json.Options);
                if (s != null) Current = s;
            }
        }
        catch (Exception ex)
        {
            Log.Error("settings load failed, using defaults", ex);
            Current = new AppSettings();
        }
        Normalize(Current);
    }

    public void Save()
    {
        try
        {
            var tmp = Paths.SettingsFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Json.Options));
            File.Move(tmp, Paths.SettingsFile, true);
        }
        catch (Exception ex) { Log.Error("settings save failed", ex); }
    }

    public void Replace(AppSettings next)
    {
        Normalize(next);
        var old = Current;
        Current = next;
        Save();
        Changed?.Invoke(old, next);
    }

    public void Mutate(Action<AppSettings> change)
    {
        var next = Json.Clone(Current);
        change(next);
        Replace(next);
    }

    private static void Normalize(AppSettings s)
    {
        s.Target ??= new(); s.Replay ??= new(); s.Quality ??= new(); s.Audio ??= new();
        s.Webcam ??= new(); s.Hotkeys ??= new(); s.Output ??= new(); s.General ??= new();
        s.Audio.ExcludedApps ??= new(); s.Audio.AppMix ??= new(); s.Audio.MicMix ??= new() { Filters = FilterParams.AutoFor("mic") };
        s.Audio.MicMix.Filters ??= FilterParams.AutoFor("mic");
        s.Audio.MicMix.Segments = new();
        foreach (var m in s.Audio.AppMix.Values) { m.Filters ??= FilterParams.AutoFor("app"); m.Segments = new(); }
        s.Target.Apps ??= new();
        if (s.Version < 2)
        {
            // v0.1 had five quality steps; a "potato" step was added at the bottom
            if (s.Quality.Preset is >= 1 and <= 5) s.Quality.Preset += 1;
            // the old single remembered window becomes the first watched app
            if (s.Target.Mode == "window" && !string.IsNullOrEmpty(s.Target.Exe) && !s.Target.Apps.Any(a => string.Equals(a.Exe, s.Target.Exe, StringComparison.OrdinalIgnoreCase)))
                s.Target.Apps.Insert(0, new TargetApp { Exe = s.Target.Exe!, ExePath = s.Target.ExePath, ClassName = s.Target.ClassName, Title = s.Target.Title });
            // capture only runs while a chosen app is open; the whole screen is an explicit choice from now on
            s.Target.Mode = "window";
            s.Language = "en";
            s.Version = 2;
        }
        if (s.Version < 3)
        {
            // 0.2.3: fine-tune comes on by default only for the microphone; game and app sound pass through as is
            foreach (var m in s.Audio.AppMix.Values) m.Fx = false;
            s.Version = AppSettings.CurrentVersion;
        }
        s.Target.Apps.RemoveAll(a => string.IsNullOrWhiteSpace(a.Exe));
        if (s.General.IndicatorCorner is not ("top-left" or "top-right" or "bottom-left" or "bottom-right")) s.General.IndicatorCorner = "top-right";
        if (s.Language is not ("tr" or "en" or "es")) s.Language = "en";
        s.Replay.Seconds = Math.Clamp(s.Replay.Seconds, 10, 1200);
        s.Quality.Preset = Math.Clamp(s.Quality.Preset, 0, 6);
        s.Quality.BitrateKbps = Math.Clamp(s.Quality.BitrateKbps, 1000, 200000);
        s.Quality.QualityLevel = Math.Clamp(s.Quality.QualityLevel, 10, 40);
        s.Quality.Fps = Math.Clamp(s.Quality.Fps, 0, 240);
        s.Webcam.W = Math.Clamp(s.Webcam.W, 0.08, 0.6);
        s.Webcam.X = Math.Clamp(s.Webcam.X, 0, 1);
        s.Webcam.Y = Math.Clamp(s.Webcam.Y, 0, 1);
    }
}
