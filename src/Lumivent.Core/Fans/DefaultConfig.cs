namespace Lumivent.Core.Fans;

/// <summary>Crea una configurazione di partenza dalle ventole rilevate. Tutte restano disattivate.</summary>
public static class DefaultConfig
{
    /// <param name="cpuTempId">Sensore della CPU (es. "Core (Tctl/Tdie)").</param>
    /// <param name="extraCriticalIds">Altri sensori da sorvegliare per la soglia critica (es. GPU).</param>
    /// <param name="includeGpuFans">Se false le ventole della scheda video sono escluse (restano al loro driver).</param>
    public static LumiventConfig Create(IFanHardware hw, string? cpuTempId, IEnumerable<string> extraCriticalIds,
                                        bool includeGpuFans = false)
    {
        hw.Update();
        var cfg = new LumiventConfig();
        if (cpuTempId != null) cfg.Safety.CriticalSensorIds.Add(cpuTempId);
        cfg.Safety.CriticalSensorIds.AddRange(extraCriticalIds.Where(id => id != cpuTempId));

        foreach (var ch in hw.Channels.Where(c => includeGpuFans || !c.IsGpu))
        {
            float? rpm = ch.RpmSensorId is { } id ? hw.ReadRpm(id) : null;
            cfg.Fans.Add(new FanProfile
            {
                ControlId = ch.ControlId,
                Name = $"{ch.Name} ({ch.Hardware})" + (rpm is > 0 ? "" : " - ferma/non collegata"),
                Enabled = false,
                SourceSensorIds = cpuTempId != null ? [cpuTempId] : [],
            });
        }
        return cfg;
    }
}
