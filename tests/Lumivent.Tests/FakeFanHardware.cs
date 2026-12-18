using Lumivent.Core.Fans;

namespace Lumivent.Tests;

/// <summary>Hardware simulato: temperature impostabili a mano, giri calcolati dalla velocita'.</summary>
internal sealed class FakeFanHardware : IFanHardware
{
    public const string Cpu = "/cpu/0/temp/0";
    public const string Gpu = "/gpu/0/temp/0";

    public List<FanChannel> ChannelList { get; } = new();
    public IReadOnlyList<FanChannel> Channels => ChannelList;

    public Dictionary<string, float?> Temps { get; } = new() { [Cpu] = 40f };
    public Dictionary<string, float?> Duty { get; } = new();
    public HashSet<string> Released { get; } = new();
    public List<(string Id, float Duty)> Writes { get; } = new();
    public int ReleaseCalls { get; private set; }

    /// <summary>Modello della ventola: giri in funzione della velocita' (default: ferma sotto il 20 %).</summary>
    public Func<string, float, float> RpmModel { get; set; } = (_, d) => d < 20 ? 0 : d * 20;
    public bool RejectWrites { get; set; }
    public bool Disconnected { get; set; }

    public FakeFanHardware AddFan(string controlId, bool gpu = false)
    {
        ChannelList.Add(new FanChannel(controlId, controlId, "Test", controlId + "/rpm", gpu));
        Duty[controlId] = null;
        return this;
    }

    public void Update() { }
    public float? ReadTemperature(string sensorId) => Temps.GetValueOrDefault(sensorId);

    public float? ReadRpm(string sensorId)
    {
        string control = sensorId[..^4];
        if (Disconnected) return 0;
        return Duty.GetValueOrDefault(control) is { } d ? RpmModel(control, d) : 1000;
    }

    public float? ReadDuty(string controlId) => Duty.GetValueOrDefault(controlId);

    public bool SetDuty(string controlId, float percent)
    {
        if (RejectWrites) return false;
        Duty[controlId] = percent;
        Released.Remove(controlId);
        Writes.Add((controlId, percent));
        return true;
    }

    public void ReleaseToBios(string controlId)
    {
        ReleaseCalls++;
        Duty[controlId] = null;
        Released.Add(controlId);
    }
}
