using Lumivent.Core.Fans;
using Lumivent.Core.Hardware;
using Lumivent.Core.Ipc;
using Lumivent.Core.Lighting;

namespace Lumivent.Service;

/// <summary>
/// Ciclo principale del servizio: avvia OpenRGB in modalita' server e lo riavvia se si chiude,
/// regola le ventole attive secondo %ProgramData%\Lumivent\config.json, pubblica lo stato per l'app
/// e ricarica la configurazione su richiesta. Alla chiusura, anche per errore, le ventole tornano al BIOS.
/// </summary>
public sealed class Worker(ServiceState state, ILogger<Worker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LogInterval = TimeSpan.FromSeconds(30);

    private FanController? _fans;
    private string _fanControlText = "";
    private IReadOnlyList<string> _lightingDevices = [];

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var exe = OpenRgbServerHost.Locate();
        using var host = exe != null ? new OpenRgbServerHost(exe) : null;
        if (host == null) logger.LogWarning("OpenRGB.exe non trovato: luci disattivate");

        using var sensors = new SensorHub();
        logger.LogInformation("Lumivent avviato. Chip ventole: {Chip}", sensors.SuperIoName ?? "non rilevato");

        LoadFans(sensors);
        var lastLog = DateTime.MinValue;
        FanState?[] lastStates = [];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (host != null && !host.IsRunning)
                    await StartLightingAsync(host, ct);

                if (state.TakeReloadRequest())
                {
                    LoadFans(sensors);
                    lastStates = [];
                }

                IReadOnlyList<FanStatus> status = [];
                if (_fans != null)
                {
                    status = _fans.Tick();
                    var states = status.Select(s => (FanState?)s.State).ToArray();
                    for (int i = 0; i < status.Count; i++)
                    {
                        if (i < lastStates.Length && lastStates[i] == states[i]) continue;
                        var s = status[i];
                        var level = s.State is FanState.Auto ? LogLevel.Information : LogLevel.Warning;
                        logger.Log(level, "Ventola {Name}: {State} {Message}", s.Name, s.State, s.Message);
                    }
                    lastStates = states;
                }
                else
                {
                    sensors.Update();
                }

                var readings = sensors.Read();
                float? cpu = Temp(readings, "Core (Tctl"), gpu = Temp(readings, "GPU Core");
                state.Snapshot = new StatusSnapshot(DateTime.UtcNow, cpu, gpu, _fans?.CriticalActive ?? false,
                    status, _fanControlText, host?.IsRunning ?? false, _lightingDevices);

                if (DateTime.UtcNow - lastLog >= LogInterval)
                {
                    lastLog = DateTime.UtcNow;
                    string fanText = status.Count > 0
                        ? string.Join(", ", status.Select(s => $"{s.Name}={s.AppliedDuty:0}%/{s.Rpm:0}rpm"))
                        : string.Join(", ", readings.Where(x => x.Kind == ReadingKind.FanRpm && x.Value > 0).Select(x => $"{x.Name}={x.Value:0}"));
                    logger.LogInformation("CPU {Cpu:0.0} °C | Ventole: {Fans}", cpu, fanText);
                }

                await Task.Delay(Interval, ct);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            _fans?.Dispose();
            logger.LogInformation("Lumivent fermato: ventole restituite al BIOS");
        }
    }

    private static float? Temp(IReadOnlyList<SensorReading> r, string prefix) =>
        r.FirstOrDefault(x => x.Kind == ReadingKind.Temperature && x.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?.Value;

    private async Task StartLightingAsync(OpenRgbServerHost host, CancellationToken ct)
    {
        try
        {
            logger.LogInformation("Avvio server OpenRGB");
            await host.StartAsync(TimeSpan.FromSeconds(30), ct);
            await state.LightingLock.WaitAsync(ct);
            try
            {
                using var lc = new LightingController();
                await lc.WaitForDetectionAsync(TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(3), ct);
                _lightingDevices = lc.GetDevices().Select(d => $"[{d.Index}] {d.Name}").ToList();
                logger.LogInformation("Dispositivi RGB: {Devices}", string.Join(", ", _lightingDevices));
            }
            finally { state.LightingLock.Release(); }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Avvio OpenRGB fallito, nuovo tentativo tra poco");
        }
    }

    /// <summary>(Ri)carica la configurazione. Prima di tutto restituisce al BIOS le ventole controllate finora.</summary>
    private void LoadFans(SensorHub sensors)
    {
        _fans?.Dispose();
        _fans = null;
        try
        {
            var cfg = ConfigStore.TryLoad();
            if (cfg == null)
            {
                _fanControlText = "nessuna configurazione: ventole al BIOS";
                logger.LogInformation("Nessuna configurazione ventole ({Path}): ventole lasciate al BIOS", ConfigStore.DefaultPath);
                return;
            }
            var ctl = new FanController(new LhmFanHardware(sensors), cfg);
            if (ctl.ManagedCount == 0)
            {
                ctl.Dispose();
                _fanControlText = "nessuna ventola attiva: ventole al BIOS";
                logger.LogInformation("Nessuna ventola attiva nella configurazione: ventole lasciate al BIOS");
                return;
            }
            _fans = ctl;
            _fanControlText = $"{ctl.ManagedCount} ventole controllate da Lumivent";
            logger.LogInformation("Controllo ventole attivo su {Count} ventole", ctl.ManagedCount);
        }
        catch (Exception ex)
        {
            _fanControlText = "configurazione non valida: ventole al BIOS (" + ex.Message + ")";
            logger.LogError(ex, "Configurazione ventole non valida: ventole lasciate al BIOS");
        }
    }
}
