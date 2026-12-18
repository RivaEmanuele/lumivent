using System.Globalization;
using System.Security.Principal;
using Lumivent.Core.Fans;
using Lumivent.Core.Hardware;
using Lumivent.Core.Lighting;
using Lumivent.Core.SystemTools;

// Lumivent CLI
//   lumivent status                         stato: diritti, conflitti, OpenRGB
//   lumivent sensors                        temperature, RPM e stato PWM (sola lettura)
//   lumivent devices [--stop-conflicts]     dispositivi RGB rilevati da OpenRGB
//   lumivent color RRGGBB [--device N] [--stop-conflicts]   colore fisso
//   lumivent test [--stop-conflicts]        test completo Fase 1 (status + sensors + devices)
// Ventole (Fase 2):
//   lumivent fan-config [--force] [--include-gpu]   crea la configurazione (tutte le ventole disattivate)
//   lumivent fans                           elenco ventole configurate con stato e calibrazione
//   lumivent calibrate N [--yes]            misura la ventola N (1-2 minuti), poi la restituisce al BIOS
//   lumivent fan-enable N | fan-disable N   attiva/disattiva il controllo di Lumivent sulla ventola N
//   lumivent fan-run [--seconds S]          applica le curve in primo piano (Ctrl+C = tutto torna al BIOS)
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
        case "fan-config": RequireAdmin(); FanConfigCmd(); break;
        case "fans": RequireAdmin(); FansCmd(); break;
        case "calibrate": RequireAdmin(); await CalibrateCmd(); break;
        case "fan-enable": RequireAdmin(); FanEnableCmd(true); break;
        case "fan-disable": RequireAdmin(); FanEnableCmd(false); break;
        case "fan-run": RequireAdmin(); await FanRunCmd(); break;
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
    string hex = Positional(1)
                 ?? throw new ArgumentException("uso: lumivent color RRGGBB [--device N]");
    hex = hex.TrimStart('#');
    if (hex.Length != 6 || !int.TryParse(hex, NumberStyles.HexNumber, null, out int rgb))
        throw new ArgumentException($"colore non valido: {hex} (formato RRGGBB, es. FF0000)");
    using var lc = await ConnectLighting();
    int n = lc.SetStaticColor((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, onlyDevice);
    Out($"Colore #{hex.ToUpperInvariant()} applicato a {n} dispositivi.");
}

// ---------------------------------------------------------------------------------
// Ventole (Fase 2)

string? Positional(int index)
{
    var valueOptions = new HashSet<string> { "--report", "--device", "--seconds" };
    var list = new List<string>();
    for (int i = 0; i < argList.Count; i++)
    {
        if (valueOptions.Contains(argList[i])) { i++; continue; }
        if (!argList[i].StartsWith("--")) list.Add(argList[i]);
    }
    return index < list.Count ? list[index] : null;
}

LumiventConfig LoadConfigOrThrow() =>
    ConfigStore.TryLoad() ?? throw new InvalidOperationException(
        $"configurazione assente: esegui prima 'lumivent fan-config' ({ConfigStore.DefaultPath})");

(int Index, FanProfile Fan) PickFan(LumiventConfig cfg)
{
    string raw = Positional(1) ?? throw new ArgumentException($"indica il numero della ventola (1-{cfg.Fans.Count}, vedi 'lumivent fans')");
    if (!int.TryParse(raw, out int n) || n < 1 || n > cfg.Fans.Count)
        throw new ArgumentException($"numero ventola non valido: {raw} (1-{cfg.Fans.Count})");
    return (n, cfg.Fans[n - 1]);
}

static string? FindTemp(IReadOnlyList<SensorReading> r, string name) =>
    r.FirstOrDefault(x => x.Kind == ReadingKind.Temperature && x.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase))?.Id;

SensorHub OpenHub()
{
    var hub = new SensorHub();
    hub.Update(); Thread.Sleep(800); hub.Update();
    if (hub.SuperIoName == null)
        Out("ATTENZIONE: chip ventole non rilevato (PawnIO installato e attivo?).");
    return hub;
}

void FanConfigCmd()
{
    if (File.Exists(ConfigStore.DefaultPath) && !argList.Contains("--force"))
        throw new InvalidOperationException($"la configurazione esiste gia' ({ConfigStore.DefaultPath}); usa --force per ricrearla (perdi calibrazioni e curve)");
    using var hub = OpenHub();
    var readings = hub.Read();
    string? cpu = FindTemp(readings, "Core (Tctl");
    string? gpu = FindTemp(readings, "GPU Core");
    var cfg = DefaultConfig.Create(new LhmFanHardware(hub), cpu, gpu != null ? [gpu] : [], argList.Contains("--include-gpu"));
    ConfigStore.Save(cfg);
    Out($"Configurazione creata: {ConfigStore.DefaultPath}");
    Out($"Sensore CPU: {cpu ?? "NON TROVATO"}  |  sorveglianza critica: {string.Join(", ", cfg.Safety.CriticalSensorIds)}");
    Out("Tutte le ventole sono DISATTIVATE (restano al BIOS). Passi successivi: 'lumivent fans', 'lumivent calibrate N', 'lumivent fan-enable N'.");
    Out();
    PrintFans(cfg, new LhmFanHardware(hub));
}

void FansCmd()
{
    var cfg = LoadConfigOrThrow();
    using var hub = OpenHub();
    PrintFans(cfg, new LhmFanHardware(hub));
}

void PrintFans(LumiventConfig cfg, IFanHardware hw)
{
    Out("=== Ventole ===");
    for (int i = 0; i < cfg.Fans.Count; i++)
    {
        var f = cfg.Fans[i];
        var ch = hw.Channels.FirstOrDefault(c => c.ControlId == f.ControlId);
        string rpm = ch?.RpmSensorId is { } id && hw.ReadRpm(id) is { } r ? $"{r:0} RPM" : "n/d";
        string cal = f.Calibration is { } c
            ? $"calibrata: max {c.MaxRpm:0} RPM, si ferma a {(c.StopDuty is { } s ? $"{s:0}%" : "mai")}, minimo usato {f.EffectiveMinDuty:0}%"
            : "non calibrata";
        Out($"[{i + 1}] {(f.Enabled ? "ATTIVA " : "spenta ")} {f.Name,-45} {rpm,10}  {cal}{(ch == null ? "  [NON TROVATA SUL CHIP]" : "")}");
    }
    Out();
}

async Task CalibrateCmd()
{
    var cfg = LoadConfigOrThrow();
    var (n, fan) = PickFan(cfg);
    using var hub = OpenHub();
    var hw = new LhmFanHardware(hub);
    var ch = hw.Channels.FirstOrDefault(c => c.ControlId == fan.ControlId)
             ?? throw new InvalidOperationException($"ventola {n} non trovata sul chip");

    Out($"Calibrazione di [{n}] {fan.Name}");
    Out("La ventola andra' al 100 %, poi scendera' fino a FERMARSI per qualche secondo, poi ripartira'.");
    Out($"Durata 1-2 minuti. Si interrompe da sola se CPU/GPU superano {cfg.Safety.CalibrationAbortTemperature:0} °C. Ctrl+C per annullare.");
    if (!argList.Contains("--yes"))
    {
        Console.Write("Procedere? (s/N) ");
        if (!string.Equals(Console.ReadLine()?.Trim(), "s", StringComparison.OrdinalIgnoreCase)) { Out("Annullato."); return; }
    }

    using var cts = new CancellationTokenSource();
    ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; cts.Cancel(); };
    Console.CancelKeyPress += onCancel;
    try
    {
        var watch = cfg.Safety.CriticalSensorIds.Concat(fan.SourceSensorIds).Distinct().ToList();
        var cal = new FanCalibrator(hw, cfg.Safety, watch);
        var result = await cal.RunAsync(ch, new Progress<string>(s => Out(s)), cts.Token);
        // Progress<T> riporta in modo asincrono: breve attesa per non mescolare l'output.
        await Task.Delay(200);
        fan.Calibration = result;
        ConfigStore.Save(cfg);
        Out($"Risultato salvato. Minimo che Lumivent usera' per questa ventola: {fan.EffectiveMinDuty:0} %.");
    }
    catch (OperationCanceledException)
    {
        Out("Calibrazione annullata: ventola restituita al BIOS, nulla salvato.");
    }
    finally
    {
        Console.CancelKeyPress -= onCancel;
    }
}

void FanEnableCmd(bool enable)
{
    var cfg = LoadConfigOrThrow();
    var (n, fan) = PickFan(cfg);
    if (enable && fan.Calibration is null)
        throw new InvalidOperationException($"la ventola {n} non e' calibrata: esegui prima 'lumivent calibrate {n}'");
    if (enable && fan.SourceSensorIds.Count == 0)
        throw new InvalidOperationException($"la ventola {n} non ha un sensore di temperatura nella configurazione");
    fan.Enabled = enable;
    ConfigStore.Save(cfg);
    Out($"[{n}] {fan.Name}: {(enable ? "controllata da Lumivent" : "restituita al BIOS")}.");
}

async Task FanRunCmd()
{
    var cfg = LoadConfigOrThrow();
    int seconds = int.TryParse(GetOption("--seconds"), out var s) && s > 0 ? s : 0;
    using var hub = OpenHub();
    var hw = new LhmFanHardware(hub);
    using var ctl = new FanController(hw, cfg);
    if (ctl.ManagedCount == 0) { Out("Nessuna ventola attiva: usa 'lumivent fan-enable N'."); return; }

    using var cts = new CancellationTokenSource();
    if (seconds > 0) cts.CancelAfter(TimeSpan.FromSeconds(seconds));
    ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; cts.Cancel(); };
    EventHandler onExit = (_, _) => ctl.ReleaseAll();
    Console.CancelKeyPress += onCancel;
    AppDomain.CurrentDomain.ProcessExit += onExit;
    Out($"Controllo attivo su {ctl.ManagedCount} ventole{(seconds > 0 ? $" per {seconds} s" : "")}. Ctrl+C per fermare.");
    try
    {
        int tick = 0;
        while (!cts.IsCancellationRequested)
        {
            var st = ctl.Tick();
            if (tick++ % 2 == 0)
            {
                Out($"{DateTime.Now:HH:mm:ss}{(ctl.CriticalActive ? "  *** TEMPERATURA CRITICA ***" : "")}");
                foreach (var f in st)
                    Out($"   {f.Name,-40} {f.State,-10} {f.Temperature,5:0.0} °C  obiettivo {f.TargetDuty,4:0}%  applicato {f.AppliedDuty,4:0}%  {f.Rpm,5:0} RPM  {f.Message}");
            }
            try { await Task.Delay(1000, cts.Token); } catch (OperationCanceledException) { }
        }
    }
    finally
    {
        ctl.ReleaseAll();
        Console.CancelKeyPress -= onCancel;
        AppDomain.CurrentDomain.ProcessExit -= onExit;
        Out("Tutte le ventole restituite al BIOS.");
    }
}
