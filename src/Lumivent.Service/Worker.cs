using Lumivent.Core.Fans;
using Lumivent.Core.Hardware;
using Lumivent.Core.Lighting;

namespace Lumivent.Service;

/// <summary>
/// Servizio Lumivent: avvia OpenRGB in modalita' server e lo riavvia se si chiude,
/// regola le ventole attive secondo %ProgramData%\Lumivent\config.json (Fase 2)
/// e registra periodicamente temperature e stato. La comunicazione con l'app arriva nella Fase 3.
/// Alla chiusura, anche per errore, tutte le ventole tornano al BIOS.
/// </summary>
public sealed class Worker(ILogger<Worker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LogInterval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var exe = OpenRgbServerHost.Locate();
        using var host = exe != null ? new OpenRgbServerHost(exe) : null;
        if (host == null) logger.LogWarning("OpenRGB.exe non trovato: luci disattivate");

        using var sensors = new SensorHub();
        logger.LogInformation("Lumivent avviato. Chip ventole: {Chip}", sensors.SuperIoName ?? "non rilevato");

        using var fans = CreateFanController(sensors);
        var lastLog = DateTime.MinValue;
        FanState?[] lastStates = [];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (host != null && !host.IsRunning)
                {
                    try
                    {
                        logger.LogInformation("Avvio server OpenRGB");
                        await host.StartAsync(TimeSpan.FromSeconds(30), ct);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogError(ex, "Avvio OpenRGB fallito, nuovo tentativo tra poco");
                    }
                }

                IReadOnlyList<FanStatus> status = [];
                if (fans != null)
                {
                    status = fans.Tick();
                    // I cambi di stato (critico, sensore perso, ventola ferma...) si registrano subito.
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

                if (DateTime.UtcNow - lastLog >= LogInterval)
                {
                    lastLog = DateTime.UtcNow;
                    var r = sensors.Read();
                    var cpu = r.FirstOrDefault(x => x.Kind == ReadingKind.Temperature && x.Name.StartsWith("Core (Tctl"));
                    string fanText = status.Count > 0
                        ? string.Join(", ", status.Select(s => $"{s.Name}={s.AppliedDuty:0}%/{s.Rpm:0}rpm"))
                        : string.Join(", ", r.Where(x => x.Kind == ReadingKind.FanRpm && x.Value > 0).Select(x => $"{x.Name}={x.Value:0}"));
                    logger.LogInformation("CPU {Cpu:0.0} °C | Ventole: {Fans}", cpu?.Value, fanText);
                }

                await Task.Delay(Interval, ct);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            fans?.ReleaseAll();
            logger.LogInformation("Lumivent fermato: ventole restituite al BIOS");
        }
    }

    private FanController? CreateFanController(SensorHub sensors)
    {
        try
        {
            var cfg = ConfigStore.TryLoad();
            if (cfg == null)
            {
                logger.LogInformation("Nessuna configurazione ventole ({Path}): ventole lasciate al BIOS", ConfigStore.DefaultPath);
                return null;
            }
            var ctl = new FanController(new LhmFanHardware(sensors), cfg);
            if (ctl.ManagedCount == 0)
            {
                logger.LogInformation("Nessuna ventola attiva nella configurazione: ventole lasciate al BIOS");
                ctl.Dispose();
                return null;
            }
            logger.LogInformation("Controllo ventole attivo su {Count} ventole", ctl.ManagedCount);
            return ctl;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Configurazione ventole non valida: ventole lasciate al BIOS");
            return null;
        }
    }
}
