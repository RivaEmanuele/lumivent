using System.Diagnostics;
using System.Net.Sockets;

namespace Lumivent.Core.Lighting;

/// <summary>
/// Avvia e sorveglia OpenRGB in modalita' server (senza finestra) sulla porta SDK locale.
/// Se un server e' gia' in ascolto sulla porta, lo riusa senza avviarne un altro.
/// </summary>
public sealed class OpenRgbServerHost : IDisposable
{
    public const int DefaultPort = 6742;

    private readonly string _exePath;
    private readonly int _port;
    private Process? _process;

    public OpenRgbServerHost(string exePath, int port = DefaultPort)
    {
        _exePath = exePath;
        _port = port;
    }

    public int Port => _port;

    /// <summary>True se il processo e' stato avviato da noi (e quindi lo chiudiamo noi).</summary>
    public bool OwnsProcess => _process is { HasExited: false };

    /// <summary>Cerca OpenRGB.exe: variabile LUMIVENT_OPENRGB, cartella "openrgb" accanto all'eseguibile, Program Files.</summary>
    public static string? Locate()
    {
        var env = Environment.GetEnvironmentVariable("LUMIVENT_OPENRGB");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;

        var local = Path.Combine(AppContext.BaseDirectory, "openrgb");
        if (Directory.Exists(local))
        {
            var found = Directory.EnumerateFiles(local, "OpenRGB.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (found != null) return found;
        }

        var pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenRGB", "OpenRGB.exe");
        return File.Exists(pf) ? pf : null;
    }

    public static bool IsPortOpen(int port, int timeoutMs = 300)
    {
        try
        {
            using var c = new TcpClient();
            var t = c.ConnectAsync("127.0.0.1", port);
            return t.Wait(timeoutMs) && c.Connected;
        }
        catch { return false; }
    }

    /// <summary>Avvia il server (se non gia' attivo) e attende che la porta sia in ascolto.</summary>
    public async Task StartAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        if (IsPortOpen(_port)) return;
        if (!File.Exists(_exePath)) throw new FileNotFoundException("OpenRGB.exe non trovato", _exePath);

        var psi = new ProcessStartInfo(_exePath)
        {
            WorkingDirectory = Path.GetDirectoryName(_exePath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("--server");
        // Solo questo PC: e' gia' il valore predefinito di OpenRGB 1.x, ma lo rendiamo esplicito.
        psi.ArgumentList.Add("--server-host");
        psi.ArgumentList.Add("127.0.0.1");
        psi.ArgumentList.Add("--server-port");
        psi.ArgumentList.Add(_port.ToString());
        psi.ArgumentList.Add("--noautoconnect");
        _process = Process.Start(psi) ?? throw new InvalidOperationException("Impossibile avviare OpenRGB");

        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (_process.HasExited) throw new InvalidOperationException($"OpenRGB si e' chiuso subito (codice {_process.ExitCode})");
            if (IsPortOpen(_port)) return;
            await Task.Delay(250, ct);
        }
        throw new TimeoutException("Il server OpenRGB non ha aperto la porta in tempo");
    }

    public bool IsRunning => IsPortOpen(_port);

    public void Stop()
    {
        if (_process is { HasExited: false })
        {
            try { _process.Kill(entireProcessTree: true); _process.WaitForExit(5000); } catch { /* gia' chiuso */ }
        }
        _process = null;
    }

    public void Dispose() => Stop();
}
