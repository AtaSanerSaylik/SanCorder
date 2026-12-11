using System.Collections.Generic;

namespace SanCorder.Core;

/// <summary>Native-side strings (tray menu, on-screen notices). The web UI has its own dictionary.</summary>
public static class Loc
{
    public static string Lang { get; set; } = "en";

    private static readonly Dictionary<string, string[]> S = new()
    {
        //                          tr                                   en                               es
        ["recording"]      = new[] { "SanCorder kaydediyor",              "SanCorder is recording",        "SanCorder está grabando" },
        ["stopped"]        = new[] { "SanCorder kaydı durdurdu",          "SanCorder stopped recording",   "SanCorder dejó de grabar" },
        ["sub.replay"]     = new[] { "Anlık tekrar",                      "Instant replay",                "Repetición instantánea" },
        ["sub.record"]     = new[] { "Ekran kaydı",                       "Screen recording",              "Grabación de pantalla" },
        ["clipSaved"]      = new[] { "Klip kaydedildi",                   "Clip saved",                    "Clip guardado" },
        ["clipSaving"]     = new[] { "Klip hazırlanıyor",                 "Saving clip",                   "Guardando clip" },
        ["lastN"]          = new[] { "Son {0}",                           "Last {0}",                      "Últimos {0}" },
        ["screenshot"]     = new[] { "Ekran görüntüsü alındı",            "Screenshot taken",              "Captura tomada" },
        ["failed"]         = new[] { "Kayıt başlatılamadı",               "Couldn't start recording",      "No se pudo grabar" },
        ["noBuffer"]       = new[] { "Anlık tekrar kapalı",               "Instant replay is off",         "Repetición desactivada" },
        ["notOpen"]        = new[] { "{0} açık değil",                    "{0} isn't open",                "{0} no está abierto" },
        ["noSource"]       = new[] { "Önce bir oyun ya da uygulama seç",  "Pick a game or app first",      "Elige primero un juego o una aplicación" },
        ["replayOn"]       = new[] { "Anlık tekrar açık",                 "Instant replay on",             "Repetición activa" },
        ["replayOff"]      = new[] { "Anlık tekrar kapandı",              "Instant replay off",            "Repetición desactivada" },
        ["replayOffSub"]   = new[] { "Arka planda kayıt yapılmıyor",      "Nothing is captured in the background", "No se captura nada en segundo plano" },
        ["waitingFor"]     = new[] { "{0} açılınca başlar",               "Starts when {0} opens",         "Empieza cuando se abra {0}" },
        ["stillOn"]        = new[] { "{0} · anlık tekrar açık kalıyor",   "{0} · instant replay stays on", "{0} · la repetición sigue activa" },
        ["exported"]       = new[] { "Dışa aktarıldı",                    "Exported",                      "Exportado" },
        ["tray.replayOn"]  = new[] { "Anlık tekrarı aç",                  "Turn instant replay on",        "Activar la repetición" },
        ["tray.replayOff"] = new[] { "Anlık tekrarı kapat",               "Turn instant replay off",       "Desactivar la repetición" },
        ["tray.open"]      = new[] { "SanCorder'ı aç",                    "Open SanCorder",                "Abrir SanCorder" },
        ["tray.save"]      = new[] { "Klibi kaydet",                      "Save clip",                     "Guardar clip" },
        ["tray.record"]    = new[] { "Kaydı başlat",                      "Start recording",               "Iniciar grabación" },
        ["tray.stop"]      = new[] { "Kaydı durdur",                      "Stop recording",                "Detener grabación" },
        ["tray.shot"]      = new[] { "Ekran görüntüsü",                   "Screenshot",                    "Captura" },
        ["tray.exit"]      = new[] { "Çıkış",                             "Quit",                          "Salir" },
        ["tray.idle"]      = new[] { "Hazır",                             "Ready",                         "Listo" },
        ["min"]            = new[] { "{0} dk",                            "{0} min",                       "{0} min" },
        ["sec"]            = new[] { "{0} sn",                            "{0} s",                         "{0} s" },
    };

    public static string T(string key, params object[] args)
    {
        if (!S.TryGetValue(key, out var arr)) return key;
        var i = Lang switch { "tr" => 0, "es" => 2, _ => 1 };
        var s = arr[i];
        return args.Length > 0 ? string.Format(s, args) : s;
    }

    public static string Duration(double seconds)
    {
        if (seconds >= 60 && seconds % 60 < 1) return T("min", (int)(seconds / 60));
        if (seconds >= 60) return T("min", (seconds / 60).ToString("0.#"));
        return T("sec", (int)seconds);
    }
}
