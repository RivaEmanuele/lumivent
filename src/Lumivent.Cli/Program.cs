using System.Globalization;
using System.Security.Principal;
using Lumivent.Core.Hardware;
using Lumivent.Core.Lighting;
using Lumivent.Core.SystemTools;

// Lumivent CLI - strumento di test della Fase 1
//   lumivent status                         stato: diritti, conflitti, OpenRGB
//   lumivent sensors                        temperature, RPM e stato PWM (sola lettura)
//   lumivent devices [--stop-conflicts]     dispositivi RGB rilevati da OpenRGB
//   lumivent color RRGGBB [--device N] [--stop-conflicts]   colore fisso
//   lumivent test [--stop-conflicts]        test completo Fase 1 (status + sensors + devices)
// Opzioni: --keep-server lascia OpenRGB in esecuzione alla fine; --report FILE salva l'output.

CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("it-IT");
var argList = args.ToList();
string command = argList.FirstOrDefault(a => !a.StartsWith("--"))?.ToLowerInvariant() ?? "test";
bool stopConflicts = argList.Contains("--stop-conflicts");
bool keepServer = argList.Contains("--keep-server");
string? reportPath = GetOption("--report");
int? onlyDevice = int.TryParse(GetOption("--device"), out var dv) ? dv : null;

var report = new StringWriter();
void Out(string s = "") { Console.WriteLine(s); report.WriteLine(s); }

int exitCode = 0;
ConflictGuard? guard = null;
OpenRgbServerHost? host = null;
try
{
    switch (command)
    {
        case "status": Status(); break;
        case "sensors": RequireAdmin(); Sensors(); break;
        case "devices": RequireAdmin(); await Devices(); break;
        case "color": RequireAdmin(); await SetColor(); break;
        case "test": RequireAdmin(); Status(); Sensors(); await Devices(); break;
        default: Out($"Comando sconosciuto: {command}"); exitCode = 2; break;
    }
}
catch (Exception ex)
{
    Out($"ERRORE: {ex.Message}");
    exitCode = 1;
}
finally
{
    if (host != null && !keepServer) { host.Stop(); Out("OpenRGB server chiuso."); }
    if (guard != null) { guard.Restore(); Out("Programmi in conflitto ripristinati (GCC / servizio Corsair)."); }
    if (reportPath != null) File.WriteAllText(reportPath, report.ToString());
}
return exitCode;

// ---------------------------------------------------------------------------------

string? GetOption(string name)
{
    int i = argList.IndexOf(name);
    return i >= 0 && i + 1 < argList.Count ? argList[i + 1] : null;
}

void RequireAdmin()
{
    using var id = WindowsIdentity.GetCurrent();
    if (!new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator))
        throw new InvalidOperationException("servono i diritti di amministratore (avvia da un terminale amministratore).");
}

void Status()
{
    using var id = WindowsIdentity.GetCurrent();
    Out($"=== Stato Lumivent - {DateTime.Now:yyyy-MM-dd HH:mm} ===");
    Out($"Amministratore: {new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator)}");
    var conflicts = ConflictGuard.Detect();
    Out("Programmi in conflitto sullo SMBus: " + (conflicts.Count == 0 ? "nessuno" : string.Join(", ", conflicts)));
    Out("OpenRGB.exe: " + (OpenRgbServerHost.Locate() ?? "NON TROVATO (imposta LUMIVENT_OPENRGB o copia la cartella 'openrgb' accanto a lumivent.exe)"));
    Out($"Server OpenRGB gia' attivo sulla porta {OpenRgbServerHost.DefaultPort}: {OpenRgbServerHost.IsPortOpen(OpenRgbServerHost.DefaultPort)}");
    Out();
}

void Sensors()
{
    Out("=== Sensori (sola lettura) ===");
    using var hub = new SensorHub();
    hub.Update(); Thread.Sleep(800); hub.Update();
    Out($"Chip ventole: {hub.SuperIoName ?? "non rilevato (PawnIO installato?)"}");
    foreach (var g in hub.Read().GroupBy(r => r.Hardware))
    {
        Out($"[{g.Key}]");
        foreach (var r in g.OrderBy(r => r.Kind).ThenBy(r => r.Name))
        {
            string v = r.Value is null ? "n/d" : r.Kind switch
            {
                ReadingKind.Temperature => $"{r.Value:0.0} °C",
                ReadingKind.FanRpm => $"{r.Value:0} RPM",
                _ => $"{r.Value:0} %",
            };
            string tag = r.Kind == ReadingKind.FanControl ? (r.Controllable ? "  [controllabile]" : "") : "";
            Out($"   {Label(r.Kind),-12} {r.Name,-28} {v}{tag}");
        }
    }
    Out();
}

static string Label(ReadingKind k) => k switch
{
    ReadingKind.Temperature => "Temperatura",
    ReadingKind.FanRpm => "Ventola",
    _ => "PWM",
};

async Task<LightingController> ConnectLighting()
{
    if (stopConflicts)
    {
        var c = ConflictGuard.Detect();
        if (c.Count > 0)
        {
            Out("Fermo temporaneamente: " + string.Join(", ", c));
            guard = new ConflictGuard();
            guard.StopConflicts();
        }
    }
    else if (ConflictGuard.Detect().Count > 0)
    {
        Out("ATTENZIONE: GCC o il servizio Corsair sono attivi: la RAM potrebbe non essere rilevata. Usa --stop-conflicts.");
    }

    var exe = OpenRgbServerHost.Locate() ?? throw new FileNotFoundException("OpenRGB.exe non trovato");
    host = new OpenRgbServerHost(exe);
    Out("Avvio server OpenRGB...");
    await host.StartAsync(TimeSpan.FromSeconds(30));
    var lc = new LightingController();
    int n = await lc.WaitForDetectionAsync(TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(3));
    Out($"Connesso (protocollo SDK v{lc.ProtocolVersion}), dispositivi rilevati: {n}");
    return lc;
}

async Task Devices()
{
    Out("=== Dispositivi RGB ===");
    using var lc = await ConnectLighting();
    foreach (var d in lc.GetDevices())
    {
        Out($"[{d.Index}] {d.Name}  ({d.Type}, {d.Vendor}) - {d.LedCount} LED, modo attuale: {d.ActiveMode}");
        Out($"      Zone: {string.Join("; ", d.Zones)}");
        Out($"      Modi: {string.Join(", ", d.Modes)}");
    }
    Out();
}

async Task SetColor()
{
    string hex = argList.Where(a => !a.StartsWith("--")).Skip(1).FirstOrDefault()
                 ?? throw new ArgumentException("uso: lumivent color RRGGBB [--device N]");
    hex = hex.TrimStart('#');
    if (hex.Length != 6 || !int.TryParse(hex, NumberStyles.HexNumber, null, out int rgb))
        throw new ArgumentException($"colore non valido: {hex} (formato RRGGBB, es. FF0000)");
    using var lc = await ConnectLighting();
    int n = lc.SetStaticColor((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, onlyDevice);
    Out($"Colore #{hex.ToUpperInvariant()} applicato a {n} dispositivi.");
}
