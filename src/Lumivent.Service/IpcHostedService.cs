using Lumivent.Core.Fans;
using Lumivent.Core.Ipc;
using Lumivent.Core.Lighting;

namespace Lumivent.Service;

/// <summary>Riceve i comandi dell'app sulla named pipe "Lumivent".</summary>
public sealed class IpcHostedService(ServiceState state, ILogger<IpcHostedService> logger) : BackgroundService
{
    private static readonly SemaphoreSlim ConfigWrite = new(1, 1);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var server = new IpcServer(HandleAsync, IpcProtocol.PipeName, IpcServer.DefaultSecurity());
        logger.LogInformation("Canale per l'app attivo (pipe {Pipe})", IpcProtocol.PipeName);
        try { await server.RunAsync(ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Canale per l'app interrotto");
        }
    }

    private async Task<IpcResponse> HandleAsync(IpcRequest req, CancellationToken ct)
    {
        switch (req.Command)
        {
            case IpcProtocol.Commands.Status:
                return new IpcResponse(true, Status: state.Snapshot);

            case IpcProtocol.Commands.ReloadConfig:
                state.RequestReload();
                logger.LogInformation("Richiesta di ricaricare la configurazione");
                return new IpcResponse(true, Message: "configurazione in ricaricamento");

            case IpcProtocol.Commands.Color:
            {
                // Colore manuale: sostituisce il profilo attivo finche' non se ne sceglie un altro (non viene salvato).
                if (!Rgb.TryParse(req.Color, out var color))
                    return IpcResponse.Fail("colore non valido (formato RRGGBB)");
                if (req.Device is < 0 or > 255)
                    return IpcResponse.Fail("dispositivo non valido");
                var manual = new LightingProfile
                {
                    Name = "Colore manuale #" + color.ToHex(),
                    Effect = EffectType.Static,
                    Color = color.ToHex(),
                    Devices = req.Device is { } d ? [d] : null,
                };
                state.SetActiveLighting(manual);
                logger.LogInformation("Colore manuale #{Color} (dispositivo {Device})", color.ToHex(), req.Device?.ToString() ?? "tutti");
                return new IpcResponse(true, Message: state.LightingAvailable
                    ? $"colore #{color.ToHex()} impostato"
                    : $"colore #{color.ToHex()} impostato: verra' applicato quando OpenRGB sara' attivo");
            }

            case IpcProtocol.Commands.Profile:
            {
                string? name = string.IsNullOrWhiteSpace(req.Profile) ? null : req.Profile.Trim();
                LightingProfile? profile = null;
                if (name != null)
                {
                    profile = state.LightingSettings.Find(name);
                    if (profile == null) return IpcResponse.Fail($"profilo luci inesistente: {name}");
                }
                state.SetActiveLighting(profile);
                string? saveError = await SaveActiveProfileAsync(profile?.Name, ct);
                logger.LogInformation("Profilo luci scelto dall'app: {Profile}", profile?.Name ?? "nessuno");
                string msg = profile == null ? "luci non piu' gestite da Lumivent" : $"profilo '{profile.Name}' attivo";
                return new IpcResponse(true, Message: saveError == null ? msg : $"{msg} (non salvato: {saveError})");
            }

            case IpcProtocol.Commands.FanMode:
            {
                if (req.FanMode is not { } mode || !Enum.IsDefined(mode))
                    return IpcResponse.Fail("modalita' ventole non valida (Silent, Normal, FullSpeed, Custom)");
                await ConfigWrite.WaitAsync(ct);
                try
                {
                    var cfg = ConfigStore.TryLoad();
                    if (cfg == null) return IpcResponse.Fail("nessuna configurazione: crea prima le ventole con 'lumivent fan-config'");
                    cfg.FanMode = mode;
                    ConfigStore.Save(cfg);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Modalita' ventole non salvata");
                    return IpcResponse.Fail("modalita' non salvata: " + ex.Message);
                }
                finally { ConfigWrite.Release(); }
                state.RequestReload();
                logger.LogInformation("Modalita' ventole scelta dall'app: {Mode}", mode);
                return new IpcResponse(true, Message: $"modalita' ventole {mode}");
            }

            case IpcProtocol.Commands.Lighting:
            {
                if (req.Lighting is not { } p) return IpcResponse.Fail("manca l'effetto da applicare");
                p.Name = string.IsNullOrWhiteSpace(p.Name) ? "Personalizzato" : p.Name.Trim();
                if (p.Name.Length > 40) return IpcResponse.Fail("nome del profilo troppo lungo (massimo 40 caratteri)");
                try { p.Validate(); }
                catch (InvalidDataException ex) { return IpcResponse.Fail(ex.Message); }

                LightingSettings settings;
                await ConfigWrite.WaitAsync(ct);
                try
                {
                    var cfg = ConfigStore.TryLoad() ?? new LumiventConfig();
                    int i = cfg.Lighting.Profiles.FindIndex(x => string.Equals(x.Name, p.Name, StringComparison.OrdinalIgnoreCase));
                    if (i >= 0) cfg.Lighting.Profiles[i] = p; else cfg.Lighting.Profiles.Add(p);
                    cfg.Lighting.ActiveProfile = p.Name;
                    ConfigStore.Save(cfg);
                    settings = cfg.Lighting;
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Effetto luci non salvato");
                    return IpcResponse.Fail("effetto non salvato: " + ex.Message);
                }
                finally { ConfigWrite.Release(); }
                state.ApplyLightingSettings(settings);
                logger.LogInformation("Effetto luci dall'app: {Profile} ({Effect})", p.Name, p.Effect);
                return new IpcResponse(true, Message: $"profilo '{p.Name}' attivo");
            }

            default:
                return IpcResponse.Fail($"comando sconosciuto: {req.Command}");
        }
    }

    /// <summary>Ricorda il profilo scelto anche dopo il riavvio. Restituisce un messaggio d'errore o null.</summary>
    private async Task<string?> SaveActiveProfileAsync(string? name, CancellationToken ct)
    {
        await ConfigWrite.WaitAsync(ct);
        try
        {
            var cfg = ConfigStore.TryLoad() ?? new LumiventConfig();
            cfg.Lighting.ActiveProfile = name;
            ConfigStore.Save(cfg);
            return null;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Profilo luci non salvato nella configurazione");
            return ex.Message;
        }
        finally { ConfigWrite.Release(); }
    }
}
