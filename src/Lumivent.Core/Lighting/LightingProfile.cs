namespace Lumivent.Core.Lighting;

public enum EffectType
{
    /// <summary>Colore fisso.</summary>
    Static,
    /// <summary>Il colore si accende e si spegne lentamente.</summary>
    Breathing,
    /// <summary>Tutti i LED cambiano tinta insieme.</summary>
    ColorCycle,
    /// <summary>Arcobaleno che scorre lungo i LED.</summary>
    Rainbow,
    /// <summary>Dal colore 1 (freddo) al colore 2 (caldo) secondo la temperatura.</summary>
    Temperature,
    /// <summary>LED spenti.</summary>
    Off,
}

public enum TemperatureSource { Cpu, Gpu }

/// <summary>Un profilo luci salvato nella configurazione.</summary>
public sealed class LightingProfile
{
    public string Name { get; set; } = "";
    public EffectType Effect { get; set; } = EffectType.Static;
    /// <summary>Colore principale (RRGGBB). Per "Temperature" e' il colore a freddo.</summary>
    public string Color { get; set; } = "FFFFFF";
    /// <summary>Secondo colore (RRGGBB). Per "Temperature" e' il colore a caldo.</summary>
    public string Color2 { get; set; } = "FF0000";
    /// <summary>Durata di un ciclo per gli effetti animati, in secondi.</summary>
    public double PeriodSeconds { get; set; } = 4;
    /// <summary>Luminosita' generale 0-100 %.</summary>
    public int Brightness { get; set; } = 100;
    public TemperatureSource TemperatureSource { get; set; } = TemperatureSource.Cpu;
    public float MinTemperature { get; set; } = 40;
    public float MaxTemperature { get; set; } = 80;
    /// <summary>Indici dei dispositivi OpenRGB; null = tutti.</summary>
    public List<int>? Devices { get; set; }

    public bool IsAnimated => Effect is EffectType.Breathing or EffectType.ColorCycle or EffectType.Rainbow;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name)) throw new InvalidDataException("profilo luci senza nome");
        if (!Rgb.TryParse(Color, out _)) throw new InvalidDataException($"profilo '{Name}': Color non valido ({Color})");
        if (!Rgb.TryParse(Color2, out _)) throw new InvalidDataException($"profilo '{Name}': Color2 non valido ({Color2})");
        if (PeriodSeconds is < 0.5 or > 120 || double.IsNaN(PeriodSeconds))
            throw new InvalidDataException($"profilo '{Name}': PeriodSeconds tra 0,5 e 120");
        if (Brightness is < 0 or > 100) throw new InvalidDataException($"profilo '{Name}': Brightness tra 0 e 100");
        if (MinTemperature is < 0 or > 110 || MaxTemperature is < 0 or > 110 || MinTemperature >= MaxTemperature)
            throw new InvalidDataException($"profilo '{Name}': temperature tra 0 e 110 °C, minima inferiore alla massima");
        if (Devices?.Any(d => d is < 0 or > 255) == true)
            throw new InvalidDataException($"profilo '{Name}': indice dispositivo non valido");
    }
}

/// <summary>Sezione "Lighting" della configurazione.</summary>
public sealed class LightingSettings
{
    /// <summary>Profilo attivo; null = Lumivent non tocca le luci.</summary>
    public string? ActiveProfile { get; set; }
    /// <summary>Aggiornamenti al secondo per gli effetti animati (la RAM su SMBus e' lenta: non esagerare).</summary>
    public int FrameRate { get; set; } = 15;
    public List<LightingProfile> Profiles { get; set; } = DefaultProfiles();

    public LightingProfile? Find(string? name) =>
        name is null ? null : Profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    public void Validate()
    {
        if (FrameRate is < 1 or > 30) throw new InvalidDataException("Lighting.FrameRate tra 1 e 30");
        foreach (var p in Profiles) p.Validate();
        var dup = Profiles.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (dup != null) throw new InvalidDataException($"due profili luci con lo stesso nome: {dup.Key}");
        if (ActiveProfile != null && Find(ActiveProfile) == null)
            throw new InvalidDataException($"profilo luci attivo inesistente: {ActiveProfile}");
    }

    public static List<LightingProfile> DefaultProfiles() =>
    [
        new() { Name = "Bianco", Effect = EffectType.Static, Color = "FFFFFF" },
        new() { Name = "Respiro blu", Effect = EffectType.Breathing, Color = "0050FF", PeriodSeconds = 5 },
        new() { Name = "Ciclo colori", Effect = EffectType.ColorCycle, PeriodSeconds = 20 },
        new() { Name = "Arcobaleno", Effect = EffectType.Rainbow, PeriodSeconds = 6 },
        new() { Name = "Temperatura CPU", Effect = EffectType.Temperature, Color = "0080FF", Color2 = "FF2000",
                MinTemperature = 40, MaxTemperature = 80 },
        new() { Name = "Spento", Effect = EffectType.Off },
    ];
}
