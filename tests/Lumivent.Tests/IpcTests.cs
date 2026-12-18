using System.IO.Pipes;
using System.Text;
using Lumivent.Core.Fans;
using Lumivent.Core.Ipc;

namespace Lumivent.Tests;

public class IpcTests
{
    private static string NewPipe() => "lumivent-test-" + Guid.NewGuid().ToString("N");

    private static readonly StatusSnapshot Sample = new(
        new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc), 45.5f, 38f, false,
        [new FanStatus("/lpc/x/0/control/4", "Fan #5", FanState.Auto, 45.5f, 40, 38, 1500, null)],
        "1 ventole controllate da Lumivent", true, ["[0] B850 AORUS ELITE WIFI7"]);

    private static (CancellationTokenSource cts, Task run) Start(string pipe,
        Func<IpcRequest, CancellationToken, Task<IpcResponse>> handler)
    {
        var cts = new CancellationTokenSource();
        var run = new IpcServer(handler, pipe).RunAsync(cts.Token);
        return (cts, run);
    }

    [Fact]
    public async Task Stato_va_e_torna_intatto()
    {
        string pipe = NewPipe();
        var (cts, run) = Start(pipe, (req, _) => Task.FromResult(new IpcResponse(true, Status: Sample)));
        var resp = await IpcClient.SendAsync(new IpcRequest(IpcProtocol.Commands.Status), pipe);
        cts.Cancel();
        await run;

        Assert.True(resp.Ok);
        var s = resp.Status!;
        Assert.Equal(45.5f, s.CpuTemperature);
        var f = Assert.Single(s.Fans);
        Assert.Equal(FanState.Auto, f.State);
        Assert.Equal(1500, f.Rpm);
        Assert.Equal(Sample.LightingDevices, s.LightingDevices);
    }

    [Fact]
    public async Task Il_server_riceve_i_parametri_e_regge_piu_richieste()
    {
        string pipe = NewPipe();
        var seen = new List<IpcRequest>();
        var (cts, run) = Start(pipe, (req, _) =>
        {
            lock (seen) seen.Add(req);
            return Task.FromResult(new IpcResponse(true, Message: req.Color));
        });
        var replies = await Task.WhenAll(Enumerable.Range(0, 6).Select(i =>
            IpcClient.SendAsync(new IpcRequest(IpcProtocol.Commands.Color, $"00000{i}", i), pipe)));
        cts.Cancel();
        await run;

        Assert.All(replies, r => Assert.True(r.Ok));
        Assert.Equal(6, seen.Count);
        Assert.Contains(seen, r => r.Color == "000003" && r.Device == 3);
    }

    [Fact]
    public async Task Servizio_assente_risposta_di_errore_senza_eccezioni()
    {
        var resp = await IpcClient.SendAsync(new IpcRequest(IpcProtocol.Commands.Status), NewPipe(), TimeSpan.FromMilliseconds(300));
        Assert.False(resp.Ok);
        Assert.Contains("non raggiungibile", resp.Error);
    }

    [Fact]
    public async Task Errore_del_gestore_diventa_risposta_di_errore()
    {
        string pipe = NewPipe();
        var (cts, run) = Start(pipe, (_, _) => throw new InvalidOperationException("boom"));
        var resp = await IpcClient.SendAsync(new IpcRequest(IpcProtocol.Commands.Status), pipe);
        cts.Cancel();
        await run;
        Assert.False(resp.Ok);
        Assert.Contains("boom", resp.Error);
    }

    [Theory]
    [InlineData("non json\n", "non valida")]
    [InlineData("{}\n", "vuota")]
    public async Task Richieste_malformate_rifiutate(string raw, string expected)
    {
        string pipe = NewPipe();
        bool called = false;
        var (cts, run) = Start(pipe, (_, _) => { called = true; return Task.FromResult(new IpcResponse(true)); });

        await using (var c = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await c.ConnectAsync(2000);
            await c.WriteAsync(Encoding.UTF8.GetBytes(raw));
            await c.FlushAsync();
            using var reader = new StreamReader(c);
            string reply = (await reader.ReadLineAsync())!;
            Assert.Contains(expected, reply);
        }
        cts.Cancel();
        await run;
        Assert.False(called);
    }

    [Fact]
    public async Task Messaggio_enorme_rifiutato()
    {
        string pipe = NewPipe();
        var (cts, run) = Start(pipe, (_, _) => Task.FromResult(new IpcResponse(true)));
        var resp = await IpcClient.SendAsync(new IpcRequest("status", new string('A', IpcProtocol.MaxMessageChars + 10)), pipe);
        cts.Cancel();
        await run;
        Assert.False(resp.Ok);
    }

    [Theory]
    [InlineData("FF8800", true, 255, 136, 0)]
    [InlineData("#00ff40", true, 0, 255, 64)]
    [InlineData(" 000000 ", true, 0, 0, 0)]
    [InlineData("FFF", false, 0, 0, 0)]
    [InlineData("GG0000", false, 0, 0, 0)]
    [InlineData(null, false, 0, 0, 0)]
    public void Lettura_colori(string? hex, bool ok, byte r, byte g, byte b)
    {
        Assert.Equal(ok, IpcProtocol.TryParseColor(hex, out var rr, out var gg, out var bb));
        Assert.Equal((r, g, b), (rr, gg, bb));
    }

    [Fact]
    public void Permessi_della_pipe_escludono_la_rete()
    {
        var rules = IpcServer.DefaultSecurity().GetAccessRules(true, false, typeof(System.Security.Principal.SecurityIdentifier))
                                               .Cast<PipeAccessRule>().ToList();
        Assert.Contains(rules, r => r.IdentityReference.Value == "S-1-5-2" &&
                                    r.AccessControlType == System.Security.AccessControl.AccessControlType.Deny);
        Assert.DoesNotContain(rules, r => r.IdentityReference.Value == "S-1-1-0"); // "Everyone" mai
    }
}
