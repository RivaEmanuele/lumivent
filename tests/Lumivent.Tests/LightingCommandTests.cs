using System.Text.Json;
using Lumivent.Core.Ipc;
using Lumivent.Core.Lighting;

namespace Lumivent.Tests;

public class LightingCommandTests
{
    [Fact]
    public void Comando_lighting_passa_intatto_sulla_pipe()
    {
        var p = new LightingProfile
        {
            Name = "Personalizzato", Effect = EffectType.Tricolor, Color = "FF0000", Color2 = "00FF00", Color3 = "0000FF",
            PeriodSeconds = 3.5, Brightness = 60, Devices = [0, 2, 1000],
        };
        var json = JsonSerializer.Serialize(new IpcRequest(IpcProtocol.Commands.Lighting, Lighting: p), IpcProtocol.Json);
        Assert.Contains("\"command\":\"lighting\"", json);
        Assert.Contains("\"Tricolor\"", json);

        var back = JsonSerializer.Deserialize<IpcRequest>(json, IpcProtocol.Json)!;
        Assert.Equal(EffectType.Tricolor, back.Lighting!.Effect);
        Assert.Equal("0000FF", back.Lighting.Color3);
        Assert.Equal(60, back.Lighting.Brightness);
        Assert.Equal([0, 2, 1000], back.Lighting.Devices!);
    }

    [Fact]
    public void Scheda_video_indice_1000_e_valida()
    {
        var p = new LightingProfile { Name = "x", Devices = [1000] };
        p.Validate();
        Assert.Throws<InvalidDataException>(() => new LightingProfile { Name = "x", Devices = [1001] }.Validate());
    }
}
