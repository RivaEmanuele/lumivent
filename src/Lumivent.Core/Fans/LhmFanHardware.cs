using LibreHardwareMonitor.Hardware;
using Lumivent.Core.Hardware;

namespace Lumivent.Core.Fans;

/// <summary>Implementazione reale su LibreHardwareMonitor (richiede amministratore e PawnIO).</summary>
public sealed class LhmFanHardware(SensorHub hub) : IFanHardware
{
    private List<FanChannel>? _channels;

    public IReadOnlyList<FanChannel> Channels => _channels ??= Discover();

    public void Update() => hub.Update();

    public float? ReadTemperature(string sensorId) => Value(sensorId, SensorType.Temperature);
    public float? ReadRpm(string sensorId) => Value(sensorId, SensorType.Fan);
    public float? ReadDuty(string controlId) => Value(controlId, SensorType.Control);

    public bool SetDuty(string controlId, float percent)
    {
        var control = hub.Find(controlId)?.Control;
        if (control == null) return false;
        float v = Math.Clamp(percent, Math.Max(0, control.MinSoftwareValue), Math.Min(100, control.MaxSoftwareValue));
        try { control.SetSoftware(v); return true; }
        catch { return false; }
    }

    public void ReleaseToBios(string controlId)
    {
        try { hub.Find(controlId)?.Control?.SetDefault(); }
        catch { /* gia' in modalita' predefinita o chip non raggiungibile: nient'altro da fare */ }
    }

    private float? Value(string id, SensorType type)
    {
        var s = hub.Find(id);
        return s != null && s.SensorType == type ? s.Value : null;
    }

    private List<FanChannel> Discover()
    {
        var list = new List<FanChannel>();
        foreach (var s in hub.AllSensors.Where(s => s.SensorType == SensorType.Control && s.Control != null))
        {
            string id = s.Identifier.ToString();
            // Su chip Super I/O e GPU il sensore RPM ha lo stesso indice: .../control/N ↔ .../fan/N
            string rpmId = id.Replace("/control/", "/fan/");
            string? rpm = hub.Find(rpmId)?.SensorType == SensorType.Fan ? rpmId : null;
            var hw = hub.HardwareOf(s);
            bool gpu = hw != null && hw.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel;
            list.Add(new FanChannel(id, s.Name, hw?.Name ?? "?", rpm, gpu));
        }
        return list;
    }
}
