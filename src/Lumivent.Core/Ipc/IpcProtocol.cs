using System.Text.Json;
using System.Text.Json.Serialization;
using Lumivent.Core.Fans;
using Lumivent.Core.Lighting;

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
        public const string Profile = "profile";
        public const string FanMode = "fanmode";
        public const string Lighting = "lighting";
    }

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Converte "RRGGBB" o "#RRGGBB" nei tre canali.</summary>
    public static bool TryParseColor(string? hex, out byte r, out byte g, out byte b)
    {
        bool ok = Rgb.TryParse(hex, out var c);
        (r, g, b) = (c.R, c.G, c.B);
        return ok;
    }
}

/// <param name="Command">Uno di <see cref="IpcProtocol.Commands"/>.</param>
/// <param name="Color">Per "color": RRGGBB.</param>
/// <param name="Device">Per "color": indice del dispositivo, null = tutti.</param>
/// <param name="Profile">Per "profile": nome del profilo luci; null o vuoto = Lumivent smette di gestire le luci.</param>
/// <param name="FanMode">Per "fanmode": Silent, Normal, FullSpeed o Custom.</param>
/// <param name="Lighting">
/// Per "lighting": effetto da eseguire subito; viene salvato tra i profili con il suo nome (stesso nome = sostituito)
/// e diventa il profilo attivo.
/// </param>
public sealed record IpcRequest(string Command, string? Color = null, int? Device = null, string? Profile = null,
                                FanMode? FanMode = null, LightingProfile? Lighting = null);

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
    IReadOnlyList<string> LightingDevices,
    string? ActiveLightingProfile = null,
    IReadOnlyList<string>? LightingProfiles = null,
    FanMode? FanMode = null,
    LightingProfile? ActiveLightingDetail = null);
