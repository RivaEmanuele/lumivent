using LibreHardwareMonitor.Hardware;

namespace Lumivent.Core.Hardware;

public enum ReadingKind { Temperature, FanRpm, FanControl }

/// <param name="Id">Identificatore stabile del sensore (es. "/lpc/it8696e/0/fan/4"): usato nei profili.</param>
public sealed record SensorReading(string Id, string Hardware, ReadingKind Kind, string Name, float? Value, bool Controllable);

/// <summary>
/// Lettura di temperature, RPM e stato PWM tramite LibreHardwareMonitor.
/// La scrittura sulle ventole passa da <see cref="Lumivent.Core.Fans.LhmFanHardware"/>.
/// Richiede diritti di amministratore e il driver PawnIO.
/// </summary>
public sealed class SensorHub : IDisposable
{
    private readonly Computer _computer;
    private readonly List<IHardware> _all = new();

    public SensorHub(bool includeGpu = true)
    {
        _computer = new Computer
        {
            IsMotherboardEnabled = true,
            IsCpuEnabled = true,
            IsGpuEnabled = includeGpu,
            IsControllerEnabled = true,
        };
        _computer.Open();
        foreach (var h in _computer.Hardware)
        {
            _all.Add(h);
            _all.AddRange(h.SubHardware);
        }
    }

    public string? SuperIoName => _all.FirstOrDefault(h => h.HardwareType == HardwareType.SuperIO)?.Name;

    public void Update()
    {
        foreach (var h in _all) h.Update();
    }

    public IReadOnlyList<SensorReading> Read()
    {
        var list = new List<SensorReading>();
        foreach (var h in _all)
        {
            foreach (var s in h.Sensors)
            {
                ReadingKind? kind = s.SensorType switch
                {
                    SensorType.Temperature => ReadingKind.Temperature,
                    SensorType.Fan => ReadingKind.FanRpm,
                    SensorType.Control => ReadingKind.FanControl,
                    _ => null,
                };
                if (kind is null) continue;
                list.Add(new SensorReading(s.Identifier.ToString(), h.Name, kind.Value, s.Name, s.Value, s.Control != null));
            }
        }
        return list;
    }

    /// <summary>Hardware a cui appartiene il sensore (per distinguere scheda madre, CPU, GPU).</summary>
    internal IHardware? HardwareOf(ISensor sensor) => _all.FirstOrDefault(h => h.Sensors.Contains(sensor));

    /// <summary>Tutti i sensori attualmente esposti (l'elenco puo' crescere dopo i primi Update).</summary>
    internal IEnumerable<ISensor> AllSensors => _all.SelectMany(h => h.Sensors);

    internal ISensor? Find(string id) => AllSensors.FirstOrDefault(s => s.Identifier.ToString() == id);

    public void Dispose() => _computer.Close();
}
