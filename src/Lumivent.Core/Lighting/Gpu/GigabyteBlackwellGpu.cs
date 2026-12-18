namespace Lumivent.Core.Lighting.Gpu;

/// <summary>
/// LED delle schede video Gigabyte serie RTX 50 ("Blackwell", es. AORUS RTX 5070 MASTER):
/// controller I2C all'indirizzo 0x75 della scheda, pacchetti da 64 byte. Il protocollo e' quello
/// documentato dal progetto OpenRGB (GigabyteRGBFusion2BlackwellGPUController); questa e' un'implementazione
/// indipendente limitata al colore diretto per zona. Non scrive mai nella memoria permanente della
/// scheda (nessun comando di salvataggio): al riavvio la scheda torna alla sua ultima impostazione.
/// </summary>
public sealed class GigabyteBlackwellGpu
{
    public const byte Address = 0x75;
    public const ushort NvidiaVendor = 0x10DE;
    public const ushort GigabyteSubVendor = 0x1458;

    /// <summary>Zone hardware a cui si invia il colore: come fa Gigabyte Control Center, sempre 6.</summary>
    public const int Zones = 6;

    private const byte RegColor = 0x16;     // colore diretto, aggiornamenti rapidi
    private const byte ModeDirect = 0x00;
    private const byte SpeedNormal = 0x03;
    private const byte BrightnessMax = 0x0A;

    /// <summary>Modelli noti (sottosistema PCI Gigabyte) e nome mostrato.</summary>
    public static readonly IReadOnlyDictionary<ushort, string> KnownModels = new Dictionary<ushort, string>
    {
        [0x4175] = "Gigabyte AORUS GeForce RTX 5070 MASTER",
    };

    private readonly NvApiI2c _bus;
    private readonly NvApiI2c.GpuInfo _gpu;
    private Rgb[]? _last;

    public string Name { get; }

    private GigabyteBlackwellGpu(NvApiI2c bus, NvApiI2c.GpuInfo gpu, string name)
    {
        _bus = bus;
        _gpu = gpu;
        Name = name;
    }

    /// <summary>Pacchetto di identificazione: il controller risponde 01 01|02 01 xx.</summary>
    public static byte[] DetectFrame()
    {
        var p = new byte[64];
        p[0] = 0x10;
        p[1] = 0x01;
        return p;
    }

    public static bool IsValidDetectReply(ReadOnlySpan<byte> r) =>
        r.Length >= 3 && r[0] == 0x01 && (r[1] == 0x01 || r[1] == 0x02) && r[2] == 0x01;

    /// <summary>Pacchetto "colore diretto" per una zona: TYPE 01 MODE SPD BRT R G B 00 ZONE 00 ...</summary>
    public static byte[] ColorFrame(int zone, Rgb c)
    {
        if (zone is < 0 or >= Zones) throw new ArgumentOutOfRangeException(nameof(zone));
        var p = new byte[64];
        p[0] = RegColor;
        p[1] = 0x01;
        p[2] = ModeDirect;
        p[3] = SpeedNormal;
        p[4] = BrightnessMax;
        p[5] = c.R;
        p[6] = c.G;
        p[7] = c.B;
        p[9] = (byte)zone;
        p[10] = 0; // nessun colore per-LED: tutta la zona prende il colore dei byte 5-7
        return p;
    }

    /// <summary>
    /// Solo schede NVIDIA con sottosistema Gigabyte: sulle altre non si scrive nulla sul bus.
    /// Restituisce il dispositivo se il controller risponde correttamente all'identificazione.
    /// </summary>
    public static GigabyteBlackwellGpu? Detect(NvApiI2c bus, NvApiI2c.GpuInfo gpu, out string report)
    {
        if (gpu.VendorId != NvidiaVendor || gpu.SubVendor != GigabyteSubVendor)
        {
            report = $"{gpu}: non e' una scheda NVIDIA Gigabyte, ignorata";
            return null;
        }
        int w = bus.Write(gpu, Address, DetectFrame());
        var reply = new byte[4];
        int r = bus.Read(gpu, Address, reply);
        string bytes = Convert.ToHexString(reply);
        if (w != 0 || r != 0 || !IsValidDetectReply(reply))
        {
            report = $"{gpu}: nessun controller LED compatibile a 0x{Address:X2} (scrittura {w}, lettura {r}, risposta {bytes})";
            return null;
        }
        string name = KnownModels.TryGetValue(gpu.SubDevice, out var n) ? n : $"Gigabyte GeForce (sub {gpu.SubDevice:X4})";
        report = $"{gpu}: {name}, controller LED a 0x{Address:X2} (risposta {bytes})";
        return new GigabyteBlackwellGpu(bus, gpu, name);
    }

    /// <summary>Applica un fotogramma: un colore per zona (gli eventuali colori in piu' vengono ignorati).</summary>
    public void SetZones(IReadOnlyList<Rgb> colors)
    {
        if (colors.Count == 0) return;
        var frame = new Rgb[Zones];
        for (int z = 0; z < Zones; z++) frame[z] = colors[Math.Min(z, colors.Count - 1)];
        for (int z = 0; z < Zones; z++)
        {
            if (_last != null && _last[z] == frame[z]) continue;
            int rc = _bus.Write(_gpu, Address, ColorFrame(z, frame[z]));
            if (rc != 0) { _last = null; throw new IOException($"Scrittura I2C sulla scheda video non riuscita (codice {rc})"); }
        }
        _last = frame;
    }

    /// <summary>Dimentica l'ultimo fotogramma, cosi' il prossimo viene inviato per intero.</summary>
    public void Invalidate() => _last = null;
}
