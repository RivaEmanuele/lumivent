using System.Windows;
using System.Windows.Threading;
using Lumivent.Core.Fans;
using Lumivent.Core.Ipc;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace Lumivent.App;

/// <summary>
/// App di Lumivent: icona vicino all'orologio con menu rapido, finestra di stato e notifiche.
/// Gira come utente normale e parla con il servizio Lumivent tramite la named pipe locale.
/// </summary>
public partial class App : System.Windows.Application
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    private Mutex? _singleInstance;
    private Forms.NotifyIcon? _tray;
    private MainWindow? _window;
    private DispatcherTimer? _timer;
    private bool _polling;
    private bool? _lastReachable;
    private bool _lastCritical;
    private readonly Dictionary<string, FanState> _lastFanStates = new();

    /// <summary>Ultimo stato ricevuto (null = servizio non raggiungibile).</summary>
    public StatusSnapshot? LastStatus { get; private set; }
    public string? LastError { get; private set; }
    public event Action? StatusChanged;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _singleInstance = new Mutex(true, @"Local\Lumivent.App", out bool first);
        if (!first)
        {
            System.Windows.MessageBox.Show("Lumivent e' gia' aperto: trovi l'icona vicino all'orologio.", "Lumivent");
            Shutdown();
            return;
        }

        _tray = new Forms.NotifyIcon
        {
            Icon = TrayIcon.Create(),
            Text = "Lumivent",
            Visible = true,
            ContextMenuStrip = BuildMenu(),
        };
        _tray.DoubleClick += (_, _) => ShowWindow();

        _timer = new DispatcherTimer { Interval = PollInterval };
        _timer.Tick += async (_, _) => await PollAsync();
        _timer.Start();
        _ = PollAsync();

        if (!e.Args.Contains("--tray")) ShowWindow();
    }

    private Forms.ContextMenuStrip BuildMenu()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Apri Lumivent", null, (_, _) => ShowWindow());
        var colors = new Forms.ToolStripMenuItem("Colore luci");
        foreach (var (name, hex) in ColorPresets.All)
            colors.DropDownItems.Add(name, null, async (_, _) => await SendColorAsync(hex, null));
        menu.Items.Add(colors);
        // Profili: elenco ricostruito a ogni apertura del menu, dall'ultimo stato ricevuto.
        var profiles = new Forms.ToolStripMenuItem("Profilo luci");
        profiles.DropDownItems.Add("(caricamento...)");
        profiles.DropDownOpening += (_, _) =>
        {
            profiles.DropDownItems.Clear();
            var s = LastStatus;
            if (s?.LightingProfiles is not { Count: > 0 } list)
            {
                profiles.DropDownItems.Add(new Forms.ToolStripMenuItem("servizio non raggiungibile") { Enabled = false });
                return;
            }
            foreach (var name in list)
            {
                var item = new Forms.ToolStripMenuItem(name) { Checked = name == s.ActiveLightingProfile };
                item.Click += async (_, _) => await SendProfileAsync(name);
                profiles.DropDownItems.Add(item);
            }
            profiles.DropDownItems.Add(new Forms.ToolStripSeparator());
            profiles.DropDownItems.Add("Non gestire le luci", null, async (_, _) => await SendProfileAsync(null));
        };
        menu.Items.Add(profiles);
        menu.Items.Add("Ricarica configurazione ventole", null, async (_, _) => await ReloadAsync());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Esci (il servizio continua a regolare le ventole)", null, (_, _) => ExitApp());
        return menu;
    }

    public void ShowWindow()
    {
        _window ??= new MainWindow(this);
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private void ExitApp()
    {
        _timer?.Stop();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        _window?.AllowClose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    public async Task PollAsync()
    {
        if (_polling) return;
        _polling = true;
        try
        {
            var resp = await IpcClient.SendAsync(new IpcRequest(IpcProtocol.Commands.Status), timeout: TimeSpan.FromSeconds(2));
            LastStatus = resp.Ok ? resp.Status : null;
            LastError = resp.Ok ? null : resp.Error;
            UpdateTray();
            Notify();
            StatusChanged?.Invoke();
        }
        finally { _polling = false; }
    }

    public async Task<IpcResponse> SendColorAsync(string hex, int? device)
    {
        var resp = await IpcClient.SendAsync(new IpcRequest(IpcProtocol.Commands.Color, hex, device), timeout: TimeSpan.FromSeconds(15));
        if (!resp.Ok) Balloon("Luci", resp.Error ?? "comando non riuscito", Forms.ToolTipIcon.Warning);
        return resp;
    }

    public async Task<IpcResponse> SendProfileAsync(string? name)
    {
        var resp = await IpcClient.SendAsync(new IpcRequest(IpcProtocol.Commands.Profile, Profile: name));
        if (!resp.Ok) Balloon("Luci", resp.Error ?? "comando non riuscito", Forms.ToolTipIcon.Warning);
        return resp;
    }

    public async Task<IpcResponse> SendFanModeAsync(FanMode mode)
    {
        var resp = await IpcClient.SendAsync(new IpcRequest(IpcProtocol.Commands.FanMode, FanMode: mode));
        if (!resp.Ok) Balloon("Ventole", resp.Error ?? "comando non riuscito", Forms.ToolTipIcon.Warning);
        return resp;
    }

    public async Task<IpcResponse> SendLightingAsync(Core.Lighting.LightingProfile profile)
    {
        var resp = await IpcClient.SendAsync(new IpcRequest(IpcProtocol.Commands.Lighting, Lighting: profile), timeout: TimeSpan.FromSeconds(10));
        if (!resp.Ok) Balloon("Luci", resp.Error ?? "comando non riuscito", Forms.ToolTipIcon.Warning);
        return resp;
    }

    public async Task<IpcResponse> ReloadAsync()
    {
        var resp = await IpcClient.SendAsync(new IpcRequest(IpcProtocol.Commands.ReloadConfig));
        Balloon("Ventole", resp.Ok ? "Configurazione ricaricata." : resp.Error ?? "comando non riuscito",
                resp.Ok ? Forms.ToolTipIcon.Info : Forms.ToolTipIcon.Warning);
        return resp;
    }

    private void UpdateTray()
    {
        if (_tray == null) return;
        string text = LastStatus is { } s
            ? $"Lumivent - CPU {Fmt(s.CpuTemperature)}" + (s.GpuTemperature is null ? "" : $", GPU {Fmt(s.GpuTemperature)}")
              + (s.CriticalActive ? " - CRITICO" : "")
            : "Lumivent - servizio non raggiungibile";
        _tray.Text = text.Length > 63 ? text[..63] : text; // limite di Windows
    }

    private static string Fmt(float? t) => t is { } v ? $"{v:0} °C" : "n/d";

    /// <summary>Notifiche solo sui cambiamenti, mai a ogni aggiornamento.</summary>
    private void Notify()
    {
        bool reachable = LastStatus != null;
        if (_lastReachable == true && !reachable)
            Balloon("Lumivent", "Il servizio non risponde. Le ventole sono gestite dal BIOS.", Forms.ToolTipIcon.Warning);
        _lastReachable = reachable;
        if (LastStatus is not { } s) return;

        if (s.CriticalActive && !_lastCritical)
            Balloon("Temperatura critica", $"CPU {Fmt(s.CpuTemperature)}, GPU {Fmt(s.GpuTemperature)}: ventole al 100 %.", Forms.ToolTipIcon.Error);
        _lastCritical = s.CriticalActive;

        foreach (var f in s.Fans)
        {
            bool changed = !_lastFanStates.TryGetValue(f.ControlId, out var prev) || prev != f.State;
            _lastFanStates[f.ControlId] = f.State;
            if (changed && f.State is FanState.Stalled or FanState.SensorLost or FanState.Error)
                Balloon($"Ventola {f.Name}", f.Message ?? FanLabels.State(f.State), Forms.ToolTipIcon.Warning);
        }
    }

    private void Balloon(string title, string text, Forms.ToolTipIcon icon) =>
        _tray?.ShowBalloonTip(5000, title, text, icon);
}

internal static class ColorPresets
{
    public static readonly (string Name, string Hex)[] All =
    [
        ("Bianco", "FFFFFF"), ("Rosso", "FF0000"), ("Arancione", "FF6A00"), ("Giallo", "FFD000"),
        ("Verde", "00FF40"), ("Ciano", "00E5FF"), ("Blu", "0040FF"), ("Viola", "9B30FF"), ("Spento", "000000"),
    ];
}

internal static class FanLabels
{
    public static string State(FanState s) => s switch
    {
        FanState.Auto => "Segue la curva",
        FanState.Critical => "CRITICO - 100 %",
        FanState.SensorLost => "Sensore perso - BIOS",
        FanState.Stalled => "FERMA - BIOS",
        FanState.Error => "Errore - BIOS",
        _ => "BIOS",
    };
}

/// <summary>Icona generata al volo: un cerchio con sfumatura (evita file binari nel repository).</summary>
internal static class TrayIcon
{
    public static Drawing.Icon Create()
    {
        using var bmp = new Drawing.Bitmap(32, 32);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var brush = new Drawing.Drawing2D.LinearGradientBrush(
                new Drawing.Rectangle(0, 0, 32, 32), Drawing.Color.FromArgb(0x4F, 0xA3, 0xFF), Drawing.Color.FromArgb(0xC0, 0x4F, 0xFF), 45f);
            g.FillEllipse(brush, 2, 2, 28, 28);
            using var pen = new Drawing.Pen(Drawing.Color.White, 3);
            g.DrawArc(pen, 9, 9, 14, 14, 200, 280);
        }
        return Drawing.Icon.FromHandle(bmp.GetHicon());
    }
}
