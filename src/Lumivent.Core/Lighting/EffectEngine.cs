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
        }
        return frame;
    }
}
