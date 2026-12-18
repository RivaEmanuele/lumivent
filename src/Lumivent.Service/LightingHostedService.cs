using System.Diagnostics;
using Lumivent.Core.Lighting;
using Lumivent.Core.Lighting.Gpu;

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
    private IReadOnlySet<int> _dram = new HashSet<int>();
    private DateTime _lastDramSend = DateTime.MinValue;

    /// <summary>Indice con cui la scheda video compare nell'elenco (fuori dagli indici di OpenRGB).</summary>
    public const int GpuIndex = 1000;
    private GigabyteBlackwellGpu? _gpu;
    private bool _gpuDetected;
    private int _gpuErrors;
    private DateTime _lastGpuSend = DateTime.MinValue;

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
                    _gpu?.Invalidate();
                    clock.Restart();
                    logger.LogInformation("Profilo luci: {Profile}", profile?.Name ?? "nessuno (luci non gestite)");
                    // La configurazione puo' essere stata ricaricata: si riapplicano le dimensioni delle zone.
                    try
                    {
                        var changes = _lc!.ApplyZoneSizes(state.LightingSettings);
                        foreach (var change in changes) logger.LogInformation("Zona ridimensionata: {Change}", change);
                        RefreshLayout(); // anche l'elenco degli esclusi puo' essere cambiato
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogWarning(ex, "Ridimensionamento zone non riuscito");
                    }
                }

                if (profile == null)
                {
                    await Task.Delay(IdleInterval, ct);
                    continue;
                }

                if (!profile.IsAnimated && DateTime.UtcNow - lastFullSend >= StaticRefresh)
                {
                    _lastFrames.Clear();
                    _gpu?.Invalidate();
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
        // La RAM riceve al massimo DramMaxFrameRate aggiornamenti al secondo, e tutti i moduli
        // nello stesso giro con lo stesso istante t: restano sincronizzati tra loro.
        var now = DateTime.UtcNow;
        bool dramTurn = now - _lastDramSend >= TimeSpan.FromSeconds(1.0 / state.LightingSettings.DramMaxFrameRate);
        if (dramTurn) _lastDramSend = now;
        foreach (var (index, _, ledCount) in _layout)
        {
            if (ledCount == 0) continue;
            if (profile.Devices != null && !profile.Devices.Contains(index)) continue;
            if (_dram.Contains(index) && !dramTurn && _lastFrames.ContainsKey(index)) continue;

            var frame = EffectEngine.Render(profile, ledCount, t, temp);
            if (_lastFrames.TryGetValue(index, out var last) && last.AsSpan().SequenceEqual(frame)) continue;

            if (_prepared.Add(index)) _lc!.PrepareDirect(index);
            _lc!.SetLeds(index, frame);
            _lastFrames[index] = frame;
        }
        SendGpu(profile, t, temp, now);
    }

    private bool GpuActive(LightingSettings s) => _gpu != null && s.GpuLeds && !s.IsExcluded(_gpu.Name);

    /// <summary>
    /// LED della scheda video, a parte da OpenRGB: un errore qui non fa riconnettere OpenRGB.
    /// Dopo molti errori consecutivi la scheda viene lasciata stare fino al riavvio del servizio.
    /// </summary>
    private void SendGpu(LightingProfile profile, double t, float? temp, DateTime now)
    {
        var s = state.LightingSettings;
        if (!GpuActive(s) || (profile.Devices != null && !profile.Devices.Contains(GpuIndex))) return;
        if (now - _lastGpuSend < TimeSpan.FromSeconds(1.0 / s.GpuMaxFrameRate)) return;
        _lastGpuSend = now;
        try
        {
            _gpu!.SetZones(EffectEngine.Render(profile, GigabyteBlackwellGpu.Zones, t, temp));
            _gpuErrors = 0;
        }
        catch (IOException ex)
        {
            if (++_gpuErrors == 1) logger.LogWarning("LED scheda video: {Message}", ex.Message);
            if (_gpuErrors >= 100)
            {
                logger.LogError("LED scheda video: troppi errori consecutivi, gestione sospesa fino al riavvio del servizio");
                _gpu = null;
            }
        }
    }

    /// <summary>Cerca una volta sola il controller LED della scheda video (dopo l'avvio di OpenRGB, per non sovrapporsi alla sua ricerca).</summary>
    private void DetectGpu()
    {
        if (_gpuDetected || !state.LightingSettings.GpuLeds) return;
        _gpuDetected = true;
        try
        {
            var bus = NvApiI2c.TryOpen();
            if (bus == null) { logger.LogInformation("LED scheda video: driver NVIDIA non disponibile"); return; }
            foreach (var g in bus.Gpus)
            {
                var dev = GigabyteBlackwellGpu.Detect(bus, g, out var report);
                logger.LogInformation("LED scheda video: {Report}", report);
                if (dev != null) { _gpu = dev; break; }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "LED scheda video: ricerca non riuscita");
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
            foreach (var change in lc.ApplyZoneSizes(state.LightingSettings))
                logger.LogInformation("Zona ridimensionata: {Change}", change);
            _lc = lc;
            DetectGpu();
            RefreshLayout();
            _dram = lc.GetDramIndexes();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Connessione a OpenRGB non riuscita, nuovo tentativo tra poco");
            Disconnect();
        }
    }

    /// <summary>Dispositivi gestiti: tutti quelli di OpenRGB tranne gli esclusi nella configurazione.</summary>
    private void RefreshLayout()
    {
        var settings = state.LightingSettings;
        var all = _lc!.GetLedLayout();
        _layout = all.Where(d => !settings.IsExcluded(d.Name)).ToList();
        var excluded = all.Where(d => settings.IsExcluded(d.Name)).Select(d => d.Name).ToList();
        var managed = _layout.Select(d => (d.Index, d.Name, d.LedCount)).ToList();
        if (GpuActive(settings)) managed.Add((GpuIndex, _gpu!.Name, GigabyteBlackwellGpu.Zones));
        else if (_gpu != null) excluded.Add(_gpu.Name);
        state.PublishLighting(true, managed.Select(d => $"[{d.Index}] {d.Name}").ToList());
        logger.LogInformation("Dispositivi RGB gestiti: {Devices}{Excluded}",
            string.Join(", ", managed.Select(d => $"{d.Name} ({d.LedCount} LED)")),
            excluded.Count > 0 ? "; esclusi: " + string.Join(", ", excluded) : "");
    }

    private void Disconnect()
    {
        try { _lc?.Dispose(); } catch { /* connessione gia' chiusa */ }
        _lc = null;
        _prepared.Clear();
        _lastFrames.Clear();
        _gpu?.Invalidate();
        state.PublishLighting(false, []);
    }
}
