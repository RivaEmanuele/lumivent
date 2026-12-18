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
    /// <summary>Lampeggio: acceso breve, poi spento.</summary>
    Flash,
    /// <summary>Doppio lampeggio, poi pausa.</summary>
    DoubleFlash,
    /// <summary>Sfumatura tra colore 1 e colore 2 che scorre lungo i LED.</summary>
    Gradient,
    /// <summary>Passaggio morbido dal colore 1 al colore 2 e ritorno, su tutti i LED insieme.</summary>
    ColorShift,
    /// <summary>Tre colori a blocchi che scorrono lungo i LED.</summary>
    Tricolor,
    /// <summary>LED che si accendono a caso con colori diversi ("scintille").</summary>
    Dazzle,
    /// <summary>Un punto luminoso con scia che percorre i LED avanti e indietro.</summary>
    Comet,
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
    /// <summary>Terzo colore (RRGGBB), usato da "Tricolor".</summary>
    public string Color3 { get; set; } = "0000FF";
    /// <summary>Durata di un ciclo per gli effetti animati, in secondi.</summary>
    public double PeriodSeconds { get; set; } = 4;
    /// <summary>Luminosita' generale 0-100 %.</summary>
    public int Brightness { get; set; } = 100;
    public TemperatureSource TemperatureSource { get; set; } = TemperatureSource.Cpu;
    public float MinTemperature { get; set; } = 40;
    public float MaxTemperature { get; set; } = 80;
    /// <summary>Indici dei dispositivi OpenRGB; null = tutti.</summary>
    public List<int>? Devices { get; set; }

    public bool IsAnimated => Effect is not (EffectType.Static or EffectType.Off or EffectType.Temperature);

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name)) throw new InvalidDataException("profilo luci senza nome");
        if (!Rgb.TryParse(Color, out _)) throw new InvalidDataException($"profilo '{Name}': Color non valido ({Color})");
        if (!Rgb.TryParse(Color2, out _)) throw new InvalidDataException($"profilo '{Name}': Color2 non valido ({Color2})");
        if (!Rgb.TryParse(Color3, out _)) throw new InvalidDataException($"profilo '{Name}': Color3 non valido ({Color3})");
        if (PeriodSeconds is < 0.5 or > 120 || double.IsNaN(PeriodSeconds))
            throw new InvalidDataException($"profilo '{Name}': PeriodSeconds tra 0,5 e 120");
        if (Brightness is < 0 or > 100) throw new InvalidDataException($"profilo '{Name}': Brightness tra 0 e 100");
        if (MinTemperature is < 0 or > 110 || MaxTemperature is < 0 or > 110 || MinTemperature >= MaxTemperature)
            throw new InvalidDataException($"profilo '{Name}': temperature tra 0 e 110 °C, minima inferiore alla massima");
        // 0-255 dispositivi OpenRGB, 1000 = scheda video gestita direttamente da Lumivent.
        if (Devices?.Any(d => d is < 0 or > 1000) == true)
            throw new InvalidDataException($"profilo '{Name}': indice dispositivo non valido");
    }
}

/// <summary>Numero di LED di una zona: Device = parte del nome del dispositivo, Zone = nome esatto della zona.</summary>
public sealed class ZoneSize
{
    public string Device { get; set; } = "";
    public string Zone { get; set; } = "";
    public int Leds { get; set; }
}

/// <summary>Sezione "Lighting" della configurazione.</summary>
public sealed class LightingSettings
{
    /// <summary>Profilo attivo; null = Lumivent non tocca le luci.</summary>
    public string? ActiveProfile { get; set; }
    /// <summary>Aggiornamenti al secondo per gli effetti animati (la RAM su SMBus e' lenta: non esagerare).</summary>
    public int FrameRate { get; set; } = 30;
    /// <summary>
    /// Limite per la RAM (SMBus): oltre ~10 aggiornamenti al secondo i moduli perdono comandi,
    /// sfarfallano e si desincronizzano tra loro.
    /// </summary>
    public int DramMaxFrameRate { get; set; } = 10;
    /// <summary>
    /// LED delle zone ridimensionabili rimaste a 0 (prese ARGB della scheda madre a cui OpenRGB non
    /// sa quanti LED sono collegati). Abbondare non fa danni: i LED in piu' vengono ignorati.
    /// 0 = non toccare le zone vuote.
    /// </summary>
    public int AutoZoneLeds { get; set; } = 120;
    /// <summary>
    /// LED della scheda video gestiti direttamente da Lumivent (schede Gigabyte RTX 50 non supportate
    /// da OpenRGB). Solo i LED: ventole e frequenze della scheda non vengono mai toccate.
    /// </summary>
    public bool GpuLeds { get; set; } = true;
    /// <summary>Aggiornamenti al secondo per la scheda video (bus I2C lento come quello della RAM).</summary>
    public int GpuMaxFrameRate { get; set; } = 15;
    /// <summary>
    /// Dispositivi che Lumivent non deve mai toccare (parte del nome, maiuscole indifferenti),
    /// es. "MSI Monitor", "G305": restano gestiti dai loro programmi.
    /// </summary>
    public List<string> ExcludeDevices { get; set; } = new();

    public bool IsExcluded(string deviceName) =>
        ExcludeDevices.Any(x => !string.IsNullOrWhiteSpace(x) && deviceName.Contains(x.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Dimensioni esatte per zona (hanno la precedenza su <see cref="AutoZoneLeds"/>).</summary>
    public List<ZoneSize> ZoneSizes { get; set; } = new();
    public List<LightingProfile> Profiles { get; set; } = DefaultProfiles();

    public LightingProfile? Find(string? name) =>
        name is null ? null : Profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    public void Validate()
    {
        if (FrameRate is < 1 or > 60) throw new InvalidDataException("Lighting.FrameRate tra 1 e 60");
        if (DramMaxFrameRate is < 1 or > 30) throw new InvalidDataException("Lighting.DramMaxFrameRate tra 1 e 30");
        if (AutoZoneLeds is < 0 or > 1024) throw new InvalidDataException("Lighting.AutoZoneLeds tra 0 e 1024");
        if (GpuMaxFrameRate is < 1 or > 30) throw new InvalidDataException("Lighting.GpuMaxFrameRate tra 1 e 30");
        foreach (var z in ZoneSizes)
        {
            if (string.IsNullOrWhiteSpace(z.Device) || string.IsNullOrWhiteSpace(z.Zone))
                throw new InvalidDataException("Lighting.ZoneSizes: servono Device e Zone");
            if (z.Leds is < 0 or > 1024) throw new InvalidDataException($"Lighting.ZoneSizes {z.Zone}: LED tra 0 e 1024");
        }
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
        .. EffectProfilesV2(),
    ];

    /// <summary>Profili aggiunti con gli effetti in stile Gigabyte (versione 2 dei predefiniti).</summary>
    private static List<LightingProfile> EffectProfilesV2() =>
    [
        new() { Name = "Lampeggio", Effect = EffectType.Flash, Color = "FF0000", PeriodSeconds = 1.5 },
        new() { Name = "Doppio lampeggio", Effect = EffectType.DoubleFlash, Color = "00A0FF", PeriodSeconds = 2 },
        new() { Name = "Sfumatura", Effect = EffectType.Gradient, Color = "FF0080", Color2 = "00C0FF", PeriodSeconds = 6 },
        new() { Name = "Cambio colore", Effect = EffectType.ColorShift, Color = "FF6000", Color2 = "8000FF", PeriodSeconds = 8 },
        new() { Name = "Tricolore", Effect = EffectType.Tricolor, Color = "FF0000", Color2 = "00FF00", Color3 = "0000FF", PeriodSeconds = 6 },
        new() { Name = "Scintille", Effect = EffectType.Dazzle, PeriodSeconds = 4 },
        new() { Name = "Cometa", Effect = EffectType.Comet, Color = "00FFC0", PeriodSeconds = 3 },
    ];

    public const int CurrentDefaultsVersion = 2;

    /// <summary>
    /// Versione dei profili predefiniti gia' aggiunti a questa configurazione. Le configurazioni create
    /// prima di questo campo non lo contengono e valgono 1 (UpgradeDefaults le porta alla versione attuale).
    /// </summary>
    public int DefaultsVersion { get; set; } = 1;

    /// <summary>
    /// Aggiunge i profili predefiniti introdotti dopo la creazione della configurazione (una sola volta:
    /// se poi l'utente li cancella non tornano). Restituisce true se ha aggiunto qualcosa.
    /// </summary>
    public bool UpgradeDefaults()
    {
        if (DefaultsVersion >= CurrentDefaultsVersion) return false;
        bool added = false;
        if (DefaultsVersion < 2)
            foreach (var p in EffectProfilesV2().Where(p => Find(p.Name) == null)) { Profiles.Add(p); added = true; }
        DefaultsVersion = CurrentDefaultsVersion;
        return added;
    }
}
