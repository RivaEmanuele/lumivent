namespace Lumivent.Core.Fans;

public enum FanState
{
    /// <summary>Non gestita da Lumivent: resta al BIOS.</summary>
    Bios,
    /// <summary>Segue la curva.</summary>
    Auto,
    /// <summary>Temperatura critica: 100 %.</summary>
    Critical,
    /// <summary>Nessuna temperatura valida: restituita al BIOS finche' i sensori non tornano.</summary>
    SensorLost,
    /// <summary>Ventola ferma pur dovendo girare: restituita al BIOS fino al riavvio di Lumivent.</summary>
    Stalled,
    /// <summary>Il chip ha rifiutato il comando o il controllo non esiste piu'.</summary>
    Error,
}

public sealed record FanStatus(
    string ControlId, string Name, FanState State,
    float? Temperature, float? TargetDuty, float? AppliedDuty, float? Rpm, string? Message);

/// <summary>
/// Regola le ventole secondo le curve, con queste protezioni:
/// <list type="bullet">
/// <item>soglia critica: tutte le ventole gestite al 100 % subito, senza rampa;</item>
/// <item>sensore perso o valore assurdo: la ventola torna al BIOS;</item>
/// <item>ventola ferma (RPM ~0 con velocita' alta): torna al BIOS e resta li' fino al riavvio;</item>
/// <item>velocita' minima effettiva (mai sotto la soglia di avvio calibrata);</item>
/// <item>isteresi e rampe per evitare sbalzi e rumore;</item>
/// <item>alla chiusura (Dispose) ogni ventola toccata torna al BIOS.</item>
/// </list>
/// Chiamare <see cref="Tick"/> circa una volta al secondo.
/// </summary>
public sealed class FanController : IDisposable
{
    private const float MinPlausibleTemp = -10, MaxPlausibleTemp = 150;

    private sealed class Runtime(FanProfile profile, FanCurve curve)
    {
        public FanProfile Profile { get; } = profile;
        public FanCurve Curve { get; } = curve;
        public float? Applied;          // ultima velocita' scritta (null = al BIOS)
        public float? EffectiveTemp;    // temperatura "trattenuta" dall'isteresi
        public DateTime? StallSince;
        public bool Stalled;
    }

    private readonly IFanHardware _hw;
    private readonly SafetySettings _safety;
    private readonly Func<DateTime> _clock;
    private readonly List<Runtime> _fans;
    private readonly List<string> _criticalSensors;
    private DateTime? _lastTick;
    private bool _disposed;

    public bool CriticalActive { get; private set; }

    public FanController(IFanHardware hw, LumiventConfig config, Func<DateTime>? clock = null)
    {
        config.Validate();
        _hw = hw;
        _safety = config.Safety;
        _clock = clock ?? (() => DateTime.UtcNow);
        _fans = config.Fans.Where(f => f.Enabled)
                           .Select(f => new Runtime(f, new FanCurve(FanCurve.For(config.FanMode, f.Curve))))
                           .ToList();
        _criticalSensors = _safety.CriticalSensorIds.Count > 0
            ? _safety.CriticalSensorIds.ToList()
            : _fans.SelectMany(f => f.Profile.SourceSensorIds).Distinct().ToList();
    }

    public int ManagedCount => _fans.Count;

    public IReadOnlyList<FanStatus> Tick()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var now = _clock();
        double dt = _lastTick is { } last ? Math.Clamp((now - last).TotalSeconds, 0, 10) : double.PositiveInfinity;
        _lastTick = now;

        _hw.Update();
        UpdateCritical();

        var result = new List<FanStatus>(_fans.Count);
        foreach (var f in _fans) result.Add(TickFan(f, now, dt));
        return result;
    }

    private void UpdateCritical()
    {
        float? hottest = MaxTemp(_criticalSensors);
        if (hottest is null) return; // nessun sensore critico leggibile: decide il singolo ventilatore
        if (hottest >= _safety.CriticalTemperature) CriticalActive = true;
        else if (hottest <= _safety.CriticalTemperature - _safety.CriticalHysteresis) CriticalActive = false;
    }

    private FanStatus TickFan(Runtime f, DateTime now, double dt)
    {
        var p = f.Profile;
        var channel = _hw.Channels.FirstOrDefault(c => c.ControlId == p.ControlId);
        float? rpm = channel?.RpmSensorId is { } rid ? _hw.ReadRpm(rid) : null;
        float? temp = MaxTemp(p.SourceSensorIds);

        FanStatus Status(FanState s, float? target, string? msg = null) =>
            new(p.ControlId, p.Name, s, temp, target, f.Applied, rpm, msg);

        if (channel == null)
            return Status(FanState.Error, null, "controllo non trovato sul chip");

        if (f.Stalled)
            return Status(FanState.Stalled, null, "ventola ferma: lasciata al BIOS fino al riavvio di Lumivent");

        float target;
        FanState state;
        if (CriticalActive)
        {
            target = 100;
            state = FanState.Critical;
        }
        else if (temp is null)
        {
            Release(f);
            return Status(FanState.SensorLost, null, "nessuna temperatura valida: ventola restituita al BIOS");
        }
        else
        {
            // Isteresi: si sale subito, si scende solo dopo un calo di HysteresisC gradi.
            if (f.EffectiveTemp is not { } eff || temp >= eff) f.EffectiveTemp = temp;
            else if (temp < eff - p.HysteresisC) f.EffectiveTemp = temp + p.HysteresisC;

            target = Math.Clamp(Math.Max(f.Curve.Evaluate(f.EffectiveTemp!.Value), p.EffectiveMinDuty), 0, 100);
            state = FanState.Auto;
        }

        float applied;
        if (state == FanState.Critical)
        {
            applied = 100; // nessuna rampa in emergenza
        }
        else
        {
            float from = f.Applied ?? _hw.ReadDuty(p.ControlId) ?? target;
            if (double.IsInfinity(dt)) dt = 1;
            float up = (float)(p.RampUpPerSecond * dt), down = (float)(p.RampDownPerSecond * dt);
            applied = Math.Clamp(target, from - down, from + up);
            applied = Math.Clamp(Math.Max(applied, p.EffectiveMinDuty), 0, 100);
        }

        if (!_hw.SetDuty(p.ControlId, applied))
        {
            Release(f, force: true);
            return Status(FanState.Error, target, "il chip ha rifiutato il comando: ventola restituita al BIOS");
        }
        f.Applied = applied;

        // Ventola ferma? Solo se la calibrazione ha visto girare la ventola, altrimenti 0 RPM e' normale.
        bool calibratedSpinning = p.Calibration is { MaxRpm: > 0 };
        if (calibratedSpinning && applied >= _safety.StallCheckMinDuty && rpm is { } r && r < _safety.StallRpm)
        {
            f.StallSince ??= now;
            if ((now - f.StallSince.Value).TotalSeconds >= _safety.StallSeconds)
            {
                f.Stalled = true;
                Release(f);
                return Status(FanState.Stalled, target, $"ventola ferma ({r:0} RPM al {applied:0} %): restituita al BIOS");
            }
        }
        else
        {
            f.StallSince = null;
        }

        return Status(state, target);
    }

    private float? MaxTemp(IEnumerable<string> ids)
    {
        float? max = null;
        foreach (var id in ids)
        {
            if (_hw.ReadTemperature(id) is { } t && !float.IsNaN(t) && t > MinPlausibleTemp && t < MaxPlausibleTemp)
                max = max is null ? t : Math.Max(max.Value, t);
        }
        return max;
    }

    /// <param name="force">true dopo un errore di scrittura: il chip potrebbe essere in uno stato a meta'.</param>
    private void Release(Runtime f, bool force = false)
    {
        // Si restituisce al BIOS solo cio' che stiamo controllando, per non ripetere il comando a ogni ciclo.
        if (force || f.Applied != null) _hw.ReleaseToBios(f.Profile.ControlId);
        f.Applied = null;
        f.EffectiveTemp = null;
        f.StallSince = null;
    }

    /// <summary>Restituisce al BIOS tutte le ventole toccate. Sicuro da chiamare piu' volte.</summary>
    public void ReleaseAll()
    {
        foreach (var f in _fans)
        {
            try { Release(f); } catch { /* proseguire con le altre ventole */ }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        ReleaseAll();
        _disposed = true;
    }
}
