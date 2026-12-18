namespace Lumivent.Core.Fans;

/// <param name="ControlId">Id del controllo PWM (es. "/lpc/it8696e/0/control/4").</param>
/// <param name="RpmSensorId">Id del sensore RPM collegato, se esiste.</param>
/// <param name="IsGpu">true per le ventole della scheda video.</param>
public sealed record FanChannel(string ControlId, string Name, string Hardware, string? RpmSensorId, bool IsGpu);

/// <summary>
/// Accesso all'hardware delle ventole. Separato da LibreHardwareMonitor per poter
/// verificare la logica di controllo con test automatici, senza toccare il PC.
/// </summary>
public interface IFanHardware
{
    IReadOnlyList<FanChannel> Channels { get; }

    /// <summary>Rilegge tutti i sensori.</summary>
    void Update();

    float? ReadTemperature(string sensorId);
    float? ReadRpm(string sensorId);

    /// <summary>Velocita' attuale del controllo in %, se leggibile.</summary>
    float? ReadDuty(string controlId);

    /// <summary>Imposta la velocita' (0-100 %). false se il chip ha rifiutato il comando.</summary>
    bool SetDuty(string controlId, float percent);

    /// <summary>Restituisce il controllo al BIOS / alla scheda video (modalita' automatica di fabbrica).</summary>
    void ReleaseToBios(string controlId);
}
