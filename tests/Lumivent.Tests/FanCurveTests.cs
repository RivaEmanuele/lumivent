using Lumivent.Core.Fans;

namespace Lumivent.Tests;

public class FanCurveTests
{
    private static FanCurve Curve() => new(FanCurve.DefaultPoints);

    [Theory]
    [InlineData(10, 25)]     // sotto il primo punto
    [InlineData(30, 25)]
    [InlineData(40, 30)]     // a meta' tra 30→25 e 50→35
    [InlineData(70, 67.5)]   // a meta' tra 65→55 e 75→80
    [InlineData(85, 100)]
    [InlineData(105, 100)]   // sopra l'ultimo punto
    public void Evaluate_interpola_linearmente(float temp, float expected) =>
        Assert.Equal(expected, Curve().Evaluate(temp), 3);

    [Fact]
    public void Punti_non_ordinati_vengono_ordinati() =>
        Assert.Equal(25, new FanCurve([new(80, 100), new(30, 25)]).Evaluate(20));

    [Fact]
    public void Curva_che_scende_e_rifiutata() =>
        Assert.Throws<ArgumentException>(() => new FanCurve([new(30, 60), new(60, 40), new(80, 100)]));

    [Fact]
    public void Temperature_duplicate_rifiutate() =>
        Assert.Throws<ArgumentException>(() => new FanCurve([new(30, 30), new(30, 40), new(80, 100)]));

    [Fact]
    public void Ultimo_punto_troppo_basso_rifiutato() =>
        Assert.Throws<ArgumentException>(() => new FanCurve([new(30, 20), new(90, 40)]));

    [Theory]
    [InlineData(-5, 30)]
    [InlineData(40, 120)]
    [InlineData(40, -1)]
    public void Valori_fuori_intervallo_rifiutati(float t, float d) =>
        Assert.Throws<ArgumentException>(() => new FanCurve([new(t, d), new(95, 100)]));

    [Fact]
    public void Un_solo_punto_rifiutato() =>
        Assert.Throws<ArgumentException>(() => new FanCurve([new(50, 100)]));
}
