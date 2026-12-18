namespace Lumivent.Core.Lighting;

/// <summary>
/// Calcola i colori di un fotogramma. Funzione pura (nessun accesso all'hardware):
/// stesso profilo, stesso tempo e stessa temperatura danno sempre lo stesso risultato.
/// </summary>
public static class EffectEngine
{
    /// <param name="t">Secondi dall'attivazione del profilo.</param>
    /// <param name="temperature">Temperatura per l'effetto "Temperature" (null = sensore non disponibile).</param>
    public static Rgb[] Render(LightingProfile p, int ledCount, double t, float? temperature = null)
    {
        var frame = new Rgb[Math.Max(ledCount, 0)];
        if (frame.Length == 0) return frame;

        var c1 = Rgb.Parse(p.Color);
        var c2 = Rgb.Parse(p.Color2);
        double phase = t / p.PeriodSeconds;
        double brightness = p.Brightness / 100.0;

        switch (p.Effect)
        {
            case EffectType.Off:
                break; // tutto nero

            case EffectType.Static:
                Array.Fill(frame, c1.Scale(brightness));
                break;

            case EffectType.Breathing:
                // Coseno: parte spento, massimo a meta' ciclo. Mai del tutto spento (8 %) per evitare lo "scatto".
                // L'occhio percepisce la luminosita' in modo non lineare: elevando al quadrato l'onda
                // (correzione gamma ~2) la dissolvenza appare uniforme invece di "saltare" nella parte scura.
                double wave = (1 - Math.Cos(2 * Math.PI * phase)) / 2;
                double level = 0.08 + 0.92 * wave * wave;
                Array.Fill(frame, c1.Scale(level * brightness));
                break;

            case EffectType.ColorCycle:
                Array.Fill(frame, Rgb.FromHsv(360 * phase, 1, brightness));
                break;

            case EffectType.Rainbow:
                for (int i = 0; i < frame.Length; i++)
                    frame[i] = Rgb.FromHsv(360 * (phase + (double)i / frame.Length), 1, brightness);
                break;

            case EffectType.Temperature:
                double f = temperature is { } temp && !float.IsNaN(temp)
                    ? (temp - p.MinTemperature) / (p.MaxTemperature - p.MinTemperature)
                    : 0;
                Array.Fill(frame, Rgb.Lerp(c1, c2, f).Scale(brightness));
                break;

            case EffectType.Flash:
                Array.Fill(frame, c1.Scale(Frac(phase) < 0.12 ? brightness : 0));
                break;

            case EffectType.DoubleFlash:
            {
                double fp = Frac(phase);
                bool on = fp < 0.08 || (fp >= 0.18 && fp < 0.26);
                Array.Fill(frame, c1.Scale(on ? brightness : 0));
                break;
            }

            case EffectType.Gradient:
                for (int i = 0; i < frame.Length; i++)
                    frame[i] = Rgb.Lerp(c1, c2, Smooth(Triangle(phase + (double)i / frame.Length))).Scale(brightness);
                break;

            case EffectType.ColorShift:
                Array.Fill(frame, Rgb.Lerp(c1, c2, Smooth(Triangle(phase))).Scale(brightness));
                break;

            case EffectType.Tricolor:
            {
                var c3 = Rgb.Parse(p.Color3);
                for (int i = 0; i < frame.Length; i++)
                {
                    int block = (int)Math.Floor(Frac((double)i / frame.Length + phase) * 3) % 3;
                    frame[i] = (block == 0 ? c1 : block == 1 ? c2 : c3).Scale(brightness);
                }
                break;
            }

            case EffectType.Dazzle:
            {
                // Ogni LED cambia colore a caso piu' volte per ciclo; casuale ma ripetibile (dipende solo da LED e istante).
                long step = (long)Math.Floor(phase * 8);
                for (int i = 0; i < frame.Length; i++)
                {
                    uint h = Hash((uint)i, (uint)step);
                    frame[i] = (h & 3) == 0 ? default : Rgb.FromHsv(h % 360, 1, brightness);
                }
                break;
            }

            case EffectType.Comet:
            {
                double pos = Triangle(phase) * Math.Max(frame.Length - 1, 0);
                double tail = Math.Max(2.0, frame.Length / 6.0);
                for (int i = 0; i < frame.Length; i++)
                    frame[i] = c1.Scale(brightness * Math.Max(0, 1 - Math.Abs(i - pos) / tail));
                break;
            }
        }
        return frame;
    }

    private static double Frac(double x) => x - Math.Floor(x);

    /// <summary>0 → 1 → 0 nell'arco di un ciclo.</summary>
    private static double Triangle(double x) => 1 - Math.Abs(2 * Frac(x) - 1);

    /// <summary>Addolcisce l'inizio e la fine delle transizioni.</summary>
    private static double Smooth(double x) => x * x * (3 - 2 * x);

    private static uint Hash(uint a, uint b)
    {
        uint h = a * 0x9E3779B1u ^ b * 0x85EBCA77u;
        h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15;
        return h;
    }
}
