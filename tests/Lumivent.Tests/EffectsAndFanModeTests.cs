using Lumivent.Core.Fans;
using Lumivent.Core.Lighting;

namespace Lumivent.Tests;

public class EffectsAndFanModeTests
{
    private static LightingProfile P(EffectType e) =>
        new() { Name = "t", Effect = e, Color = "FF0000", Color2 = "0000FF", Color3 = "00FF00", PeriodSeconds = 4 };

    [Theory]
    [InlineData(EffectType.Flash)]
    [InlineData(EffectType.DoubleFlash)]
    [InlineData(EffectType.Gradient)]
    [InlineData(EffectType.ColorShift)]
    [InlineData(EffectType.Tricolor)]
    [InlineData(EffectType.Dazzle)]
    [InlineData(EffectType.Comet)]
    public void Nuovi_effetti_sono_animati_e_deterministici(EffectType e)
    {
        var p = P(e);
        Assert.True(p.IsAnimated);
        Assert.Equal(EffectEngine.Render(p, 12, 1.3), EffectEngine.Render(p, 12, 1.3));
        Assert.Equal(12, EffectEngine.Render(p, 12, 0.7).Length);
    }

    [Fact]
    public void Lampeggio_acceso_a_inizio_ciclo_spento_dopo()
    {
        var p = P(EffectType.Flash);
        Assert.Equal(new Rgb(255, 0, 0), EffectEngine.Render(p, 1, 0.1)[0]);
        Assert.Equal(default, EffectEngine.Render(p, 1, 2)[0]);
    }

    [Fact]
    public void Doppio_lampeggio_ha_due_impulsi()
    {
        var p = P(EffectType.DoubleFlash);
        Assert.NotEqual(default, EffectEngine.Render(p, 1, 0.1)[0]);   // 2,5 % del ciclo
        Assert.Equal(default, EffectEngine.Render(p, 1, 0.5)[0]);      // 12,5 %: pausa
        Assert.NotEqual(default, EffectEngine.Render(p, 1, 0.85)[0]);  // ~21 %: secondo impulso
        Assert.Equal(default, EffectEngine.Render(p, 1, 2)[0]);
    }

    [Fact]
    public void Cambio_colore_va_dal_primo_al_secondo()
    {
        var p = P(EffectType.ColorShift);
        Assert.Equal(new Rgb(255, 0, 0), EffectEngine.Render(p, 1, 0)[0]);
        Assert.Equal(new Rgb(0, 0, 255), EffectEngine.Render(p, 1, 2)[0]);
    }

    [Fact]
    public void Tricolore_usa_i_tre_colori()
    {
        var f = EffectEngine.Render(P(EffectType.Tricolor), 6, 0);
        Assert.Equal(new Rgb(255, 0, 0), f[0]);
        Assert.Equal(new Rgb(0, 0, 255), f[2]);
        Assert.Equal(new Rgb(0, 255, 0), f[4]);
    }

    [Fact]
    public void Configurazioni_vecchie_ricevono_i_nuovi_profili_una_volta()
    {
        var ls = new LightingSettings { Profiles = [new LightingProfile { Name = "Mio" }] };
        Assert.True(ls.UpgradeDefaults());
        Assert.NotNull(ls.Find("Cometa"));
        ls.Profiles.RemoveAll(p => p.Name == "Cometa");
        Assert.False(ls.UpgradeDefaults());
        Assert.Null(ls.Find("Cometa"));
    }

    [Theory]
    [InlineData(FanMode.Silent, 60, 30)]
    [InlineData(FanMode.Normal, 50, 35)]
    [InlineData(FanMode.FullSpeed, 30, 100)]
    public void Modalita_ventole_usano_la_curva_prevista(FanMode mode, float temp, float duty)
    {
        var custom = new List<CurvePoint> { new(20, 60), new(80, 100) };
        Assert.Equal(duty, new FanCurve(FanCurve.For(mode, custom)).Evaluate(temp), 3);
        Assert.Equal(60, new FanCurve(FanCurve.For(FanMode.Custom, custom)).Evaluate(10), 3);
    }

    [Fact]
    public void Silent_e_piu_lenta_di_Normal_e_tutte_arrivano_al_100()
    {
        var silent = new FanCurve(FanCurve.SilentPoints);
        var normal = new FanCurve(FanCurve.DefaultPoints);
        foreach (var t in new float[] { 40, 55, 65, 75 })
            Assert.True(silent.Evaluate(t) <= normal.Evaluate(t));
        Assert.Equal(100, silent.Evaluate(95));
        Assert.Equal(100, new FanCurve(FanCurve.FullSpeedPoints).Evaluate(20));
    }
}
