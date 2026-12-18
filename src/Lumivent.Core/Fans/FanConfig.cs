using System.Text.Json;
using System.Text.Json.Serialization;
using Lumivent.Core.Lighting;

namespace Lumivent.Core.Fans;

/// <summary>Configurazione salvata in %ProgramData%\Lumivent\config.json.</summary>
public sealed class LumiventConfig
{
    public int Version { get; set; } = 1;
    public SafetySettings Safety { get; set; } = new();
    /// <summary>
    /// Silent / Normal / Full Speed valgono per tutte le ventole attive; Custom usa la curva di ciascuna.
    /// Le regole di sicurezza (velocita' minima, soglia critica, ventola ferma) valgono sempre.
    /// </summary>
    public FanMode FanMode { get; set; } = FanMode.Custom;
    public List<FanProfile> Fans { get; set; } = new();
    public LightingSettings Lighting { get; set; } = new();

    /// <summary>Controlla tutti i valori; solleva un'eccezione con un messaggio leggibile se qualcosa non va.</summary>
    public void Validate()
    {
        Safety.Validate();
        Lighting.Validate();
        foreach (var f in Fans) f.Validate();
        var dup = Fans.GroupBy(f => f.ControlId).FirstOrDefault(g => g.Count() > 1);
        if (dup != null) throw new InvalidDataException($"la ventola {dup.Key} compare due volte");
    }
}

public sealed class SafetySettings
{
    /// <summary>Oltre questa temperatura tutte le ventole gestite vanno subito al 100 %.</summary>
    public float CriticalTemperature { get; set; } = 90;
    /// <summary>La modalita' critica finisce solo quando si scende di questi gradi sotto la soglia.</summary>
    public float CriticalHysteresis { get; set; } = 8;
    /// <summary>Sensori sorvegliati per la soglia critica (vuoto = i sensori di tutte le ventole).</summary>
    public List<string> CriticalSensorIds { get; set; } = new();
    /// <summary>Sotto questi giri una ventola che dovrebbe girare e' considerata ferma.</summary>
    public float StallRpm { get; set; } = 150;
    /// <summary>Il controllo "ventola ferma" scatta solo se la velocita' richiesta e' almeno questa.</summary>
    public float StallCheckMinDuty { get; set; } = 40;
    public double StallSeconds { get; set; } = 10;
    /// <summary>La calibrazione si interrompe se una temperatura sorvegliata supera questo valore.</summary>
    public float CalibrationAbortTemperature { get; set; } = 80;

    public void Validate()
    {
        if (CriticalTemperature is < 60 or > 105) throw new InvalidDataException("CriticalTemperature deve essere tra 60 e 105 °C");
        if (CriticalHysteresis is < 1 or > 30) throw new InvalidDataException("CriticalHysteresis deve essere tra 1 e 30 °C");
        if (CalibrationAbortTemperature is < 50 or > 95) throw new InvalidDataException("CalibrationAbortTemperature deve essere tra 50 e 95 °C");
        if (StallSeconds is < 3 or > 120) throw new InvalidDataException("StallSeconds deve essere tra 3 e 120");
    }
}

public sealed class FanProfile
{
    public string ControlId { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Se false Lumivent non tocca la ventola (resta al BIOS). Si attiva solo dopo la calibrazione.</summary>
    public bool Enabled { get; set; }
    /// <summary>Sensori di temperatura che guidano la curva: si usa il piu' caldo.</summary>
    public List<string> SourceSensorIds { get; set; } = new();
    public List<CurvePoint> Curve { get; set; } = FanCurve.DefaultPoints.ToList();
    /// <summary>Velocita' minima mai superata verso il basso (sotto, la ventola potrebbe fermarsi).</summary>
    public float MinDuty { get; set; } = 25;
    /// <summary>Gradi di cui la temperatura deve scendere prima di rallentare (evita su e giu' continui).</summary>
    public float HysteresisC { get; set; } = 3;
    public float RampUpPerSecond { get; set; } = 20;
    public float RampDownPerSecond { get; set; } = 5;
    public CalibrationResult? Calibration { get; set; }

    /// <summary>Velocita' minima effettiva: la maggiore tra MinDuty e la soglia di avvio misurata (+5 %).</summary>
    public float EffectiveMinDuty =>
        Math.Clamp(Math.Max(MinDuty, (Calibration?.StartDuty ?? 0) + 5), 0, 100);

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ControlId)) throw new InvalidDataException("ventola senza ControlId");
        try { FanCurve.Validate(Curve.OrderBy(p => p.Temp).ToList()); }
        catch (ArgumentException ex) { throw new InvalidDataException($"curva di '{Name}': {ex.Message}"); }
        if (MinDuty is < 15 or > 100) throw new InvalidDataException($"MinDuty di '{Name}' deve essere tra 15 e 100 %");
        if (HysteresisC is < 0 or > 15) throw new InvalidDataException($"HysteresisC di '{Name}' deve essere tra 0 e 15 °C");
        if (RampUpPerSecond is < 1 or > 100 || RampDownPerSecond is < 1 or > 100)
            throw new InvalidDataException($"velocita' di rampa di '{Name}' tra 1 e 100 %/s");
        if (Enabled && SourceSensorIds.Count == 0)
            throw new InvalidDataException($"'{Name}' e' attiva ma non ha sensori di temperatura");
    }
}

public static class ConfigStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Lumivent", "config.json");

    public static LumiventConfig? TryLoad(string? path = null)
    {
        path ??= DefaultPath;
        if (!File.Exists(path)) return null;
        var cfg = JsonSerializer.Deserialize<LumiventConfig>(File.ReadAllText(path), Json)
                  ?? throw new InvalidDataException("config.json vuoto");
        cfg.Lighting.UpgradeDefaults();
        cfg.Validate();
        return cfg;
    }

    public static void Save(LumiventConfig cfg, string? path = null)
    {
        cfg.Validate();
        path ??= DefaultPath;
        string dir = Path.GetDirectoryName(path)!;
        if (string.Equals(path, DefaultPath, StringComparison.OrdinalIgnoreCase)) DataDirectorySecurity.Apply(dir);
        Directory.CreateDirectory(dir);
        // Scrittura atomica: un'interruzione a meta' non lascia un file corrotto.
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(cfg, Json));
        File.Move(tmp, path, overwrite: true);
    }
}
