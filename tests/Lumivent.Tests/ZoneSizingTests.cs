using Lumivent.Core.Lighting;

namespace Lumivent.Tests;

public class ZoneSizingTests
{
    private static ZoneInfo Argb(string name, int leds, int max = 1024) =>
        new(2, "B850 AORUS ELITE WIFI7", 0, name, leds, 0, max);

    [Fact]
    public void Zona_ARGB_vuota_riceve_la_dimensione_automatica()
    {
        var plan = ZoneSizing.Plan([Argb("ARGB_V2_1", 0)], new LightingSettings());
        var (zone, leds) = Assert.Single(plan);
        Assert.Equal("ARGB_V2_1", zone.ZoneName);
        Assert.Equal(120, leds);
    }

    [Fact]
    public void Zone_fisse_e_zone_gia_dimensionate_non_si_toccano()
    {
        var zones = new[]
        {
            new ZoneInfo(2, "B850 AORUS ELITE WIFI7", 3, "Chipset Accent", 1, 1, 1),
            Argb("ARGB_V2_2", 40),
        };
        Assert.Empty(ZoneSizing.Plan(zones, new LightingSettings()));
    }

    [Fact]
    public void Dimensione_esplicita_ha_la_precedenza_ed_e_limitata_al_massimo()
    {
        var ls = new LightingSettings
        {
            ZoneSizes = [new ZoneSize { Device = "aorus", Zone = "argb_v2_2", Leds = 5000 }],
        };
        var plan = ZoneSizing.Plan([Argb("ARGB_V2_2", 40, max: 300)], ls);
        Assert.Equal(300, Assert.Single(plan).Leds);
    }

    [Fact]
    public void AutoZoneLeds_zero_disattiva_il_ridimensionamento_automatico()
    {
        Assert.Empty(ZoneSizing.Plan([Argb("ARGB_V2_1", 0)], new LightingSettings { AutoZoneLeds = 0 }));
    }

    [Fact]
    public void Dispositivi_esclusi_per_parte_del_nome()
    {
        var ls = new LightingSettings { ExcludeDevices = ["msi monitor", " G305 ", ""] };
        Assert.True(ls.IsExcluded("MSI Monitor (Gaming Controller)"));
        Assert.True(ls.IsExcluded("G305 Lightspeed Wireless Gaming Mouse"));
        Assert.False(ls.IsExcluded("Corsair Vengeance RGB DDR5"));
        Assert.Empty(ZoneSizing.Plan([new ZoneInfo(5, "MSI Monitor (Gaming Controller)", 0, "Rear", 0, 0, 50)], ls));
    }

    [Fact]
    public void Respiro_con_correzione_gamma_resta_scuro_piu_a_lungo()
    {
        var p = new LightingProfile { Name = "t", Effect = EffectType.Breathing, Color = "FFFFFF", PeriodSeconds = 4 };
        var quarter = EffectEngine.Render(p, 1, 1)[0];   // onda a meta': lineare sarebbe ~54 %, con gamma ~31 %
        Assert.InRange(quarter.R, 60, 100);
    }

    [Fact]
    public void Valori_fuori_intervallo_vengono_rifiutati()
    {
        Assert.Throws<InvalidDataException>(() => new LightingSettings { DramMaxFrameRate = 0 }.Validate());
        Assert.Throws<InvalidDataException>(() => new LightingSettings { ZoneSizes = [new ZoneSize { Device = "x", Zone = "", Leds = 1 }] }.Validate());
    }
}
