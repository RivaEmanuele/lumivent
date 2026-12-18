using System.Diagnostics;
using Lumivent.Core.Lighting;

namespace Lumivent.Service;

/// <summary>
/// Luci: avvia OpenRGB in modalita' server (e lo riavvia se si chiude), tiene una connessione aperta
/// ed esegue il profilo attivo. Invia ai dispositivi solo i fotogrammi cambiati, per non intasare lo
/// SMBus della RAM; i profili fissi vengono ripetuti ogni 30 s nel caso un altro programma li abbia cambiati.
/// Senza profilo attivo le luci non vengono toccate.
/// </summary>
public sealed class LightingHostedService(ServiceState state, ILogger<LightingHostedService> logger) : BackgroundService
{
    private static readonly TimeSpan IdleInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan StaticRefresh = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HealthCheckInterval = TimeSpan.FromSeconds(5);

    private LightingController? _lc;
    private IReadOnlyList<(int Index, string Name, int LedCount)> _layout = [];
    private readonly Dictionary<int, Rgb[]> _lastFrames = new();
    private readonly HashSet<int> _prepared = new();

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var exe = OpenRgbServerHost.Locate();
        if (exe == null)
        {
            logger.LogWarning("OpenRGB.exe non trovato: luci disattivate");
            return;
        }
        using var host = new OpenRgbServerHost(exe);

        int runningVersion = -1;
        var clock = Stopwatch.StartNew();
        var lastFullSend = DateTime.MinValue;
        var lastHealthCheck = DateTime.UtcNow;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // Il controllo della porta apre una connessione: lo si fa ogni 5 s, non a ogni fotogramma.
                // Nel frattempo un OpenRGB chiuso si nota comunque dall'errore di invio.
                bool checkNow = DateTime.UtcNow - lastHealthCheck >= HealthCheckInterval;
                if (checkNow) lastHealthCheck = DateTime.UtcNow;
                if (_lc == null || (checkNow && !host.IsRunning))
                {
                    await ConnectAsync(host, ct);
                    runningVersion = -1; // dopo una riconnessione si reinvia tutto
                    if (_lc == null) { await Task.Delay(TimeSpan.FromSeconds(5), ct); continue; }
                }

                var (profile, version, frameRate) = state.ActiveLighting;
                if (version != runningVersion)
                {
                    runningVersion = version;
                    _lastFrames.Clear();
                    _prepared.Clear();
                    clock.Restart();
                    logger.LogInformation("Profilo luci: {Profile}", profile?.Name ?? "nessuno (luci non gestite)");
                }

                if (profile == null)
                {
                    await Task.Delay(IdleInterval, ct);
                    continue;
                }

                if (!profile.IsAnimated && DateTime.UtcNow - lastFullSend >= StaticRefresh)
                {
                    _lastFrames.Clear();
                    lastFullSend = DateTime.UtcNow;
                }

                try
                {
                    RenderAndSend(profile, clock.Elapsed.TotalSeconds);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Invio a OpenRGB non riuscito: riconnessione");
                    Disconnect();
                    continue;
                }

                var delay = profile.IsAnimated ? TimeSpan.FromSeconds(1.0 / frameRate) : IdleInterval;
                await Task.Delay(delay, ct);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            Disconnect();
        }
    }

    private void RenderAndSend(LightingProfile profile, double t)
    {
        float? temp = profile.Effect == EffectType.Temperature ? state.Temperature(profile.TemperatureSource) : null;
        foreach (var (index, _, ledCount) in _layout)
        {
            if (ledCount == 0) continue;
            if (profile.Devices != null && !profile.Devices.Contains(index)) continue;

            var frame = EffectEngine.Render(profile, ledCount, t, temp);
            if (_lastFrames.TryGetValue(index, out var last) && last.AsSpan().SequenceEqual(frame)) continue;

            if (_prepared.Add(index)) _lc!.PrepareDirect(index);
            _lc!.SetLeds(index, frame);
            _lastFrames[index] = frame;
        }
    }

    private async Task ConnectAsync(OpenRgbServerHost host, CancellationToken ct)
    {
        Disconnect();
        try
        {
            if (!host.IsRunning)
            {
                logger.LogInformation("Avvio server OpenRGB");
                await host.StartAsync(TimeSpan.FromSeconds(30), ct);
            }
            var lc = new LightingController();
            await lc.WaitForDetectionAsync(TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(3), ct);
            _layout = lc.GetLedLayout();
            _lc = lc;
            state.PublishLighting(true, _layout.Select(d => $"[{d.Index}] {d.Name}").ToList());
            logger.LogInformation("Dispositivi RGB: {Devices}", string.Join(", ", _layout.Select(d => $"{d.Name} ({d.LedCount} LED)")));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Connessione a OpenRGB non riuscita, nuovo tentativo tra poco");
            Disconnect();
        }
    }

    private void Disconnect()
    {
        try { _lc?.Dispose(); } catch { /* connessione gia' chiusa */ }
        _lc = null;
        _prepared.Clear();
        _lastFrames.Clear();
        state.PublishLighting(false, []);
    }
}
