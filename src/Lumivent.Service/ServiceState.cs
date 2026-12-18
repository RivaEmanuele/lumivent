using Lumivent.Core.Ipc;

namespace Lumivent.Service;

/// <summary>Stato condiviso tra il ciclo principale (Worker) e il canale con l'app (IpcHostedService).</summary>
public sealed class ServiceState
{
    private readonly object _lock = new();
    private StatusSnapshot _snapshot = new(DateTime.UtcNow, null, null, false, [], "avvio in corso", false, []);
    private bool _reloadRequested;

    public StatusSnapshot Snapshot
    {
        get { lock (_lock) return _snapshot; }
        set { lock (_lock) _snapshot = value; }
    }

    public void RequestReload() { lock (_lock) _reloadRequested = true; }

    public bool TakeReloadRequest()
    {
        lock (_lock)
        {
            bool r = _reloadRequested;
            _reloadRequested = false;
            return r;
        }
    }

    /// <summary>Un solo comando luci alla volta verso OpenRGB.</summary>
    public SemaphoreSlim LightingLock { get; } = new(1, 1);
}
