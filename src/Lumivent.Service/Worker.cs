using Lumivent.Core.Fans;
using Lumivent.Core.Hardware;
using Lumivent.Core.Lighting;

namespace Lumivent.Service;

/// <summary>
/// Ventole e sensori: regola le ventole attive secondo %ProgramData%\Lumivent\config.json,
/// pubblica temperature e stato per l'app e per le luci, ricarica la configurazione su richiesta.
/// Le luci sono gestite da <see cref="LightingHostedService"/>.
/// Alla chiusura, anche per errore, le ventole tornano al BIOS.
/// </summary>
public sealed class Worker(ServiceState state, ILogger<Worker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LogInterval = TimeSpan.FromSeconds(30);

    private FanController? _fans;
    private string _fanControlText = "";

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var sensors = new SensorHub();
        logger.LogInformation("Lumivent avviato. Chip ventole: {Chip}", sensors.SuperIoName ?? "non rilevato");
        if (!DataDirectorySecurity.Apply(Path.GetDirectoryName(ConfigStore.DefaultPath)!))
            logger.LogWarning("Permessi della cartella di configurazione non aggiornati (servono i privilegi di amministratore)");

        LoadConfig(sensors);
        var lastLog = DateTime.MinValue;
        FanState?[] lastStates = [];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (state.TakeReloadRequest())
                {
                    LoadConfig(sensors);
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
                state.PublishFans(cpu, gpu, _fans?.CriticalActive ?? false, status, _fanControlText);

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

    /// <summary>
    /// (Ri)carica la configurazione: ventole (prima restituisce al BIOS quelle controllate finora) e profili luci.
    /// </summary>
    private void LoadConfig(SensorHub sensors)
    {
        _fans?.Dispose();
        _fans = null;
        LumiventConfig? cfg;
        try
        {
            cfg = ConfigStore.TryLoad();
        }
        catch (Exception ex)
        {
            _fanControlText = "configurazione non valida: ventole al BIOS (" + ex.Message + ")";
            logger.LogError(ex, "Configurazione non valida: ventole lasciate al BIOS, luci non gestite");
            state.ApplyLightingSettings(new LightingSettings());
            return;
        }

        state.ApplyLightingSettings(cfg?.Lighting ?? new LightingSettings());
        state.PublishFanMode(cfg?.FanMode);
        if (cfg == null)
        {
            _fanControlText = "nessuna configurazione: ventole al BIOS";
            logger.LogInformation("Nessuna configurazione ({Path}): ventole lasciate al BIOS", ConfigStore.DefaultPath);
            return;
        }

        try
        {
            var ctl = new FanController(new LhmFanHardware(sensors), cfg);
            if (ctl.ManagedCount == 0)
            {
                ctl.Dispose();
                _fanControlText = "nessuna ventola attiva: ventole al BIOS";
                logger.LogInformation("Nessuna ventola attiva nella configurazione: ventole lasciate al BIOS");
                return;
            }
            _fans = ctl;
            _fanControlText = $"{ctl.ManagedCount} ventole controllate da Lumivent, modalita' {cfg.FanMode}";
            logger.LogInformation("Controllo ventole attivo su {Count} ventole, modalita' {Mode}", ctl.ManagedCount, cfg.FanMode);
        }
        catch (Exception ex)
        {
            _fanControlText = "errore nel controllo ventole: ventole al BIOS (" + ex.Message + ")";
            logger.LogError(ex, "Controllo ventole non avviato: ventole lasciate al BIOS");
        }
    }
}
