using Lumivent.Core.Fans;

namespace Lumivent.Tests;

public class FanControllerTests
{
    private const string Fan = "/lpc/test/0/control/0";
    private DateTime _now = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);

    private (FakeFanHardware hw, FanController ctl, FanProfile profile) Setup(Action<FanProfile>? tweak = null,
                                                                             Action<SafetySettings>? safety = null)
    {
        var hw = new FakeFanHardware().AddFan(Fan);
        var profile = new FanProfile
        {
            ControlId = Fan, Name = "Test", Enabled = true,
            SourceSensorIds = [FakeFanHardware.Cpu],
            RampUpPerSecond = 100, RampDownPerSecond = 100, HysteresisC = 0,
            Calibration = new CalibrationResult { MaxRpm = 2000, StopDuty = 15, StartDuty = 20 },
        };
        tweak?.Invoke(profile);
        var cfg = new LumiventConfig { Fans = [profile] };
        safety?.Invoke(cfg.Safety);
        return (hw, new FanController(hw, cfg, () => _now), profile);
    }

    private FanStatus Tick(FanController ctl, double seconds = 1)
    {
        _now = _now.AddSeconds(seconds);
        return ctl.Tick().Single();
    }

    [Fact]
    public void Segue_la_curva()
    {
        var (hw, ctl, _) = Setup();
        hw.Temps[FakeFanHardware.Cpu] = 70;
        var s = Tick(ctl);
        Assert.Equal(FanState.Auto, s.State);
        Assert.Equal(67.5f, hw.Duty[Fan]!.Value, 3);
    }

    [Fact]
    public void Ventole_disattivate_non_vengono_toccate()
    {
        var (hw, ctl, _) = Setup(p => p.Enabled = false);
        Assert.Empty(ctl.Tick());
        Assert.Empty(hw.Writes);
    }

    [Fact]
    public void Mai_sotto_la_velocita_minima_effettiva()
    {
        // StartDuty 30 → minimo 35 anche se MinDuty e' 25 e la curva chiede 25.
        var (hw, ctl, p) = Setup(p => p.Calibration!.StartDuty = 30);
        hw.Temps[FakeFanHardware.Cpu] = 20;
        Tick(ctl);
        Assert.Equal(35, p.EffectiveMinDuty);
        Assert.Equal(35, hw.Duty[Fan]);
    }

    [Fact]
    public void Rampa_limita_le_variazioni()
    {
        var (hw, ctl, _) = Setup(p => { p.RampUpPerSecond = 10; p.RampDownPerSecond = 5; });
        hw.Temps[FakeFanHardware.Cpu] = 30;
        Tick(ctl);                                  // 25 %
        hw.Temps[FakeFanHardware.Cpu] = 85;         // la curva chiede 100 %
        Tick(ctl);
        Assert.Equal(35, hw.Duty[Fan]);             // +10 in 1 s
        Tick(ctl, 2);
        Assert.Equal(55, hw.Duty[Fan]);             // +20 in 2 s
        hw.Temps[FakeFanHardware.Cpu] = 30;
        Tick(ctl);
        Assert.Equal(50, hw.Duty[Fan]);             // -5 in 1 s
    }

    [Fact]
    public void Isteresi_evita_di_rallentare_per_piccoli_cali()
    {
        var (hw, ctl, _) = Setup(p => p.HysteresisC = 3);
        hw.Temps[FakeFanHardware.Cpu] = 70;
        Tick(ctl);
        Assert.Equal(67.5f, hw.Duty[Fan]!.Value, 3);
        hw.Temps[FakeFanHardware.Cpu] = 68;         // calo di 2 °C: resta com'e'
        Tick(ctl);
        Assert.Equal(67.5f, hw.Duty[Fan]!.Value, 3);
        hw.Temps[FakeFanHardware.Cpu] = 60;         // calo forte: scende (curva a 63 °C)
        Tick(ctl);
        Assert.Equal(new FanCurve(FanCurve.DefaultPoints).Evaluate(63), hw.Duty[Fan]!.Value, 3);
    }

    [Fact]
    public void Temperatura_critica_porta_tutto_al_100_senza_rampa()
    {
        var (hw, ctl, _) = Setup(p => { p.RampUpPerSecond = 1; },
                                 s => s.CriticalSensorIds = [FakeFanHardware.Cpu, FakeFanHardware.Gpu]);
        hw.Temps[FakeFanHardware.Cpu] = 40;
        Tick(ctl);
        hw.Temps[FakeFanHardware.Gpu] = 92;         // la GPU supera i 90 °C
        var s = Tick(ctl);
        Assert.Equal(FanState.Critical, s.State);
        Assert.Equal(100, hw.Duty[Fan]);
        Assert.True(ctl.CriticalActive);

        hw.Temps[FakeFanHardware.Gpu] = 85;         // sotto soglia ma dentro l'isteresi (8 °C)
        Assert.Equal(FanState.Critical, Tick(ctl).State);
        hw.Temps[FakeFanHardware.Gpu] = 80;
        Assert.Equal(FanState.Auto, Tick(ctl).State);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(float.NaN)]
    [InlineData(-128f)]
    [InlineData(255f)]
    public void Sensore_perso_o_assurdo_restituisce_al_BIOS(float? bad)
    {
        var (hw, ctl, _) = Setup();
        Tick(ctl);
        hw.Temps[FakeFanHardware.Cpu] = bad;
        var s = Tick(ctl);
        Assert.Equal(FanState.SensorLost, s.State);
        Assert.Contains(Fan, hw.Released);

        Tick(ctl);
        Assert.Equal(1, hw.ReleaseCalls);           // non ripete il comando a ogni ciclo

        hw.Temps[FakeFanHardware.Cpu] = 50;         // il sensore torna
        Assert.Equal(FanState.Auto, Tick(ctl).State);
    }

    [Fact]
    public void Ventola_ferma_dopo_il_tempo_limite_torna_al_BIOS_e_ci_resta()
    {
        var (hw, ctl, _) = Setup();
        hw.Temps[FakeFanHardware.Cpu] = 80;         // ~90 %
        hw.Disconnected = true;                     // 0 RPM
        // Il primo ciclo fermo avvia il cronometro: per 10 cicli (0-9 s) e' ancora tollerato.
        for (int i = 0; i < 10; i++) Assert.Equal(FanState.Auto, Tick(ctl).State);
        var s = Tick(ctl);
        Assert.Equal(FanState.Stalled, s.State);
        Assert.Contains(Fan, hw.Released);

        hw.Disconnected = false;
        int writes = hw.Writes.Count;
        Assert.Equal(FanState.Stalled, Tick(ctl).State);
        Assert.Equal(writes, hw.Writes.Count);      // nessuna nuova scrittura
    }

    [Fact]
    public void Breve_calo_di_giri_non_e_un_guasto()
    {
        var (hw, ctl, _) = Setup();
        hw.Temps[FakeFanHardware.Cpu] = 80;
        hw.Disconnected = true;
        for (int i = 0; i < 5; i++) Tick(ctl);
        hw.Disconnected = false;
        Tick(ctl);
        hw.Disconnected = true;
        for (int i = 0; i < 5; i++) Assert.Equal(FanState.Auto, Tick(ctl).State);
    }

    [Fact]
    public void Senza_calibrazione_zero_giri_non_e_un_guasto()
    {
        var (hw, ctl, _) = Setup(p => p.Calibration = null);
        hw.Temps[FakeFanHardware.Cpu] = 80;
        hw.Disconnected = true;
        for (int i = 0; i < 20; i++) Assert.Equal(FanState.Auto, Tick(ctl).State);
    }

    [Fact]
    public void Comando_rifiutato_restituisce_al_BIOS()
    {
        var (hw, ctl, _) = Setup();
        hw.RejectWrites = true;
        var s = Tick(ctl);
        Assert.Equal(FanState.Error, s.State);
        Assert.Contains(Fan, hw.Released);
    }

    [Fact]
    public void Controllo_inesistente_non_viene_toccato()
    {
        var (hw, ctl, _) = Setup(p => p.ControlId = "/lpc/altro/0/control/9");
        Assert.Equal(FanState.Error, Tick(ctl).State);
        Assert.Empty(hw.Writes);
    }

    [Fact]
    public void Dispose_restituisce_tutto_al_BIOS()
    {
        var (hw, ctl, _) = Setup();
        Tick(ctl);
        ctl.Dispose();
        Assert.Contains(Fan, hw.Released);
        Assert.Throws<ObjectDisposedException>(() => ctl.Tick());
    }

    [Fact]
    public void Configurazione_non_valida_rifiutata()
    {
        var hw = new FakeFanHardware().AddFan(Fan);
        var cfg = new LumiventConfig
        {
            Fans = [new FanProfile { ControlId = Fan, Name = "x", Enabled = true, SourceSensorIds = [FakeFanHardware.Cpu], MinDuty = 5 }],
        };
        Assert.Throws<InvalidDataException>(() => new FanController(hw, cfg));
    }
}
