// SanCorder installer / uninstaller.
// Built by build.ps1 against the .NET Framework 4.8 that ships with Windows, so it runs anywhere without extra downloads.
// The same source produces two files:
//   SanCorder-Setup.exe       with the app embedded as "payload.zip"
//   Uninstall SanCorder.exe   without a payload; placed inside the install folder
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SanCorder.Setup
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            var a = new HashSet<string>(args.Select(x => x.ToLowerInvariant()));
            bool quiet = a.Contains("/quiet") || a.Contains("/s");
            bool uninstall = a.Contains("/uninstall") || !Installer.HasPayload;
            string from = args.FirstOrDefault(x => x.StartsWith("/from:", StringComparison.OrdinalIgnoreCase));
            string extract = args.FirstOrDefault(x => x.StartsWith("/extract:", StringComparison.OrdinalIgnoreCase));
            string dir = from != null ? from.Substring(6).Trim('"') : Installer.DefaultDir;

            if (uninstall)
            {
                // an exe cannot delete its own folder: run from a temp copy
                string self = Assembly.GetExecutingAssembly().Location;
                if (from == null)
                {
                    string own = Path.GetDirectoryName(self);
                    if (Directory.Exists(Path.Combine(own, "ui")) || File.Exists(Path.Combine(own, "SanCorder.exe"))) dir = own;
                    string tmp = Path.Combine(Path.GetTempPath(), "SanCorder-uninstall-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".exe");
                    File.Copy(self, tmp, true);
                    Process.Start(new ProcessStartInfo(tmp, "/uninstall \"/from:" + dir + "\"" + (quiet ? " /quiet" : "")) { UseShellExecute = false });
                    return 0;
                }
                if (quiet) { Installer.Uninstall(dir, false, null); Installer.ScheduleSelfDelete(self); return 0; }
            }
            else if (extract != null)
            {
                // portable copy: unpack only, no shortcuts, registry or closing a running app
                try { Installer.Extract(extract.Substring(9).Trim('"'), null); return 0; }
                catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
            }
            else if (quiet)
            {
                try { Installer.Install(dir, a.Contains("/desktop"), null); return 0; }
                catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SetupForm(uninstall, dir));
            if (uninstall) Installer.ScheduleSelfDelete(Assembly.GetExecutingAssembly().Location);
            return 0;
        }
    }

    // ------------------------------------------------------------------ strings
    internal static class S
    {
        private static readonly string Lang = Detect();

        private static string Detect()
        {
            foreach (var c in new[] { CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture })
                if (c.TwoLetterISOLanguageName == "tr" || c.TwoLetterISOLanguageName == "es") return c.TwoLetterISOLanguageName;
            return "en";
        }

        private static readonly Dictionary<string, string[]> D = new Dictionary<string, string[]>
        {
            //                    tr                                   en                                      es
            { "version",    new[] { "Sürüm {0}",                        "Version {0}",                          "Versión {0}" } },
            { "location",   new[] { "Konum",                            "Location",                             "Ubicación" } },
            { "change",     new[] { "Değiştir",                         "Change",                               "Cambiar" } },
            { "desktop",    new[] { "Masaüstüne kısayol koy",            "Add a desktop shortcut",               "Crear acceso directo en el escritorio" } },
            { "install",    new[] { "Kur",                              "Install",                              "Instalar" } },
            { "update",     new[] { "Güncelle",                         "Update",                               "Actualizar" } },
            { "cancel",     new[] { "Vazgeç",                           "Cancel",                               "Cancelar" } },
            { "installing", new[] { "Kuruluyor",                        "Installing",                           "Instalando" } },
            { "closing",    new[] { "SanCorder kapatılıyor",            "Closing SanCorder",                    "Cerrando SanCorder" } },
            { "done",       new[] { "SanCorder kuruldu.",               "SanCorder is installed.",              "SanCorder está instalado." } },
            { "launch",     new[] { "Başlat",                           "Open SanCorder",                       "Abrir SanCorder" } },
            { "close",      new[] { "Kapat",                            "Close",                                "Cerrar" } },
            { "failed",     new[] { "Kurulum tamamlanamadı: {0}",        "Setup couldn't finish: {0}",           "No se pudo completar la instalación: {0}" } },
            { "running",    new[] { "Açıksa SanCorder kapatılıp güncellenecek.", "If SanCorder is open, it will be closed and updated.", "Si SanCorder está abierto, se cerrará y se actualizará." } },
            { "webview",    new[] { "SanCorder'ın çalışması için Microsoft Edge WebView2 gerekli; bu bilgisayarda bulunamadı.", "SanCorder needs Microsoft Edge WebView2, which isn't on this PC.", "SanCorder necesita Microsoft Edge WebView2, que no está en este equipo." } },
            { "getwebview", new[] { "WebView2'yi indir",                "Get WebView2",                         "Descargar WebView2" } },
            { "unTitle",    new[] { "SanCorder'ı kaldır",               "Uninstall SanCorder",                  "Desinstalar SanCorder" } },
            { "unText",     new[] { "Uygulama bu bilgisayardan kaldırılacak. Dışa aktardığın videolar ve ekran görüntüleri yerinde kalır.", "The app will be removed from this PC. Videos and screenshots you exported stay where they are.", "La aplicación se quitará de este equipo. Los vídeos y capturas que exportaste se quedan donde están." } },
            { "unData",     new[] { "Taslakları ve ayarları da sil",     "Also delete drafts and settings",      "Eliminar también borradores y ajustes" } },
            { "remove",     new[] { "Kaldır",                           "Uninstall",                            "Desinstalar" } },
            { "removing",   new[] { "Kaldırılıyor",                     "Uninstalling",                         "Desinstalando" } },
            { "removed",    new[] { "SanCorder kaldırıldı.",            "SanCorder has been uninstalled.",      "SanCorder se ha desinstalado." } },
        };

        public static string T(string key, params object[] args)
        {
            string[] v;
            if (!D.TryGetValue(key, out v)) return key;
            string s = v[Lang == "tr" ? 0 : Lang == "es" ? 2 : 1];
            return args.Length > 0 ? string.Format(s, args) : s;
        }
    }

    // ------------------------------------------------------------------ install logic
    internal static class Installer
    {
        public const string AppName = "SanCorder";
        public const string ExeName = "SanCorder.exe";
        public const string UninstallerName = "Uninstall SanCorder.exe";
        private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SanCorder";
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static string Version
        {
            get
            {
                var a = Assembly.GetExecutingAssembly().GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false);
                return a.Length > 0 ? ((AssemblyInformationalVersionAttribute)a[0]).InformationalVersion : "0.0.0";
            }
        }

        public static bool HasPayload { get { return Assembly.GetExecutingAssembly().GetManifestResourceInfo("payload.zip") != null; } }

        public static string DefaultDir
        {
            get
            {
                using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey))
                {
                    var loc = k == null ? null : k.GetValue("InstallLocation") as string;
                    if (!string.IsNullOrEmpty(loc)) return loc;
                }
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName);
            }
        }

        public static bool IsInstalled { get { return File.Exists(Path.Combine(DefaultDir, ExeName)); } }

        public static bool WebView2Present()
        {
            const string guid = "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
            string[] paths =
            {
                @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\" + guid,
                @"SOFTWARE\Microsoft\EdgeUpdate\Clients\" + guid,
            };
            foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
                foreach (var p in paths)
                    using (var k = root.OpenSubKey(p))
                    {
                        var pv = k == null ? null : k.GetValue("pv") as string;
                        if (!string.IsNullOrEmpty(pv) && pv != "0.0.0.0") return true;
                    }
            return false;
        }

        /// <summary>Closes a running SanCorder (it lives in the tray) so its files can be replaced.</summary>
        public static void StopRunning()
        {
            var running = Process.GetProcessesByName("SanCorder");
            if (running.Length == 0) return;
            // ask politely first: the app saves its library and settings, and finishes a recording, on this signal
            try { using (var ev = EventWaitHandle.OpenExisting(@"Local\SanCorder.Exit")) ev.Set(); } catch { }
            foreach (var p in running)
            {
                try { if (!p.WaitForExit(8000)) { p.Kill(); p.WaitForExit(4000); } }
                catch { }
            }
            Thread.Sleep(300);
        }

        public static void Install(string dir, bool desktop, Action<double, string> progress)
        {
            Action<double, string> report = progress ?? delegate { };
            report(0, S.T("closing"));
            StopRunning();

            report(0.02, S.T("installing"));
            // an update replaces the program files; drafts and settings live in AppData and are untouched
            if (Directory.Exists(dir))
            {
                if (Directory.EnumerateFileSystemEntries(dir).Any() && !File.Exists(Path.Combine(dir, ExeName)))
                    throw new IOException(dir + " is not empty");
                ClearFolder(dir);
            }
            Extract(dir, report);
            Finish(dir, desktop);
            report(1, S.T("done"));
        }

        public static void Extract(string dir, Action<double, string> progress)
        {
            Action<double, string> report = progress ?? delegate { };
            Directory.CreateDirectory(dir);
            using (var res = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
            using (var zip = new ZipArchive(res, ZipArchiveMode.Read))
            {
                long total = Math.Max(1, zip.Entries.Sum(e => e.Length)), done = 0;
                string full = Path.GetFullPath(dir) + Path.DirectorySeparatorChar;
                foreach (var e in zip.Entries)
                {
                    string target = Path.GetFullPath(Path.Combine(dir, e.FullName));
                    if (!target.StartsWith(full, StringComparison.OrdinalIgnoreCase)) continue; // no path escapes
                    if (e.FullName.EndsWith("/")) { Directory.CreateDirectory(target); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    using (var src = e.Open())
                    using (var dst = File.Create(target))
                    {
                        var buf = new byte[1 << 16];
                        int n;
                        while ((n = src.Read(buf, 0, buf.Length)) > 0)
                        {
                            dst.Write(buf, 0, n);
                            done += n;
                            report(0.03 + 0.9 * done / total, S.T("installing"));
                        }
                    }
                }
            }
        }

        private static void Finish(string dir, bool desktop)
        {
            string exe = Path.Combine(dir, ExeName);
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            Shortcut(Path.Combine(programs, AppName + ".lnk"), exe, dir);
            string desk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk");
            if (desktop) Shortcut(desk, exe, dir);

            long size = new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
            using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", AppName);
                k.SetValue("DisplayVersion", Version);
                k.SetValue("Publisher", AppName);
                k.SetValue("DisplayIcon", exe + ",0");
                k.SetValue("InstallLocation", dir);
                k.SetValue("UninstallString", "\"" + Path.Combine(dir, UninstallerName) + "\"");
                k.SetValue("QuietUninstallString", "\"" + Path.Combine(dir, UninstallerName) + "\" /quiet");
                k.SetValue("EstimatedSize", (int)(size / 1024), RegistryValueKind.DWord);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
            }
        }

        public static void Uninstall(string dir, bool deleteData, Action<double, string> progress)
        {
            Action<double, string> report = progress ?? delegate { };
            report(0.05, S.T("closing"));
            StopRunning();
            report(0.3, S.T("removing"));
            TryDelete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk"));
            TryDelete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk"));
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                if (k != null && k.GetValue(AppName) != null) k.DeleteValue(AppName, false);
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);

            // only remove a folder that really is a SanCorder install
            if (Directory.Exists(dir) && File.Exists(Path.Combine(dir, ExeName)))
                for (int i = 0; i < 10; i++) { try { Directory.Delete(dir, true); break; } catch { Thread.Sleep(400); } }
            report(0.8, S.T("removing"));

            if (deleteData)
            {
                foreach (var sf in new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData })
                {
                    string d = Path.Combine(Environment.GetFolderPath(sf), AppName);
                    try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch { }
                }
            }
            report(1, S.T("removed"));
        }

        private static void ClearFolder(string dir)
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    foreach (var f in Directory.GetFiles(dir)) File.Delete(f);
                    foreach (var d in Directory.GetDirectories(dir)) Directory.Delete(d, true);
                    return;
                }
                catch { Thread.Sleep(500); }
            }
            throw new IOException(dir);
        }

        private static void TryDelete(string f) { try { if (File.Exists(f)) File.Delete(f); } catch { } }

        private static void Shortcut(string lnk, string target, string workDir)
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            dynamic shell = Activator.CreateInstance(t);
            try
            {
                dynamic s = shell.CreateShortcut(lnk);
                s.TargetPath = target;
                s.WorkingDirectory = workDir;
                s.IconLocation = target + ",0";
                s.Description = AppName;
                s.Save();
                Marshal.FinalReleaseComObject(s);
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }

        /// <summary>The temp copy of the uninstaller removes itself a moment after it exits.</summary>
        public static void ScheduleSelfDelete(string self)
        {
            if (!self.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                Process.Start(new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 3 > nul & del /f /q \"" + self + "\"")
                { CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, UseShellExecute = false });
            }
            catch { }
        }
    }
}
