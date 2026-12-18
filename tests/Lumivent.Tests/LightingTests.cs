using Lumivent.Core.Fans;
using Lumivent.Core.Lighting;

namespace Lumivent.Tests;

public class LightingTests
{
    private static LightingProfile P(EffectType e, Action<LightingProfile>? tweak = null)
    {
        var p = new LightingProfile { Name = "t", Effect = e, Color = "FF8000", Color2 = "0000FF", PeriodSeconds = 4 };
        tweak?.Invoke(p);
        p.Validate();
        return p;
    }

    // --- Rgb -------------------------------------------------------------------

    [Theory]
    [InlineData(0, 255, 0, 0)]
    [InlineData(120, 0, 255, 0)]
    [InlineData(240, 0, 0, 255)]
    [InlineData(360, 255, 0, 0)]
    [InlineData(-120, 0, 0, 255)]
    [InlineData(60, 255, 255, 0)]
    public void Hsv_tinte_principali(double hue, byte r, byte g, byte b) =>
        Assert.Equal(new Rgb(r, g, b), Rgb.FromHsv(hue, 1, 1));

    [Fact]
    public void Lerp_e_scala()
    {
        Assert.Equal(new Rgb(128, 64, 0), new Rgb(255, 128, 0).Scale(0.5));
        Assert.Equal(new Rgb(100, 0, 50), Rgb.Lerp(new Rgb(200, 0, 0), new Rgb(0, 0, 100), 0.5));
        Assert.Equal(new Rgb(0, 0, 100), Rgb.Lerp(new Rgb(200, 0, 0), new Rgb(0, 0, 100), 7)); // limitato a 1
    }

    [Fact]
    public void Esadecimale_andata_e_ritorno()
    {
        Assert.True(Rgb.TryParse("#0a1B2c", out var c));
        Assert.Equal("0A1B2C", c.ToHex());
        Assert.False(Rgb.TryParse("12345", out _));
        Assert.Throws<FormatException>(() => Rgb.Parse("ZZZZZZ"));
    }

    // --- Effetti ---------------------------------------------------------------

    [Fact]
    public void Statico_con_luminosita()
    {
        var f = EffectEngine.Render(P(EffectType.Static, p => p.Brightness = 50), 3, 10);
        Assert.All(f, c => Assert.Equal(new Rgb(128, 64, 0), c));
    }

    [Fact]
    public void Spento_tutto_nero() =>
        Assert.All(EffectEngine.Render(P(EffectType.Off), 5, 1), c => Assert.Equal(Rgb.Black, c));

    [Fact]
    public void Nessun_LED_nessun_fotogramma() =>
        Assert.Empty(EffectEngine.Render(P(EffectType.Rainbow), 0, 1));

    [Fact]
    public void Respiro_minimo_a_inizio_ciclo_massimo_a_meta()
    {
        var p = P(EffectType.Breathing);
        var low = EffectEngine.Render(p, 1, 0)[0];
        var high = EffectEngine.Render(p, 1, 2)[0];       // meta' del periodo di 4 s
        var again = EffectEngine.Render(p, 1, 4)[0];      // ciclo completo
        Assert.Equal(new Rgb(255, 128, 0), high);
        Assert.True(low.R is > 0 and < 30);               // ~8 %, mai spento del tutto
        Assert.Equal(low, again);
    }

    [Fact]
    public void Ciclo_colori_uguale_su_tutti_i_LED_e_cambia_nel_tempo()
    {
        var p = P(EffectType.ColorCycle);
        var a = EffectEngine.Render(p, 4, 0);
        var b = EffectEngine.Render(p, 4, 4.0 / 3);       // un terzo di giro: da rosso a verde
        Assert.All(a, c => Assert.Equal(new Rgb(255, 0, 0), c));
        Assert.All(b, c => Assert.Equal(new Rgb(0, 255, 0), c));
    }

    [Fact]
    public void Arcobaleno_distribuisce_le_tinte_lungo_i_LED()
    {
        var f = EffectEngine.Render(P(EffectType.Rainbow), 3, 0);
        Assert.Equal(new Rgb(255, 0, 0), f[0]);
        Assert.Equal(new Rgb(0, 255, 0), f[1]);
        Assert.Equal(new Rgb(0, 0, 255), f[2]);
        Assert.Equal(f, EffectEngine.Render(P(EffectType.Rainbow), 3, 4)); // periodico
    }

    [Theory]
    [InlineData(20f, 255, 128, 0)]     // sotto il minimo: colore freddo
    [InlineData(40f, 255, 128, 0)]
    [InlineData(60f, 128, 64, 128)]    // a meta'
    [InlineData(80f, 0, 0, 255)]
    [InlineData(99f, 0, 0, 255)]       // oltre il massimo: colore caldo
    public void Temperatura_sfuma_tra_i_due_colori(float temp, byte r, byte g, byte b) =>
        Assert.Equal(new Rgb(r, g, b), EffectEngine.Render(P(EffectType.Temperature), 1, 0, temp)[0]);

    [Fact]
    public void Temperatura_senza_sensore_usa_il_colore_freddo()
    {
        var p = P(EffectType.Temperature);
        Assert.Equal(new Rgb(255, 128, 0), EffectEngine.Render(p, 1, 0, null)[0]);
        Assert.Equal(new Rgb(255, 128, 0), EffectEngine.Render(p, 1, 0, float.NaN)[0]);
    }

    [Fact]
    public void Solo_gli_effetti_in_movimento_sono_animati()
    {
        Assert.True(P(EffectType.Rainbow).IsAnimated);
        Assert.True(P(EffectType.Breathing).IsAnimated);
        Assert.False(P(EffectType.Static).IsAnimated);
        Assert.False(P(EffectType.Temperature).IsAnimated);
    }

    // --- Validazione e configurazione -----------------------------------------

    [Theory]
    [InlineData("Color", "XYZ")]
    [InlineData("PeriodSeconds", "0.1")]
    [InlineData("Brightness", "150")]
    [InlineData("MinTemperature", "90")]   // minima >= massima (80)
    [InlineData("Name", "")]
    public void Profili_non_validi_rifiutati(string field, string value)
    {
        var p = new LightingProfile { Name = "x" };
        switch (field)
        {
            case "Color": p.Color = value; break;
            case "PeriodSeconds": p.PeriodSeconds = double.Parse(value, System.Globalization.CultureInfo.InvariantCulture); break;
            case "Brightness": p.Brightness = int.Parse(value); break;
            case "MinTemperature": p.MinTemperature = float.Parse(value); break;
            case "Name": p.Name = value; break;
        }
        Assert.Throws<InvalidDataException>(p.Validate);
    }

    [Fact]
    public void Predefiniti_validi_e_nessun_profilo_attivo()
    {
        var ls = new LightingSettings();
        ls.Validate();
        Assert.Null(ls.ActiveProfile);           // Lumivent non tocca le luci finche' non lo chiedi
        Assert.True(ls.Profiles.Count >= 5);
        Assert.NotNull(ls.Find("arcobaleno"));   // ricerca senza maiuscole/minuscole
    }

    [Fact]
    public void Profilo_attivo_inesistente_o_nomi_doppi_rifiutati()
    {
        Assert.Throws<InvalidDataException>(() => new LightingSettings { ActiveProfile = "Disco" }.Validate());
        var dup = new LightingSettings();
        dup.Profiles.Add(new LightingProfile { Name = "BIANCO" });
        Assert.Throws<InvalidDataException>(dup.Validate);
        Assert.Throws<InvalidDataException>(() => new LightingSettings { FrameRate = 100 }.Validate());
    }

    [Fact]
    public void Configurazione_con_luci_salvata_e_riletta()
    {
        string path = Path.Combine(Path.GetTempPath(), $"lumivent-test-{Guid.NewGuid():N}.json");
        try
        {
            var cfg = new LumiventConfig();
            cfg.Lighting.ActiveProfile = "Temperatura CPU";
            cfg.Lighting.Profiles.Add(new LightingProfile { Name = "Solo RAM", Effect = EffectType.Breathing, Devices = [2, 3] });
            ConfigStore.Save(cfg, path);

            string json = File.ReadAllText(path);
            Assert.Contains("\"Breathing\"", json);      // enum leggibili nel file
            var back = ConfigStore.TryLoad(path)!;
            Assert.Equal("Temperatura CPU", back.Lighting.ActiveProfile);
            var ram = back.Lighting.Find("solo ram")!;
            Assert.Equal(EffectType.Breathing, ram.Effect);
            Assert.Equal(new[] { 2, 3 }, ram.Devices);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Configurazione_della_Fase_2_senza_luci_si_legge_ancora()
    {
        string path = Path.Combine(Path.GetTempPath(), $"lumivent-test-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """{ "Version": 1, "Fans": [] }""");
            var cfg = ConfigStore.TryLoad(path)!;
            Assert.Null(cfg.Lighting.ActiveProfile);
            Assert.NotEmpty(cfg.Lighting.Profiles);
        }
        finally { File.Delete(path); }
    }
}
