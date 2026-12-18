using System.ComponentModel;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Lumivent.Core.Ipc;

namespace Lumivent.App;

public sealed record FanRow(string Name, string State, string Temperature, string Target, string Applied, string Rpm, string Message);

public partial class MainWindow : Window
{
    private const string AllDevices = "Tutti i dispositivi";
    private readonly App _app;
    private bool _allowClose;
    private IReadOnlyList<string> _shownDevices = [];

    public MainWindow(App app)
    {
        InitializeComponent();
        _app = app;
        foreach (var (name, hex) in ColorPresets.All)
        {
            var b = new Button
            {
                Content = name, Margin = new Thickness(0, 0, 6, 6), Tag = hex,
                BorderBrush = new SolidColorBrush(ToColor(hex)), BorderThickness = new Thickness(0, 0, 0, 3),
            };
            b.Click += async (_, _) => { HexBox.Text = hex; await ApplyAsync(); };
            PresetPanel.Children.Add(b);
        }
        DeviceBox.Items.Add(AllDevices);
        DeviceBox.SelectedIndex = 0;
        _app.StatusChanged += Refresh;
        Refresh();
    }

    public void AllowClose() { _allowClose = true; Close(); }

    /// <summary>Chiudere la finestra la nasconde: l'app resta vicino all'orologio.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose) { e.Cancel = true; Hide(); }
        else _app.StatusChanged -= Refresh;
        base.OnClosing(e);
    }

    private void Refresh()
    {
        var s = _app.LastStatus;
        if (s == null)
        {
            ServiceText.Text = "Servizio Lumivent non raggiungibile" + (_app.LastError is { } e ? $" ({e})" : "") +
                               ". Le ventole restano gestite dal BIOS.";
            CpuText.Text = GpuText.Text = "--";
            FanControlText.Text = "";
            FanGrid.ItemsSource = null;
            return;
        }

        ServiceText.Text = $"Servizio attivo - aggiornato alle {s.Time.ToLocalTime():HH:mm:ss}" +
                           (s.CriticalActive ? "  -  TEMPERATURA CRITICA: ventole al 100 %" : "");
        CpuText.Text = T(s.CpuTemperature);
        GpuText.Text = T(s.GpuTemperature);
        CpuText.Foreground = GpuText.Foreground = s.CriticalActive ? Brushes.OrangeRed : (Brush)FindResource("Fg");
        FanControlText.Text = s.FanControl;
        FanGrid.ItemsSource = s.Fans.Select(f => new FanRow(
            f.Name, FanLabels.State(f.State), T(f.Temperature),
            P(f.TargetDuty), P(f.AppliedDuty), f.Rpm is { } r ? $"{r:0}" : "n/d", f.Message ?? "")).ToList();

        if (!s.LightingDevices.SequenceEqual(_shownDevices))
        {
            _shownDevices = s.LightingDevices;
            DeviceBox.Items.Clear();
            DeviceBox.Items.Add(AllDevices);
            foreach (var d in s.LightingDevices) DeviceBox.Items.Add(d);
            DeviceBox.SelectedIndex = 0;
        }
        var profiles = s.LightingProfiles ?? [];
        if (!profiles.SequenceEqual(_shownProfiles))
        {
            _shownProfiles = profiles;
            object? keep = ProfileBox.SelectedItem;
            ProfileBox.Items.Clear();
            ProfileBox.Items.Add(NoProfile);
            foreach (var p in profiles) ProfileBox.Items.Add(p);
            ProfileBox.SelectedItem = keep is string k && (k == NoProfile || profiles.Contains(k)) ? k : s.ActiveLightingProfile ?? NoProfile;
            if (ProfileBox.SelectedItem == null) ProfileBox.SelectedIndex = 0;
        }
        ActiveProfileText.Text = "In uso: " + (s.ActiveLightingProfile ?? "nessuno (luci non gestite)");
        if (!s.LightingAvailable && LightText.Text.Length == 0) LightText.Text = "OpenRGB non attivo";
    }

    private const string NoProfile = "Nessuno (non gestire le luci)";
    private IReadOnlyList<string> _shownProfiles = [];

    private async void ActivateProfile_Click(object sender, RoutedEventArgs e)
    {
        string? name = ProfileBox.SelectedItem as string;
        var resp = await _app.SendProfileAsync(name == NoProfile ? null : name);
        LightText.Text = resp.Ok ? resp.Message ?? "Fatto." : resp.Error ?? "Comando non riuscito.";
        await _app.PollAsync();
    }

    private static string T(float? t) => t is { } v ? $"{v:0.0} °C" : "n/d";
    private static string P(float? d) => d is { } v ? $"{v:0} %" : "-";

    private static System.Windows.Media.Color ToColor(string hex) =>
        IpcProtocol.TryParseColor(hex, out byte r, out byte g, out byte b) ? System.Windows.Media.Color.FromRgb(r, g, b) : Colors.Transparent;

    private void HexBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (Preview != null) Preview.Background = new SolidColorBrush(ToColor(HexBox.Text));
    }

    private async void Apply_Click(object sender, RoutedEventArgs e) => await ApplyAsync();

    private async Task ApplyAsync()
    {
        string hex = HexBox.Text.Trim().TrimStart('#');
        if (!IpcProtocol.TryParseColor(hex, out _, out _, out _))
        {
            LightText.Text = "Colore non valido: usa il formato RRGGBB (es. FF8800).";
            return;
        }
        int? device = null;
        if (DeviceBox.SelectedItem is string sel && Regex.Match(sel, @"^\[(\d+)\]") is { Success: true } m)
            device = int.Parse(m.Groups[1].Value);
        LightText.Text = "Invio...";
        var resp = await _app.SendColorAsync(hex, device);
        LightText.Text = resp.Ok ? resp.Message ?? "Fatto." : resp.Error ?? "Comando non riuscito.";
    }

    private async void Reload_Click(object sender, RoutedEventArgs e)
    {
        await _app.ReloadAsync();
        await _app.PollAsync();
    }
}
