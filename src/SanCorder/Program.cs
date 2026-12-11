using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using SanCorder.Core;
using SanCorder.Interop;

namespace SanCorder;

internal static class Program
{
    public const string ShowEventName = "Local\\SanCorder.Show";
    public const string ExitEventName = "Local\\SanCorder.Exit";

    [STAThread]
    private static void Main(string[] args)
    {
        using var mutex = new Mutex(true, "Local\\SanCorder.Instance", out bool first);
        if (!first)
        {
            // already running: ask that instance to show its window
            try { using var ev = EventWaitHandle.OpenExisting(ShowEventName); ev.Set(); } catch { }
            return;
        }

        Log.Init();
        Log.Info($"SanCorder {typeof(Program).Assembly.GetName().Version} starting, ffmpeg: {Paths.FFmpeg}");
        JobObject.Init();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += (_, e) => Log.Error("ui thread", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("unhandled", e.ExceptionObject as Exception);
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error("task", e.Exception); e.SetObserved(); };

        bool hidden = args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase));
        using var host = new AppHost(hidden);
        Application.Run(host);
        Log.Info("exit");
    }
}
