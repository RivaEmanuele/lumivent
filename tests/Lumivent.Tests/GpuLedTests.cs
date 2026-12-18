using Lumivent.Core.Lighting;
using Lumivent.Core.Lighting.Gpu;

namespace Lumivent.Tests;

public class GpuLedTests
{
    [Fact]
    public void Pacchetto_di_identificazione_e_64_byte_10_01()
    {
        var p = GigabyteBlackwellGpu.DetectFrame();
        Assert.Equal(64, p.Length);
        Assert.Equal(0x10, p[0]);
        Assert.Equal(0x01, p[1]);
        Assert.All(p.Skip(2), b => Assert.Equal(0, b));
    }

    [Theory]
    [InlineData(new byte[] { 0x01, 0x01, 0x01, 0x00 }, true)]
    [InlineData(new byte[] { 0x01, 0x01, 0x01, 0x10 }, true)]
    [InlineData(new byte[] { 0x01, 0x02, 0x01, 0x00 }, true)]
    [InlineData(new byte[] { 0x00, 0x00, 0x00, 0x00 }, false)]
    [InlineData(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, false)]
    public void Risposta_di_identificazione(byte[] reply, bool valid) =>
        Assert.Equal(valid, GigabyteBlackwellGpu.IsValidDetectReply(reply));

    [Fact]
    public void Pacchetto_colore_diretto()
    {
        var p = GigabyteBlackwellGpu.ColorFrame(3, new Rgb(0x11, 0x22, 0x33));
        Assert.Equal(64, p.Length);
        Assert.Equal(new byte[] { 0x16, 0x01, 0x00, 0x03, 0x0A, 0x11, 0x22, 0x33, 0x00, 0x03, 0x00 }, p[..11]);
        Assert.All(p.Skip(11), b => Assert.Equal(0, b));
        Assert.Throws<ArgumentOutOfRangeException>(() => GigabyteBlackwellGpu.ColorFrame(6, default));
    }

    [Fact]
    public void Velocita_scheda_video_validata()
    {
        Assert.Throws<InvalidDataException>(() => new LightingSettings { GpuMaxFrameRate = 0 }.Validate());
        new LightingSettings().Validate();
    }
}
