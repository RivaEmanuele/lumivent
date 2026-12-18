using Lumivent.Core.Ipc;
using Lumivent.Core.Lighting;

namespace Lumivent.Service;

/// <summary>Riceve i comandi dell'app sulla named pipe "Lumivent".</summary>
public sealed class IpcHostedService(ServiceState state, ILogger<IpcHostedService> logger) : BackgroundService
{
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
                logger.LogInformation("Richiesta di ricaricare la configurazione ventole");
                return new IpcResponse(true, Message: "configurazione in ricaricamento");

            case IpcProtocol.Commands.Color:
                if (!IpcProtocol.TryParseColor(req.Color, out byte r, out byte g, out byte b))
                    return IpcResponse.Fail("colore non valido (formato RRGGBB)");
                if (req.Device is < 0 or > 255)
                    return IpcResponse.Fail("dispositivo non valido");
                if (!state.Snapshot.LightingAvailable)
                    return IpcResponse.Fail("OpenRGB non e' attivo");
                await state.LightingLock.WaitAsync(ct);
                try
                {
                    int n = await Task.Run(() =>
                    {
                        using var lc = new LightingController();
                        return lc.SetStaticColor(r, g, b, req.Device);
                    }, ct);
                    logger.LogInformation("Colore #{Color} applicato a {Count} dispositivi", req.Color, n);
                    return new IpcResponse(true, Message: $"colore applicato a {n} dispositivi");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Comando colore non riuscito");
                    return IpcResponse.Fail("OpenRGB non ha accettato il comando: " + ex.Message);
                }
                finally { state.LightingLock.Release(); }

            default:
                return IpcResponse.Fail($"comando sconosciuto: {req.Command}");
        }
    }
}
