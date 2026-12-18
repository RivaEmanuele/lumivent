using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace Lumivent.Core.Ipc;

/// <summary>Server named pipe del servizio. Ogni connessione: una richiesta, una risposta.</summary>
public sealed class IpcServer(
    Func<IpcRequest, CancellationToken, Task<IpcResponse>> handler,
    string pipeName = IpcProtocol.PipeName,
    PipeSecurity? security = null)
{
    private const int MaxInstances = 8;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// SYSTEM e Amministratori: controllo completo. Utenti autenticati sul PC: lettura/scrittura
    /// (possono chiedere lo stato, cambiare colore e far rileggere la configurazione, che resta
    /// modificabile solo dagli amministratori). Gli accessi dalla rete sono negati.
    /// </summary>
    public static PipeSecurity DefaultSecurity()
    {
        var ps = new PipeSecurity();
        ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return ps;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try
            {
                server = Create();
            }
            catch (IOException)
            {
                // Tutte le istanze sono occupate da richieste in corso: si riprova tra poco
                // invece di fermare il server.
                try { await Task.Delay(50, ct); } catch (OperationCanceledException) { break; }
                continue;
            }
            try
            {
                await server.WaitForConnectionAsync(ct);
            }
            catch (OperationCanceledException)
            {
                await server.DisposeAsync();
                break;
            }
            _ = Task.Run(() => HandleAsync(server, ct), CancellationToken.None);
        }
    }

    private NamedPipeServerStream Create() => security is null
        ? new NamedPipeServerStream(pipeName, PipeDirection.InOut, MaxInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous)
        : NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.InOut, MaxInstances, PipeTransmissionMode.Byte,
                                          PipeOptions.Asynchronous, 0, 0, security);

    private async Task HandleAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using (pipe)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(RequestTimeout);
            IpcResponse response;
            try
            {
                string? line = await IpcIo.ReadLineAsync(pipe, cts.Token);
                var request = line is null ? null : JsonSerializer.Deserialize<IpcRequest>(line, IpcProtocol.Json);
                response = request?.Command is null
                    ? IpcResponse.Fail("richiesta vuota")
                    : await handler(request, cts.Token);
            }
            catch (OperationCanceledException) { return; }
            catch (JsonException) { response = IpcResponse.Fail("richiesta non valida"); }
            catch (InvalidDataException ex) { response = IpcResponse.Fail(ex.Message); }
            catch (IOException) { return; } // il client si e' disconnesso
            catch (Exception ex) { response = IpcResponse.Fail("errore interno del servizio: " + ex.Message); }

            try { await IpcIo.WriteLineAsync(pipe, JsonSerializer.Serialize(response, IpcProtocol.Json), cts.Token); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
        }
    }
}

/// <summary>Client usato dall'app e dalla CLI. Non solleva eccezioni per i problemi di connessione.</summary>
public static class IpcClient
{
    public static async Task<IpcResponse> SendAsync(IpcRequest request, string pipeName = IpcProtocol.PipeName,
                                                    TimeSpan? timeout = null, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(5));
        try
        {
            await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(cts.Token);
            await IpcIo.WriteLineAsync(pipe, JsonSerializer.Serialize(request, IpcProtocol.Json), cts.Token);
            string? line = await IpcIo.ReadLineAsync(pipe, cts.Token);
            return line is null
                ? IpcResponse.Fail("il servizio ha chiuso la connessione")
                : JsonSerializer.Deserialize<IpcResponse>(line, IpcProtocol.Json) ?? IpcResponse.Fail("risposta vuota");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return IpcResponse.Fail("servizio Lumivent non raggiungibile");
        }
        catch (UnauthorizedAccessException)
        {
            return IpcResponse.Fail("accesso al servizio negato");
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException)
        {
            return IpcResponse.Fail("comunicazione con il servizio non riuscita: " + ex.Message);
        }
    }
}

internal static class IpcIo
{
    private static readonly UTF8Encoding Utf8 = new(false);

    public static async Task WriteLineAsync(Stream s, string json, CancellationToken ct)
    {
        await s.WriteAsync(Utf8.GetBytes(json + "\n"), ct);
        await s.FlushAsync(ct);
    }

    /// <summary>Legge fino a '\n' con un limite di lunghezza (protezione da messaggi enormi).</summary>
    public static async Task<string?> ReadLineAsync(Stream s, CancellationToken ct)
    {
        var buffer = new MemoryStream();
        var one = new byte[4096];
        while (true)
        {
            int n = await s.ReadAsync(one, ct);
            if (n == 0) return buffer.Length == 0 ? null : Utf8.GetString(buffer.ToArray());
            int nl = Array.IndexOf(one, (byte)'\n', 0, n);
            buffer.Write(one, 0, nl >= 0 ? nl : n);
            if (buffer.Length > IpcProtocol.MaxMessageChars) throw new InvalidDataException("messaggio troppo lungo");
            if (nl >= 0) return Utf8.GetString(buffer.ToArray());
        }
    }
}
