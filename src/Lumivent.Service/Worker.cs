using Lumivent.Core.Hardware;
using Lumivent.Core.Lighting;

namespace Lumivent.Service;

/// <summary>
/// Scheletro del servizio (Fase 1): avvia OpenRGB in modalita' server, lo riavvia se si chiude,
/// e registra periodicamente temperature e RPM. Il controllo ventole arriva nella Fase 2,
/// la comunicazione con l'app (pipe locale) nella Fase 3.
/// </summary>
public sealed class Worker(ILogger<Worker> logger) : BackgroundService
{
    private static readonly TimeSpan SensorInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LogInterval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var exe = OpenRgbServerHost.Locate();
        using var host = exe != null ? new OpenRgbServerHost(exe) : null;
        if (host == null) logger.LogWarning("OpenRGB.exe non trovato: luci disattivate");

        using var sensors = new SensorHub();
        logger.LogInformation("Lumivent avviato. Chip ventole: {Chip}", sensors.SuperIoName ?? "non rilevato");

        var lastLog = DateTime.MinValue;
        while (!ct.IsCancellationRequested)
        {
            // Sorveglianza OpenRGB: se il server non risponde, lo (ri)avvia.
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

            sensors.Update();
            if (DateTime.UtcNow - lastLog >= LogInterval)
            {
                lastLog = DateTime.UtcNow;
                var r = sensors.Read();
                string fans = string.Join(", ", r.Where(x => x.Kind == ReadingKind.FanRpm && x.Value > 0).Select(x => $"{x.Name}={x.Value:0}"));
                var cpu = r.FirstOrDefault(x => x.Kind == ReadingKind.Temperature && x.Name.StartsWith("Core (Tctl"));
                logger.LogInformation("CPU {Cpu:0.0} °C | Ventole: {Fans}", cpu?.Value, fans);
            }

            await Task.Delay(SensorInterval, ct);
        }
    }
}
