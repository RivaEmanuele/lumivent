using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lumivent.Core.Fans;

namespace Lumivent.Core.Ipc;

/// <summary>
/// Protocollo tra l'app (utente normale) e il servizio (SYSTEM): una named pipe locale,
/// una richiesta JSON su una riga, una risposta JSON su una riga, poi la connessione si chiude.
/// Il servizio non accetta connessioni dalla rete (named pipe con ACL solo locali).
/// </summary>
public static class IpcProtocol
{
    public const string PipeName = "Lumivent";
    public const int MaxMessageChars = 256 * 1024;

    public static class Commands
    {
        public const string Status = "status";
        public const string Color = "color";
        public const string ReloadConfig = "reload";
    }

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Converte "RRGGBB" o "#RRGGBB" nei tre canali.</summary>
    public static bool TryParseColor(string? hex, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        hex = hex?.Trim().TrimStart('#');
        if (hex is not { Length: 6 } || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v))
            return false;
        r = (byte)(v >> 16); g = (byte)(v >> 8); b = (byte)v;
        return true;
    }
}

/// <param name="Command">Uno di <see cref="IpcProtocol.Commands"/>.</param>
/// <param name="Color">Per "color": RRGGBB.</param>
/// <param name="Device">Per "color": indice del dispositivo, null = tutti.</param>
public sealed record IpcRequest(string Command, string? Color = null, int? Device = null);

public sealed record IpcResponse(bool Ok, string? Error = null, string? Message = null, StatusSnapshot? Status = null)
{
    public static IpcResponse Fail(string error) => new(false, error);
}

public sealed record StatusSnapshot(
    DateTime Time,
    float? CpuTemperature,
    float? GpuTemperature,
    bool CriticalActive,
    IReadOnlyList<FanStatus> Fans,
    string FanControl,
    bool LightingAvailable,
    IReadOnlyList<string> LightingDevices);
