namespace Lumivent.Core.Lighting;

/// <summary>Zona di un dispositivo come la riporta OpenRGB.</summary>
public sealed record ZoneInfo(int DeviceIndex, string DeviceName, int ZoneIndex, string ZoneName,
                              int LedCount, int LedsMin, int LedsMax)
{
    public bool Resizable => LedsMax > LedsMin;
}

/// <summary>
/// Decide quali zone ridimensionare. Funzione pura (testabile senza hardware).
/// Le prese ARGB della scheda madre arrivano da OpenRGB con 0 LED: senza ridimensionarle
/// le ventole e le strisce collegate non ricevono alcun colore.
/// </summary>
public static class ZoneSizing
{
    public static IReadOnlyList<(ZoneInfo Zone, int Leds)> Plan(IEnumerable<ZoneInfo> zones, LightingSettings settings)
    {
        var result = new List<(ZoneInfo, int)>();
        foreach (var z in zones)
        {
            if (!z.Resizable || settings.IsExcluded(z.DeviceName)) continue;
            var explicitSize = settings.ZoneSizes.FirstOrDefault(s =>
                z.DeviceName.Contains(s.Device, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(z.ZoneName, s.Zone, StringComparison.OrdinalIgnoreCase));

            int? wanted = explicitSize?.Leds
                          ?? (z.LedCount == 0 && settings.AutoZoneLeds > 0 ? settings.AutoZoneLeds : null);
            if (wanted is not { } w) continue;
            w = Math.Clamp(w, z.LedsMin, z.LedsMax);
            if (w != z.LedCount) result.Add((z, w));
        }
        return result;
    }
}
