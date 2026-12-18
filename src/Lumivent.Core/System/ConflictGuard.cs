using System.Diagnostics;
using System.ServiceProcess;

namespace Lumivent.Core.SystemTools;

/// <summary>
/// Rileva i programmi che si contendono lo SMBus (GCC, servizio Corsair) e, se richiesto,
/// li ferma temporaneamente ripristinandoli con Restore()/Dispose().
/// </summary>
public sealed class ConflictGuard : IDisposable
{
    public const string CorsairService = "CorsairDeviceControlService";
    private static readonly string[] ConflictingProcesses = { "GCC" };

    private readonly List<string> _stoppedExePaths = new();
    private bool _corsairStopped;

    public static IReadOnlyList<string> Detect()
    {
        var found = new List<string>();
        foreach (var name in ConflictingProcesses)
            if (Process.GetProcessesByName(name).Length > 0) found.Add($"processo {name}");
        try
        {
            using var sc = new ServiceController(CorsairService);
            if (sc.Status == ServiceControllerStatus.Running) found.Add($"servizio {CorsairService}");
        }
        catch (InvalidOperationException) { /* servizio non installato */ }
        return found;
    }

    /// <summary>Ferma temporaneamente i programmi in conflitto (richiede amministratore).</summary>
    public void StopConflicts()
    {
        foreach (var name in ConflictingProcesses)
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                try
                {
                    var path = p.MainModule?.FileName;
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(5000);
                    if (path != null && !_stoppedExePaths.Contains(path)) _stoppedExePaths.Add(path);
                }
                catch { /* gia' chiuso o accesso negato */ }
            }
        }
        try
        {
            using var sc = new ServiceController(CorsairService);
            if (sc.Status == ServiceControllerStatus.Running)
            {
                sc.Stop();
                sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(15));
                _corsairStopped = true;
            }
        }
        catch (InvalidOperationException) { }
        Thread.Sleep(1500);
    }

    public void Restore()
    {
        if (_corsairStopped)
        {
            try
            {
                using var sc = new ServiceController(CorsairService);
                sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15));
            }
            catch { }
            _corsairStopped = false;
        }
        foreach (var path in _stoppedExePaths)
        {
            // GCC va riaperto come fa la sua attivita' pianificata: in background (-b), senza finestra.
            var psi = new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path)! };
            if (Path.GetFileName(path).Equals("GCC.exe", StringComparison.OrdinalIgnoreCase)) psi.ArgumentList.Add("-b");
            try { Process.Start(psi); } catch { }
        }
        _stoppedExePaths.Clear();
    }

    public void Dispose() => Restore();
}
