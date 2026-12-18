using OpenRGB.NET;

namespace Lumivent.Core.Lighting;

public sealed record LightingDevice(int Index, string Name, string Type, string Vendor, int LedCount, IReadOnlyList<string> Zones, IReadOnlyList<string> Modes, string ActiveMode);

/// <summary>Client verso il server OpenRGB locale: elenco dispositivi e colori.</summary>
public sealed class LightingController : IDisposable
{
    private readonly OpenRgbClient _client;

    public LightingController(int port = OpenRgbServerHost.DefaultPort, int timeoutMs = 2000)
    {
        _client = new OpenRgbClient("127.0.0.1", port, "Lumivent", true, timeoutMs, 4);
    }

    public string ProtocolVersion => _client.CommonProtocolVersion.ToString() ?? "?";

    /// <summary>
    /// Attende che il rilevamento dei dispositivi di OpenRGB sia finito:
    /// il numero di controller deve restare stabile per 'stableFor'.
    /// </summary>
    public async Task<int> WaitForDetectionAsync(TimeSpan timeout, TimeSpan stableFor, CancellationToken ct = default)
    {
        var deadline = DateTime.UtcNow + timeout;
        int last = -1;
        var stableSince = DateTime.UtcNow;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            int n = _client.GetControllerCount();
            if (n != last) { last = n; stableSince = DateTime.UtcNow; }
            else if (n > 0 && DateTime.UtcNow - stableSince >= stableFor) return n;
            await Task.Delay(500, ct);
        }
        return Math.Max(last, 0);
    }

    public IReadOnlyList<LightingDevice> GetDevices()
    {
        return _client.GetAllControllerData().Select(d => new LightingDevice(
            d.Index,
            d.Name,
            d.Type.ToString(),
            d.Vendor ?? "",
            d.Leds.Length,
            d.Zones.Select(z => $"{z.Name} ({z.LedCount} LED)").ToList(),
            d.Modes.Select(m => m.Name).ToList(),
            d.ActiveMode.Name)).ToList();
    }

    /// <summary>Imposta un colore fisso su tutti i LED di tutti i dispositivi (o di uno solo).</summary>
    public int SetStaticColor(byte r, byte g, byte b, int? onlyDevice = null)
    {
        int done = 0;
        foreach (var d in _client.GetAllControllerData())
        {
            if (onlyDevice.HasValue && d.Index != onlyDevice.Value) continue;
            if (d.Leds.Length == 0) continue;
            _client.SetCustomMode(d.Index);
            var colors = Enumerable.Repeat(new Color(r, g, b), d.Leds.Length).ToArray();
            _client.UpdateLeds(d.Index, colors);
            done++;
        }
        return done;
    }

    /// <summary>Indice, nome e numero di LED di ogni dispositivo (per gli effetti).</summary>
    public IReadOnlyList<(int Index, string Name, int LedCount)> GetLedLayout() =>
        _client.GetAllControllerData().Select(d => (d.Index, d.Name, d.Leds.Length)).ToList();

    /// <summary>Mette il dispositivo in modalita' "Direct/Custom" (necessario prima di <see cref="SetLeds"/>).</summary>
    public void PrepareDirect(int device) => _client.SetCustomMode(device);

    public void SetLeds(int device, ReadOnlySpan<Rgb> colors)
    {
        var buf = new Color[colors.Length];
        for (int i = 0; i < colors.Length; i++) buf[i] = new Color(colors[i].R, colors[i].G, colors[i].B);
        _client.UpdateLeds(device, buf);
    }

    public void Dispose() => _client.Dispose();
}
