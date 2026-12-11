using System;
using System.Runtime.InteropServices;
using System.Threading;
using SanCorder.Core;

namespace SanCorder.Capture.Audio;

/// <summary>Captures one source (a microphone or one application's process tree) into an <see cref="AudioRing"/>.</summary>
public sealed class AudioTrack : IDisposable
{
    public string Id { get; }
    public string Kind { get; }          // "mic" | "app"
    public string Name { get; set; }
    public string? Exe { get; }
    public string? ExePath { get; }
    public uint Pid { get; }
    public string? DeviceId { get; }
    public AudioRing Ring { get; }
    public bool Failed { get; private set; }
    public double LastPacketAt { get; private set; }
    public double CreatedAt { get; } = Clock.Now;

    private Thread? _thread;
    private volatile bool _stop;
    private readonly AutoResetEvent _event = new(false);

    private AudioTrack(string id, string kind, string name, string? exe, string? exePath, uint pid, string? deviceId, AudioRing ring)
    {
        Id = id; Kind = kind; Name = name; Exe = exe; ExePath = exePath; Pid = pid; DeviceId = deviceId; Ring = ring;
    }

    public static AudioTrack Mic(string? deviceId, string name, AudioRing ring) =>
        new("mic", "mic", name, null, null, 0, deviceId, ring);

    public static AudioTrack App(uint pid, string exe, string? exePath, string name, AudioRing ring) =>
        new("app:" + exe.ToLowerInvariant(), "app", name, exe, exePath, pid, null, ring);

    public void Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "audio-" + Id, Priority = ThreadPriority.Highest };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    private void Run()
    {
        IAudioClient? client = null;
        IAudioCaptureClient? cap = null;
        IntPtr fmt = IntPtr.Zero;
        bool isFloat = true;
        try
        {
            if (Kind == "mic")
            {
                var en = CoreAudio.Enumerator();
                IMMDevice dev;
                int hr = string.IsNullOrEmpty(DeviceId) ? en.GetDefaultAudioEndpoint(EDataFlow.Capture, ERole.Console, out dev) : en.GetDevice(DeviceId, out dev);
                if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                var iid = CoreAudio.IID_IAudioClient;
                hr = dev.Activate(ref iid, CoreAudio.CLSCTX_ALL, IntPtr.Zero, out var obj);
                if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                client = (IAudioClient)obj;
            }
            else
            {
                client = CoreAudio.ActivateProcessLoopback(Pid);
            }

            uint flags = CoreAudio.STREAMFLAGS_EVENTCALLBACK | CoreAudio.STREAMFLAGS_AUTOCONVERTPCM | CoreAudio.STREAMFLAGS_SRC_DEFAULT_QUALITY;
            if (Kind == "app") flags = CoreAudio.STREAMFLAGS_LOOPBACK | CoreAudio.STREAMFLAGS_EVENTCALLBACK | CoreAudio.STREAMFLAGS_AUTOCONVERTPCM;
            fmt = CoreAudio.FloatFormat();
            int init = client.Initialize(0, flags, 2_000_000, 0, fmt, IntPtr.Zero);
            if (init != 0)
            {
                Marshal.FreeCoTaskMem(fmt);
                fmt = CoreAudio.Pcm16Format();
                isFloat = false;
                if (Kind == "app") client = CoreAudio.ActivateProcessLoopback(Pid); // a failed Initialize leaves the client unusable
                init = client.Initialize(0, flags, 2_000_000, 0, fmt, IntPtr.Zero);
                if (init != 0) Marshal.ThrowExceptionForHR(init);
            }
            client.SetEventHandle(_event.SafeWaitHandle.DangerousGetHandle());
            var iidCap = CoreAudio.IID_IAudioCaptureClient;
            int gs = client.GetService(ref iidCap, out var capObj);
            if (gs != 0) Marshal.ThrowExceptionForHR(gs);
            cap = (IAudioCaptureClient)capObj;
            client.Start();
            Log.Info($"audio track {Id} started ({Name}, pid {Pid}, {(isFloat ? "f32" : "s16")})");

            float[] conv = new float[48000 * 2];
            while (!_stop)
            {
                _event.WaitOne(100);
                while (!_stop)
                {
                    int hr = cap.GetNextPacketSize(out uint packet);
                    if (hr == CoreAudio.AUDCLNT_E_DEVICE_INVALIDATED) throw new COMException("device invalidated", hr);
                    if (hr != 0 || packet == 0) break;
                    hr = cap.GetBuffer(out IntPtr data, out uint frames, out uint bflags, out _, out ulong qpc);
                    if (hr != 0) break;
                    double t = (bflags & CoreAudio.BUFFERFLAGS_TIMESTAMP_ERROR) == 0 && qpc != 0
                        ? qpc / 1e7
                        : Clock.Now - frames / 48000.0;
                    int n = (int)frames;
                    if (conv.Length < n * 2) conv = new float[n * 2];
                    bool silent = (bflags & CoreAudio.BUFFERFLAGS_SILENT) != 0;
                    if (!silent)
                    {
                        unsafe
                        {
                            if (isFloat) new ReadOnlySpan<float>((void*)data, n * 2).CopyTo(conv);
                            else
                            {
                                var s = new ReadOnlySpan<short>((void*)data, n * 2);
                                for (int i = 0; i < n * 2; i++) conv[i] = s[i] / 32768f;
                            }
                        }
                    }
                    Ring.Write(t, conv.AsSpan(0, n * 2), n, silent);
                    LastPacketAt = Clock.Now;
                    cap.ReleaseBuffer(frames);
                }
            }
        }
        catch (Exception ex)
        {
            Failed = true;
            Log.Warn($"audio track {Id} failed: {ex.Message}");
        }
        finally
        {
            try { client?.Stop(); } catch { }
            if (cap != null) Marshal.ReleaseComObject(cap);
            if (client != null) Marshal.ReleaseComObject(client);
            if (fmt != IntPtr.Zero) Marshal.FreeCoTaskMem(fmt);
        }
    }

    public void Dispose()
    {
        _stop = true;
        _event.Set();
        _thread?.Join(1500);
        _event.Dispose();
    }
}
