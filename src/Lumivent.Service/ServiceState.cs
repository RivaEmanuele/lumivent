using Lumivent.Core.Fans;
using Lumivent.Core.Ipc;
using Lumivent.Core.Lighting;

namespace Lumivent.Service;

/// <summary>
/// Stato condiviso tra le parti del servizio: Worker (ventole e sensori), LightingHostedService (luci)
/// e IpcHostedService (comandi dall'app). Tutti gli accessi passano dal lock.
/// </summary>
public sealed class ServiceState
{
    private readonly object _lock = new();

    // Parte ventole / sensori (scritta da Worker)
    private float? _cpu, _gpu;
    private bool _critical;
    private IReadOnlyList<FanStatus> _fans = [];
    private string _fanControl = "avvio in corso";
    private FanMode? _fanMode;

    // Parte luci (scritta da LightingHostedService)
    private bool _lightingAvailable;
    private IReadOnlyList<string> _devices = [];

    // Profili luci
    private LightingSettings _lightingSettings = new();
    private LightingProfile? _activeLighting;
    private int _lightingVersion;

    private bool _reloadRequested;

    public void PublishFans(float? cpu, float? gpu, bool critical, IReadOnlyList<FanStatus> fans, string fanControl)
    {
        lock (_lock) (_cpu, _gpu, _critical, _fans, _fanControl) = (cpu, gpu, critical, fans, fanControl);
    }

    public void PublishFanMode(FanMode? mode) { lock (_lock) _fanMode = mode; }

    public void PublishLighting(bool available, IReadOnlyList<string> devices)
    {
        lock (_lock) (_lightingAvailable, _devices) = (available, devices);
    }

    public float? Temperature(TemperatureSource source)
    {
        lock (_lock) return source == TemperatureSource.Gpu ? _gpu : _cpu;
    }

    public bool LightingAvailable { get { lock (_lock) return _lightingAvailable; } }

    public StatusSnapshot Snapshot
    {
        get
        {
            lock (_lock)
                return new StatusSnapshot(DateTime.UtcNow, _cpu, _gpu, _critical, _fans, _fanControl,
                    _lightingAvailable, _devices, _activeLighting?.Name,
                    _lightingSettings.Profiles.Select(p => p.Name).ToList(), _fanMode, _activeLighting);
        }
    }

    /// <summary>Nuove impostazioni luci dalla configurazione: attiva il profilo indicato (o nessuno).</summary>
    public void ApplyLightingSettings(LightingSettings settings)
    {
        lock (_lock)
        {
            _lightingSettings = settings;
            _activeLighting = settings.Find(settings.ActiveProfile);
            _lightingVersion++;
        }
    }

    public LightingSettings LightingSettings { get { lock (_lock) return _lightingSettings; } }

    /// <summary>Imposta il profilo da eseguire (null = Lumivent non tocca le luci).</summary>
    public void SetActiveLighting(LightingProfile? profile)
    {
        lock (_lock)
        {
            _activeLighting = profile;
            _lightingVersion++;
        }
    }

    /// <summary>Profilo attivo e numero di versione (cambia a ogni modifica, per far ripartire l'effetto).</summary>
    public (LightingProfile? Profile, int Version, int FrameRate) ActiveLighting
    {
        get { lock (_lock) return (_activeLighting, _lightingVersion, _lightingSettings.FrameRate); }
    }

    public void RequestReload() { lock (_lock) _reloadRequested = true; }

    public bool TakeReloadRequest()
    {
        lock (_lock)
        {
            bool r = _reloadRequested;
            _reloadRequested = false;
            return r;
        }
    }
}
