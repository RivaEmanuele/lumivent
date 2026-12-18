using System.Globalization;

namespace Lumivent.Core.Lighting;

/// <summary>Colore RGB a 8 bit per canale.</summary>
public readonly record struct Rgb(byte R, byte G, byte B)
{
    public static readonly Rgb Black = new(0, 0, 0);

    /// <summary>Converte "RRGGBB" o "#RRGGBB" (spazi ignorati).</summary>
    public static bool TryParse(string? hex, out Rgb color)
    {
        color = Black;
        hex = hex?.Trim().TrimStart('#');
        if (hex is not { Length: 6 } || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v))
            return false;
        color = new Rgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    public static Rgb Parse(string hex) =>
        TryParse(hex, out var c) ? c : throw new FormatException($"colore non valido: {hex} (formato RRGGBB)");

    public string ToHex() => $"{R:X2}{G:X2}{B:X2}";

    /// <summary>Moltiplica la luminosita' (0..1).</summary>
    public Rgb Scale(double f)
    {
        f = Math.Clamp(f, 0, 1);
        return new Rgb((byte)Math.Round(R * f), (byte)Math.Round(G * f), (byte)Math.Round(B * f));
    }

    /// <summary>Miscela lineare: t=0 → a, t=1 → b.</summary>
    public static Rgb Lerp(Rgb a, Rgb b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return new Rgb(
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }

    /// <param name="hue">Tinta in gradi (qualsiasi valore, viene ridotto a 0-360).</param>
    /// <param name="s">Saturazione 0..1.</param>
    /// <param name="v">Luminosita' 0..1.</param>
    public static Rgb FromHsv(double hue, double s, double v)
    {
        hue = ((hue % 360) + 360) % 360;
        s = Math.Clamp(s, 0, 1);
        v = Math.Clamp(v, 0, 1);
        double c = v * s, x = c * (1 - Math.Abs(hue / 60 % 2 - 1)), m = v - c;
        (double r, double g, double b) = (int)(hue / 60) switch
        {
            0 => (c, x, 0d),
            1 => (x, c, 0d),
            2 => (0d, c, x),
            3 => (0d, x, c),
            4 => (x, 0d, c),
            _ => (c, 0d, x),
        };
        return new Rgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }
}
