namespace Lumivent.Core.Fans;

/// <summary>Un punto della curva: a <paramref name="Temp"/> °C la ventola gira al <paramref name="Duty"/> %.</summary>
public sealed record CurvePoint(float Temp, float Duty);

/// <summary>Modalita' ventole come in Gigabyte Control Center; Custom usa la curva di ciascuna ventola.</summary>
public enum FanMode { Silent, Normal, FullSpeed, Custom }

/// <summary>
/// Curva temperatura → velocita' (in %), con interpolazione lineare tra i punti.
/// Sotto il primo punto vale il primo, sopra l'ultimo vale l'ultimo.
/// </summary>
public sealed class FanCurve
{
    public IReadOnlyList<CurvePoint> Points { get; }

    public FanCurve(IEnumerable<CurvePoint> points)
    {
        var list = points.OrderBy(p => p.Temp).ToList();
        Validate(list);
        Points = list;
    }

    /// <summary>Curva prudente di partenza per la CPU: silenziosa a riposo, 100% a 85 °C.</summary>
    public static IReadOnlyList<CurvePoint> DefaultPoints { get; } = new[]
    {
        new CurvePoint(30, 25),
        new CurvePoint(50, 35),
        new CurvePoint(65, 55),
        new CurvePoint(75, 80),
        new CurvePoint(85, 100),
    };

    /// <summary>"Silent": resta bassa piu' a lungo e accelera solo quando serve davvero.</summary>
    public static IReadOnlyList<CurvePoint> SilentPoints { get; } = new[]
    {
        new CurvePoint(40, 20),
        new CurvePoint(60, 30),
        new CurvePoint(70, 45),
        new CurvePoint(80, 70),
        new CurvePoint(90, 100),
    };

    /// <summary>"Full Speed": sempre al massimo.</summary>
    public static IReadOnlyList<CurvePoint> FullSpeedPoints { get; } = new[]
    {
        new CurvePoint(0, 100),
        new CurvePoint(110, 100),
    };

    /// <summary>Curva da usare per una ventola secondo la modalita' scelta (Custom = la sua curva personale).</summary>
    public static IReadOnlyList<CurvePoint> For(FanMode mode, IReadOnlyList<CurvePoint> custom) => mode switch
    {
        FanMode.Silent => SilentPoints,
        FanMode.Normal => DefaultPoints,
        FanMode.FullSpeed => FullSpeedPoints,
        _ => custom,
    };

    public float Evaluate(float temp)
    {
        if (float.IsNaN(temp)) throw new ArgumentException("temperatura non valida", nameof(temp));
        if (temp <= Points[0].Temp) return Points[0].Duty;
        for (int i = 1; i < Points.Count; i++)
        {
            var b = Points[i];
            if (temp <= b.Temp)
            {
                var a = Points[i - 1];
                float t = (temp - a.Temp) / (b.Temp - a.Temp);
                return a.Duty + t * (b.Duty - a.Duty);
            }
        }
        return Points[^1].Duty;
    }

    /// <summary>
    /// Regole di sicurezza: almeno 2 punti, temperature crescenti e plausibili, velocita' tra 0 e 100
    /// e mai decrescente (una curva che rallenta quando scalda e' quasi sempre un errore di battitura).
    /// </summary>
    public static void Validate(IReadOnlyList<CurvePoint> sorted)
    {
        if (sorted.Count < 2) throw new ArgumentException("la curva deve avere almeno 2 punti");
        for (int i = 0; i < sorted.Count; i++)
        {
            var p = sorted[i];
            if (float.IsNaN(p.Temp) || p.Temp < 0 || p.Temp > 110)
                throw new ArgumentException($"temperatura fuori intervallo (0-110 °C): {p.Temp}");
            if (float.IsNaN(p.Duty) || p.Duty < 0 || p.Duty > 100)
                throw new ArgumentException($"velocita' fuori intervallo (0-100 %): {p.Duty}");
            if (i > 0 && p.Temp <= sorted[i - 1].Temp)
                throw new ArgumentException($"due punti con la stessa temperatura: {p.Temp} °C");
            if (i > 0 && p.Duty < sorted[i - 1].Duty)
                throw new ArgumentException($"la velocita' non puo' scendere quando la temperatura sale ({sorted[i - 1].Temp} → {p.Temp} °C)");
        }
        if (sorted[^1].Duty < 50)
            throw new ArgumentException("l'ultimo punto della curva deve arrivare almeno al 50 %");
    }
}
