namespace Lumivent.Core.Fans;

public sealed record CalibrationPoint(float Duty, float Rpm);

public sealed class CalibrationResult
{
    public DateTime Date { get; set; }
    public List<CalibrationPoint> Points { get; set; } = new();
    /// <summary>Giri al 100 %.</summary>
    public float MaxRpm { get; set; }
    /// <summary>Velocita' (scendendo) alla quale la ventola si ferma; null se non si ferma mai.</summary>
    public float? StopDuty { get; set; }
    /// <summary>Velocita' minima (salendo da ferma) alla quale riparte; null se non si e' mai fermata.</summary>
    public float? StartDuty { get; set; }
}

/// <summary>
/// Misura la risposta di una ventola: 100 %, poi giu' a passi fino a 0 %, poi su finche' riparte.
/// Durata circa 1-2 minuti. Si interrompe se una temperatura sorvegliata supera la soglia
/// e alla fine (anche in caso di errore o annullamento) restituisce sempre la ventola al BIOS.
/// </summary>
public sealed class FanCalibrator
{
    private static readonly float[] DownSteps = [90, 80, 70, 60, 50, 40, 30, 25, 20, 15, 10, 5, 0];

    private readonly IFanHardware _hw;
    private readonly SafetySettings _safety;
    private readonly IReadOnlyList<string> _watchSensors;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    /// <summary>Attesa al 100 %: provata su IT8696E, 6 s non bastavano (al 90 % risultavano piu' giri che al 100 %).</summary>
    public TimeSpan SpinUpTime { get; init; } = TimeSpan.FromSeconds(12);
    public TimeSpan SettleTime { get; init; } = TimeSpan.FromSeconds(4);

    public FanCalibrator(IFanHardware hw, SafetySettings safety, IReadOnlyList<string> watchSensorIds,
                         Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _hw = hw;
        _safety = safety;
        _watchSensors = watchSensorIds;
        _delay = delay ?? Task.Delay;
    }

    public async Task<CalibrationResult> RunAsync(FanChannel channel, IProgress<string>? progress = null,
                                                  CancellationToken ct = default)
    {
        if (channel.RpmSensorId is null)
            throw new InvalidOperationException($"{channel.Name}: nessun sensore RPM, impossibile calibrare");

        var result = new CalibrationResult { Date = DateTime.UtcNow };
        try
        {
            result.MaxRpm = await Step(channel, 100, SpinUpTime, result, progress, ct);
            if (result.MaxRpm < _safety.StallRpm)
                throw new InvalidOperationException(
                    $"{channel.Name}: {result.MaxRpm:0} RPM al 100 % - nessuna ventola collegata o sensore non valido");

            float lastSpinning = 100;
            foreach (var duty in DownSteps)
            {
                float rpm = await Step(channel, duty, SettleTime, result, progress, ct);
                if (rpm < _safety.StallRpm) { result.StopDuty = duty; break; }
                lastSpinning = duty;
            }

            if (result.StopDuty is { } stop)
            {
                // Una ventola ferma ha bisogno di piu' spinta per ripartire: si sale di 5 % alla volta.
                for (float duty = stop + 5; duty <= lastSpinning + 20 && duty <= 100; duty += 5)
                {
                    float rpm = await Step(channel, duty, SettleTime, result, progress, ct);
                    if (rpm >= _safety.StallRpm) { result.StartDuty = duty; break; }
                }
                if (result.StartDuty is null)
                    throw new InvalidOperationException($"{channel.Name}: la ventola non riparte, controllare il collegamento");
            }

            progress?.Report($"Fatto: max {result.MaxRpm:0} RPM, si ferma a {Fmt(result.StopDuty)}, riparte a {Fmt(result.StartDuty)}");
            return result;
        }
        finally
        {
            _hw.ReleaseToBios(channel.ControlId);
            progress?.Report("Ventola restituita al BIOS.");
        }
    }

    private static string Fmt(float? d) => d is { } v ? $"{v:0} %" : "mai";

    private async Task<float> Step(FanChannel ch, float duty, TimeSpan wait, CalibrationResult result,
                                   IProgress<string>? progress, CancellationToken ct)
    {
        CheckTemperatures();
        if (!_hw.SetDuty(ch.ControlId, duty))
            throw new InvalidOperationException($"{ch.Name}: il chip ha rifiutato il comando al {duty:0} %");
        await _delay(wait, ct);
        CheckTemperatures();

        // Media di 3 letture per ridurre il rumore del sensore.
        var reads = new List<float>();
        for (int i = 0; i < 3; i++)
        {
            _hw.Update();
            if (_hw.ReadRpm(ch.RpmSensorId!) is { } r) reads.Add(r);
            if (i < 2) await _delay(TimeSpan.FromMilliseconds(500), ct);
        }
        float rpm = reads.Count > 0 ? reads.Average() : 0;
        result.Points.Add(new CalibrationPoint(duty, rpm));
        progress?.Report($"  {duty,3:0} %  →  {rpm,5:0} RPM");
        return rpm;
    }

    private void CheckTemperatures()
    {
        _hw.Update();
        foreach (var id in _watchSensors)
        {
            if (_hw.ReadTemperature(id) is { } t && t >= _safety.CalibrationAbortTemperature)
                throw new InvalidOperationException(
                    $"calibrazione interrotta: temperatura {t:0.0} °C oltre {_safety.CalibrationAbortTemperature:0} °C");
        }
    }
}
