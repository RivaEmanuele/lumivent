using Lumivent.Core.Fans;

namespace Lumivent.Tests;

public class CalibrationAndConfigTests
{
    private const string Fan = "/lpc/test/0/control/0";
    private static readonly Func<TimeSpan, CancellationToken, Task> NoDelay = (_, ct) =>
    {
        ct.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    };

    private static FanCalibrator Calibrator(FakeFanHardware hw) =>
        new(hw, new SafetySettings(), [FakeFanHardware.Cpu], NoDelay);

    [Fact]
    public async Task Calibrazione_trova_arresto_e_ripartenza()
    {
        var hw = new FakeFanHardware().AddFan(Fan);
        // Si ferma sotto il 20 %, ma da ferma riparte solo dal 30 %.
        bool spinning = true;
        hw.RpmModel = (_, d) =>
        {
            spinning = spinning ? d >= 20 : d >= 30;
            return spinning ? d * 20 : 0;
        };
        var r = await Calibrator(hw).RunAsync(hw.Channels[0]);
        Assert.Equal(2000, r.MaxRpm);
        Assert.Equal(15, r.StopDuty);
        Assert.Equal(30, r.StartDuty);
        Assert.Contains(Fan, hw.Released);
    }

    [Fact]
    public async Task Ventola_che_non_si_ferma_mai()
    {
        var hw = new FakeFanHardware().AddFan(Fan);
        hw.RpmModel = (_, d) => 400 + d * 10;
        var r = await Calibrator(hw).RunAsync(hw.Channels[0]);
        Assert.Null(r.StopDuty);
        Assert.Null(r.StartDuty);
        Assert.Equal(13 + 1, r.Points.Count);
    }

    [Fact]
    public async Task Header_senza_ventola_rifiutato_e_restituito_al_BIOS()
    {
        var hw = new FakeFanHardware().AddFan(Fan);
        hw.Disconnected = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Calibrator(hw).RunAsync(hw.Channels[0]));
        Assert.Contains(Fan, hw.Released);
    }

    [Fact]
    public async Task Temperatura_alta_interrompe_la_calibrazione()
    {
        var hw = new FakeFanHardware().AddFan(Fan);
        hw.RpmModel = (_, d) =>
        {
            if (d <= 40) hw.Temps[FakeFanHardware.Cpu] = 85;   // la CPU scalda mentre la ventola rallenta
            return d * 20;
        };
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Calibrator(hw).RunAsync(hw.Channels[0]));
        Assert.Contains("interrotta", ex.Message);
        Assert.Contains(Fan, hw.Released);
        Assert.DoesNotContain(hw.Writes, w => w.Duty < 40);
    }

    [Fact]
    public async Task Annullamento_restituisce_al_BIOS()
    {
        var hw = new FakeFanHardware().AddFan(Fan);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Calibrator(hw).RunAsync(hw.Channels[0], null, cts.Token));
        Assert.Contains(Fan, hw.Released);
    }

    [Fact]
    public void Configurazione_predefinita_tutto_spento_e_GPU_esclusa()
    {
        var hw = new FakeFanHardware().AddFan(Fan).AddFan("/gpu/0/control/0", gpu: true);
        var cfg = DefaultConfig.Create(hw, FakeFanHardware.Cpu, [FakeFanHardware.Gpu]);
        var f = Assert.Single(cfg.Fans);
        Assert.False(f.Enabled);
        Assert.Equal(new[] { FakeFanHardware.Cpu }, f.SourceSensorIds);
        Assert.Equal(new[] { FakeFanHardware.Cpu, FakeFanHardware.Gpu }, cfg.Safety.CriticalSensorIds);

        var withGpu = DefaultConfig.Create(hw, FakeFanHardware.Cpu, [], includeGpuFans: true);
        Assert.Equal(2, withGpu.Fans.Count);
    }

    [Fact]
    public void Salvataggio_e_rilettura()
    {
        string path = Path.Combine(Path.GetTempPath(), $"lumivent-test-{Guid.NewGuid():N}.json");
        try
        {
            var hw = new FakeFanHardware().AddFan(Fan);
            var cfg = DefaultConfig.Create(hw, FakeFanHardware.Cpu, []);
            cfg.Fans[0].Calibration = new CalibrationResult { MaxRpm = 1800, StopDuty = 10, StartDuty = 20, Points = [new(100, 1800)] };
            ConfigStore.Save(cfg, path);

            var back = ConfigStore.TryLoad(path)!;
            Assert.Equal(cfg.Fans[0].ControlId, back.Fans[0].ControlId);
            Assert.Equal(FanCurve.DefaultPoints, back.Fans[0].Curve);
            Assert.Equal(20, back.Fans[0].Calibration!.StartDuty);
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void File_con_curva_pericolosa_rifiutato()
    {
        string path = Path.Combine(Path.GetTempPath(), $"lumivent-test-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """
                { "Fans": [ { "ControlId": "x", "Name": "x", "Curve": [ {"Temp": 30, "Duty": 20}, {"Temp": 90, "Duty": 30} ] } ] }
                """);
            Assert.Throws<InvalidDataException>(() => ConfigStore.TryLoad(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void File_assente_restituisce_null() =>
        Assert.Null(ConfigStore.TryLoad(Path.Combine(Path.GetTempPath(), "non-esiste-lumivent.json")));
}
