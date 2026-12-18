using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Lumivent.Core.Fans;
using Lumivent.Core.Ipc;
using Lumivent.Core.Lighting;

namespace Lumivent.App;

public sealed record FanRow(string Name, string Sub, Brush SubBrush, double BarWidth, Brush BarBrush, string Rpm, string DutyText);

/// <summary>Dispositivo luci con la sua casella "includi" (condivisa tra vista Effetti e Mappa LED).</summary>
public sealed class DeviceItem(int index, string name) : INotifyPropertyChanged
{
    private bool _checked = true;
    public int Index { get; } = index;
    public string Label { get; } = name;
    public bool IsChecked
    {
        get => _checked;
        set { if (_checked == value) return; _checked = value; PropertyChanged?.Invoke(this, new(nameof(IsChecked))); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Finestra principale in stile "Grafite": schermata Ventole e schermata Luci RGB (Effetti / Mappa LED).</summary>
public partial class MainWindow : Window
{
    /// <summary>Effetti mostrati, nell'ordine di Gigabyte Control Center; Colors = colori usati dall'effetto.</summary>
    private static readonly (EffectType Type, string Name, int Colors)[] Effects =
    [
        (EffectType.Static, "Statico", 1), (EffectType.Breathing, "Respiro", 1),
        (EffectType.Flash, "Lampeggio", 1), (EffectType.DoubleFlash, "Doppio lampeggio", 1),
        (EffectType.ColorCycle, "Ciclo colori", 0), (EffectType.Rainbow, "Arcobaleno", 0),
        (EffectType.Gradient, "Sfumatura", 2), (EffectType.ColorShift, "Cambio colore", 2),
        (EffectType.Tricolor, "Tricolore", 3), (EffectType.Dazzle, "Scintille", 0),
        (EffectType.Comet, "Cometa", 1), (EffectType.Temperature, "Temperatura", 2),
    ];

    private static readonly string[] PaletteColors =
        ["FFFFFF", "FF2D55", "FF3B30", "FF6A00", "FFD000", "22C55E", "00E5FF", "2D6BFF", "0040FF", "9B30FF", "FF00C8", "000000"];

    private const string LiveProfileName = "Personalizzato";
    private const int PreviewLeds = 24;

    private readonly App _app;
    private bool _allowClose;
    private bool _loading;
    private bool _ready;

    // Stato dell'effetto in modifica
    private EffectType _effect = EffectType.Static;
    private readonly string[] _colors = ["FFFFFF", "FF0000", "0000FF"];
    private LightingProfile _base = new();
    private string? _lastKnownJson;
    private readonly DispatcherTimer _applyTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };

    private readonly List<DeviceItem> _devices = [];
    private IReadOnlyList<string> _shownDevices = [];
    private readonly Dictionary<EffectType, (RadioButton Tile, RadioButton Chip, SolidColorBrush[] Cells)> _effectUi = new();
    private readonly List<(DeviceItem Device, FrameworkElement Row, SolidColorBrush[] Cells)> _mapUi = [];

    private readonly DispatcherTimer _animTimer = new() { Interval = TimeSpan.FromMilliseconds(66) };
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    public MainWindow(App app)
    {
        InitializeComponent();
        _app = app;
        BuildEffects();
        BuildPalette();
        Slot1.Checked += Slot_Checked; Slot2.Checked += Slot_Checked; Slot3.Checked += Slot_Checked;
        DeviceList.ItemsSource = _devices;
        _applyTimer.Tick += async (_, _) => { _applyTimer.Stop(); await ApplyLiveAsync(); };
        _animTimer.Tick += (_, _) => Animate();
        IsVisibleChanged += (_, _) => UpdateAnimation();
        SourceInitialized += (_, _) => DarkTitleBar();
        _ready = true;
        ShowEffectUi();
        _app.StatusChanged += Refresh;
        Refresh();
    }

    public void AllowClose() { _allowClose = true; Close(); }

    /// <summary>Chiudere la finestra la nasconde: l'app resta vicino all'orologio.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose) { e.Cancel = true; Hide(); }
        else { _app.StatusChanged -= Refresh; _animTimer.Stop(); _applyTimer.Stop(); }
        base.OnClosing(e);
    }

    // ------------------------------------------------------------------ navigazione

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (FansView == null) return;
        bool fans = NavFans.IsChecked == true;
        FansView.Visibility = fans ? Visibility.Visible : Visibility.Collapsed;
        LightsView.Visibility = fans ? Visibility.Collapsed : Visibility.Visible;
        UpdateAnimation();
    }

    private void LightView_Checked(object sender, RoutedEventArgs e)
    {
        if (EffectsPane == null) return;
        bool map = ViewMap.IsChecked == true;
        EffectsPane.Visibility = map ? Visibility.Collapsed : Visibility.Visible;
        MapPane.Visibility = map ? Visibility.Visible : Visibility.Collapsed;
        LightSub.Text = map ? "Ogni dispositivo, LED per LED, con l'effetto in corso"
                            : "Un effetto per tutto il PC, sincronizzato tra Corsair, Gigabyte e scheda video";
    }

    // ------------------------------------------------------------------ stato dal servizio

    private void Refresh()
    {
        var s = _app.LastStatus;
        if (s == null)
        {
            ServiceDot.Fill = (Brush)FindResource("Danger");
            ServiceTitle.Text = "Servizio non raggiungibile";
            ServiceDetail.Text = "Le ventole restano gestite dal BIOS." + (_app.LastError is { } err ? $" ({err})" : "");
            CpuText.Text = GpuText.Text = "--";
            FanControlText.Text = "Il servizio Lumivent non risponde.";
            FanList.ItemsSource = null;
            NoFansText.Visibility = Visibility.Visible;
            return;
        }

        ServiceDot.Fill = (Brush)FindResource(s.CriticalActive ? "Danger" : "Accent");
        ServiceTitle.Text = s.CriticalActive ? "Temperatura critica" : "Servizio attivo";
        ServiceDetail.Text = $"Aggiornato alle {s.Time.ToLocalTime():HH:mm:ss}";
        RefreshFans(s);
        RefreshLights(s);
    }

    private void RefreshFans(StatusSnapshot s)
    {
        var muted = (Brush)FindResource("Muted");
        var danger = (Brush)FindResource("Danger");
        CpuText.Text = Temp(s.CpuTemperature);
        GpuText.Text = Temp(s.GpuTemperature);
        CpuText.Foreground = GpuText.Foreground = s.CriticalActive ? danger : (Brush)FindResource("Fg");
        int managed = s.Fans.Count(f => f.State is FanState.Auto or FanState.Critical);
        FanControlText.Text = s.CriticalActive ? "Temperatura critica: tutte le ventole al 100%"
            : managed > 0 ? $"{managed} {(managed == 1 ? "ventola controllata" : "ventole controllate")} da Lumivent, le altre restano al BIOS"
            : s.FanControl;
        FanControlText.Foreground = s.CriticalActive ? danger : muted;

        NoFansText.Visibility = s.Fans.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (s.Fans.Count == 0) NoFansText.Text = "Nessuna ventola configurata: tutte restano gestite dal BIOS.";
        FanList.ItemsSource = s.Fans.Select(f =>
        {
            float? duty = f.AppliedDuty ?? f.TargetDuty;
            bool isManaged = f.State is FanState.Auto or FanState.Critical;
            string sub = FanLabels.State(f.State) + (isManaged && duty is { } d ? $" · {d:0}%" : "");
            return new FanRow(f.Name, sub, f.State is FanState.Stalled or FanState.SensorLost or FanState.Error ? danger : muted,
                isManaged && duty is { } w ? Math.Clamp(w, 0, 100) * 1.5 : 0,
                (Brush)FindResource(f.State == FanState.Critical ? "Danger" : "Accent"),
                f.Rpm is { } r ? r.ToString("N0", CultureInfo.GetCultureInfo("it-IT")) + " rpm" : "—",
                duty is { } dt ? $"Potenza {dt:0}%" : "Gestita dal BIOS");
        }).ToList();

        var mode = s.FanMode;
        _loading = true;
        foreach (var rb in new[] { ModeSilent, ModeNormal, ModeFull, ModeCustom })
        {
            rb.IsEnabled = mode != null;
            rb.IsChecked = mode != null && (string)rb.Tag == mode.ToString();
        }
        _loading = false;
        ShowMode(mode, s.CpuTemperature);
    }

    private void ShowMode(FanMode? mode, float? cpu)
    {
        MoodText.Text = mode switch
        {
            FanMode.Silent => "Silenziosa: le ventole girano appena e accelerano solo oltre i 60 °C",
            FanMode.Normal => "Bilanciata: rumore contenuto, temperature sotto controllo",
            FanMode.FullSpeed => "Massima: tutte le ventole al 100%, raffreddamento al limite",
            FanMode.Custom => "Personalizzata: ogni ventola segue la curva che hai tarato",
            _ => "Nessuna configurazione ventole: crea prima le ventole con 'lumivent fan-config'",
        };
        CurveTitle.Text = "Curva · " + (mode switch
        {
            FanMode.Silent => "Silent", FanMode.Normal => "Normal", FanMode.FullSpeed => "Full Speed", FanMode.Custom => "Personalizzata", _ => "—",
        });

        bool preset = mode is FanMode.Silent or FanMode.Normal or FanMode.FullSpeed;
        CustomCurveText.Visibility = preset ? Visibility.Collapsed : Visibility.Visible;
        CurveLine.Points.Clear();
        if (preset)
        {
            var pts = FanCurve.For(mode!.Value, []).ToList();
            var all = new List<CurvePoint> { new(20, pts[0].Duty) };
            all.AddRange(pts.Where(p => p.Temp is > 20 and < 100));
            all.Add(new(100, pts[^1].Duty));
            foreach (var p in all) CurveLine.Points.Add(new Point(X(p.Temp), 200 - p.Duty * 1.8));
        }
        if (cpu is { } t && preset)
        {
            TempMarker.X1 = TempMarker.X2 = X(Math.Clamp(t, 20, 100));
            TempMarker.Visibility = Visibility.Visible;
        }
        else TempMarker.Visibility = Visibility.Collapsed;

        static double X(float temp) => 22 + (temp - 20) * 3.1;
    }

    private async void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string tag }) return;
        var mode = Enum.Parse<FanMode>(tag);
        ShowMode(mode, _app.LastStatus?.CpuTemperature);
        var resp = await _app.SendFanModeAsync(mode);
        if (resp.Ok) await _app.PollAsync();
    }

    // ------------------------------------------------------------------ luci: costruzione interfaccia

    private void BuildEffects()
    {
        foreach (var (type, name, _) in Effects)
        {
            var cells = new SolidColorBrush[PreviewLeds];
            var strip = new UniformGrid { Rows = 1, Columns = PreviewLeds, Height = 22, UseLayoutRounding = false };
            for (int i = 0; i < PreviewLeds; i++)
            {
                cells[i] = new SolidColorBrush(Colors.Black);
                // Leggera sovrapposizione: niente righe scure tra un LED e l'altro
                strip.Children.Add(new Rectangle { Fill = cells[i], Margin = new Thickness(0, 0, -0.6, 0) });
            }
            var stripBox = new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = strip, Background = Brushes.Black };
            stripBox.Clip = new RectangleGeometry(new Rect(0, 0, 1000, 22), 6, 6);
            stripBox.SizeChanged += (_, a) => stripBox.Clip = new RectangleGeometry(new Rect(a.NewSize), 6, 6);

            var tile = new RadioButton
            {
                Style = (Style)FindResource("Choice"), GroupName = "fx", Margin = new Thickness(0, 0, 10, 10), MinHeight = 80,
                Padding = new Thickness(12), Tag = type,
                Content = new StackPanel
                {
                    Children =
                    {
                        stripBox,
                        new TextBlock { Text = name, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 9, 0, 0), TextWrapping = TextWrapping.Wrap },
                    },
                },
            };
            AutomationProperties_SetName(tile, "Effetto " + name);
            tile.Checked += Effect_Checked;
            EffectGrid.Children.Add(tile);

            var chip = new RadioButton
            {
                Style = (Style)FindResource("Choice"), GroupName = "fxchip", Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(13, 8, 13, 8), Tag = type,
                Content = new TextBlock { Text = name, FontSize = 13, FontWeight = FontWeights.SemiBold },
            };
            chip.Checked += Effect_Checked;
            EffectChips.Children.Add(chip);

            _effectUi[type] = (tile, chip, cells);
        }
    }

    private static void AutomationProperties_SetName(DependencyObject o, string name) =>
        System.Windows.Automation.AutomationProperties.SetName(o, name);

    private void BuildPalette()
    {
        foreach (var hex in PaletteColors)
        {
            var b = new Button { Style = (Style)FindResource("Swatch"), Background = new SolidColorBrush(ToColor(hex)), ToolTip = "#" + hex };
            AutomationProperties_SetName(b, "Colore " + hex);
            b.Click += (_, _) => SetSlotColor(hex);
            Palette.Children.Add(b);
        }
    }

    private void RebuildMap()
    {
        MapRows.Items.Clear();
        _mapUi.Clear();
        foreach (var d in _devices)
        {
            int leds = d.Index == 1000 ? 6 : Regex.IsMatch(d.Label, "DRAM|Vengeance|DDR", RegexOptions.IgnoreCase) ? 12 : 30;
            var cells = new SolidColorBrush[leds];
            var strip = new UniformGrid { Rows = 1, Columns = leds, Height = 16, VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < leds; i++)
            {
                cells[i] = new SolidColorBrush(Colors.Black);
                strip.Children.Add(new Border { Background = cells[i], CornerRadius = new CornerRadius(3), Margin = new Thickness(1.5, 0, 1.5, 0) });
            }
            var check = new CheckBox { VerticalAlignment = VerticalAlignment.Center, DataContext = d, Margin = new Thickness(0, 0, 12, 0) };
            check.SetBinding(ToggleButton.IsCheckedProperty, nameof(DeviceItem.IsChecked));
            check.Click += Device_Click;
            AutomationProperties_SetName(check, "Includi " + d.Label);
            var name = new TextBlock { Text = d.Label, FontSize = 13, Width = 220, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = d.Label };
            var count = new TextBlock { Text = leds + (d.Index == 1000 ? " zone" : " LED"), FontSize = 12, Width = 60, Foreground = (Brush)FindResource("Muted"), VerticalAlignment = VerticalAlignment.Center };

            var grid = new DockPanel { Height = 44 };
            DockPanel.SetDock(check, Dock.Left); DockPanel.SetDock(name, Dock.Left); DockPanel.SetDock(count, Dock.Left);
            grid.Children.Add(check); grid.Children.Add(name); grid.Children.Add(count); grid.Children.Add(strip);
            var row = new Border { BorderBrush = new SolidColorBrush(Color.FromRgb(0x22, 0x26, 0x2A)), BorderThickness = new Thickness(0, 1, 0, 0), Child = grid };
            MapRows.Items.Add(row);
            _mapUi.Add((d, row, cells));
        }
    }

    // ------------------------------------------------------------------ luci: stato

    private void RefreshLights(StatusSnapshot s)
    {
        if (!s.LightingDevices.SequenceEqual(_shownDevices))
        {
            _shownDevices = s.LightingDevices;
            var keep = _devices.ToDictionary(d => d.Index, d => d.IsChecked);
            _devices.Clear();
            foreach (var label in s.LightingDevices)
            {
                var m = Regex.Match(label, @"^\[(\d+)\]\s*(.*)$");
                if (!m.Success) continue;
                int idx = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                _devices.Add(new DeviceItem(idx, m.Groups[2].Value)
                {
                    IsChecked = keep.TryGetValue(idx, out bool c) ? c : _base.Devices == null || _base.Devices.Contains(idx),
                });
            }
            DeviceList.ItemsSource = null;
            DeviceList.ItemsSource = _devices;
            RebuildMap();
            ShowEffectUi();
        }

        if (!s.LightingAvailable)
            LightMessage.Text = "OpenRGB non è attivo: le luci non possono essere comandate.";

        // Aggiorna i controlli dall'effetto attivo, se è cambiato altrove (menu, CLI, profilo scelto)
        if (s.ActiveLightingDetail is { } p && !_applyTimer.IsEnabled)
        {
            string json = JsonSerializer.Serialize(p, IpcProtocol.Json);
            if (json != _lastKnownJson) { _lastKnownJson = json; LoadProfile(p); }
        }
        ProfilesButton.Content = "Profilo: " + (s.ActiveLightingProfile ?? "nessuno") + "  ▾";
    }

    private void LoadProfile(LightingProfile p)
    {
        _loading = true;
        _base = p;
        _effect = p.Effect;
        _colors[0] = p.Color; _colors[1] = p.Color2; _colors[2] = p.Color3;
        SpeedSlider.Value = Math.Clamp(24.0 / p.PeriodSeconds, 1, 10);
        BrightSlider.Value = Math.Clamp(p.Brightness, 5, 100);
        foreach (var d in _devices) d.IsChecked = p.Devices == null || p.Devices.Contains(d.Index);
        _loading = false;
        ShowEffectUi();
    }

    private LightingProfile Current(string name) => new()
    {
        Name = name,
        Effect = _effect,
        Color = _colors[0], Color2 = _colors[1], Color3 = _colors[2],
        PeriodSeconds = Math.Round(24.0 / SpeedSlider.Value, 1),
        Brightness = (int)Math.Round(BrightSlider.Value),
        TemperatureSource = _base.TemperatureSource,
        MinTemperature = _base.MinTemperature,
        MaxTemperature = _base.MaxTemperature,
        Devices = _devices.Count == 0 || _devices.All(d => d.IsChecked) ? null : _devices.Where(d => d.IsChecked).Select(d => d.Index).ToList(),
    };

    /// <summary>Aggiorna titoli, selezioni e controlli visibili per l'effetto corrente.</summary>
    private void ShowEffectUi()
    {
        _loading = true;
        var def = Effects.FirstOrDefault(e => e.Type == _effect);
        string name = def.Name ?? (_effect == EffectType.Off ? "Spento" : _effect.ToString());
        foreach (var (type, ui) in _effectUi)
        {
            ui.Tile.IsChecked = type == _effect;
            ui.Chip.IsChecked = type == _effect;
        }
        EffectTitle.Text = name;
        int n = def.Name == null ? 0 : def.Colors;
        ColorsBox.Visibility = n == 0 ? Visibility.Collapsed : Visibility.Visible;
        Slot2.Visibility = n >= 2 ? Visibility.Visible : Visibility.Collapsed;
        Slot3.Visibility = n >= 3 ? Visibility.Visible : Visibility.Collapsed;
        if ((Slot2.IsChecked == true && n < 2) || (Slot3.IsChecked == true && n < 3)) Slot1.IsChecked = true;
        Slot1.Background = new SolidColorBrush(ToColor(_colors[0]));
        Slot2.Background = new SolidColorBrush(ToColor(_colors[1]));
        Slot3.Background = new SolidColorBrush(ToColor(_colors[2]));
        Slot1.ToolTip = _effect == EffectType.Temperature ? "Colore a freddo" : "Colore 1";
        Slot2.ToolTip = _effect == EffectType.Temperature ? "Colore a caldo" : "Colore 2";
        HexBox.Text = _colors[SelectedSlot()];
        SpeedBox.Visibility = _effect is EffectType.Static or EffectType.Temperature or EffectType.Off ? Visibility.Collapsed : Visibility.Visible;
        SpeedValue.Text = $"un ciclo ogni {24.0 / SpeedSlider.Value:0.#} s";
        BrightValue.Text = $"{BrightSlider.Value:0}%";
        MapTitle.Text = $"{name} · {_devices.Count(d => d.IsChecked)} dispositivi su {_devices.Count}";
        _loading = false;
        Animate();
    }

    private int SelectedSlot() => Slot2.IsChecked == true ? 1 : Slot3.IsChecked == true ? 2 : 0;

    // ------------------------------------------------------------------ luci: interazioni

    private void Effect_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: EffectType type }) return;
        _effect = type;
        ShowEffectUi();
        ScheduleApply();
    }

    private void Slot_Checked(object sender, RoutedEventArgs e)
    {
        if (HexBox != null) HexBox.Text = _colors[SelectedSlot()];
    }

    private void SetSlotColor(string hex)
    {
        _colors[SelectedSlot()] = hex.ToUpperInvariant();
        ShowEffectUi();
        ScheduleApply();
    }

    private void HexBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) HexBox_Commit(sender, e);
    }

    private void HexBox_Commit(object sender, RoutedEventArgs e)
    {
        string hex = HexBox.Text.Trim().TrimStart('#');
        if (!Rgb.TryParse(hex, out _))
        {
            LightMessage.Text = "Colore non valido: usa il formato RRGGBB (es. FF8800).";
            HexBox.Text = _colors[SelectedSlot()];
            return;
        }
        if (!string.Equals(hex, _colors[SelectedSlot()], StringComparison.OrdinalIgnoreCase)) SetSlotColor(hex);
    }

    private void Setting_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || !_ready) return;
        ShowEffectUi();
        ScheduleApply();
    }

    private void Device_Click(object sender, RoutedEventArgs e)
    {
        ShowEffectUi();
        ScheduleApply();
    }

    private void ScheduleApply()
    {
        _applyTimer.Stop();
        _applyTimer.Start();
    }

    private async Task ApplyLiveAsync()
    {
        var p = Current(LiveProfileName);
        LightMessage.Text = "Applico…";
        var resp = await _app.SendLightingAsync(p);
        if (resp.Ok) { _lastKnownJson = JsonSerializer.Serialize(p, IpcProtocol.Json); _base = p; LightMessage.Text = "Applicato a tutte le luci selezionate."; }
        else LightMessage.Text = resp.Error ?? "Comando non riuscito.";
    }

    private async void SaveProfile_Click(object sender, RoutedEventArgs e)
    {
        string name = ProfileNameBox.Text.Trim();
        if (name.Length == 0 || name.Length > 40) { LightMessage.Text = "Scrivi un nome di 1-40 caratteri."; return; }
        if (string.Equals(name, LiveProfileName, StringComparison.OrdinalIgnoreCase)) { LightMessage.Text = "Scegli un nome diverso da \"Personalizzato\"."; return; }
        _applyTimer.Stop();
        var p = Current(name);
        var resp = await _app.SendLightingAsync(p);
        if (resp.Ok) { _lastKnownJson = JsonSerializer.Serialize(p, IpcProtocol.Json); _base = p; LightMessage.Text = $"Profilo \"{name}\" salvato e attivo."; await _app.PollAsync(); }
        else LightMessage.Text = resp.Error ?? "Profilo non salvato.";
    }

    private void Profiles_Click(object sender, RoutedEventArgs e)
    {
        var s = _app.LastStatus;
        var menu = new ContextMenu { PlacementTarget = ProfilesButton, Placement = PlacementMode.Bottom };
        if (s?.LightingProfiles is not { Count: > 0 } list)
            menu.Items.Add(new MenuItem { Header = "Servizio non raggiungibile", IsEnabled = false });
        else
        {
            foreach (var name in list)
            {
                var item = new MenuItem { Header = name, IsCheckable = true, IsChecked = name == s.ActiveLightingProfile };
                item.Click += async (_, _) => await ChooseProfileAsync(name);
                menu.Items.Add(item);
            }
            menu.Items.Add(new Separator());
            var none = new MenuItem { Header = "Non gestire le luci" };
            none.Click += async (_, _) => await ChooseProfileAsync(null);
            menu.Items.Add(none);
        }
        menu.IsOpen = true;
    }

    private async Task ChooseProfileAsync(string? name)
    {
        _applyTimer.Stop();
        var resp = await _app.SendProfileAsync(name);
        LightMessage.Text = resp.Ok ? resp.Message ?? "Fatto." : resp.Error ?? "Comando non riuscito.";
        _lastKnownJson = null; // ricarica i controlli dal profilo scelto
        await _app.PollAsync();
    }

    // ------------------------------------------------------------------ anteprime animate

    private void UpdateAnimation()
    {
        bool run = IsVisible && LightsView.Visibility == Visibility.Visible;
        if (run && !_animTimer.IsEnabled) _animTimer.Start();
        else if (!run) _animTimer.Stop();
    }

    private void Animate()
    {
        double t = _clock.Elapsed.TotalSeconds;
        float? temp = _app.LastStatus?.CpuTemperature ?? 55;
        var cur = Current(LiveProfileName);
        foreach (var (type, ui) in _effectUi)
        {
            var p = Current(LiveProfileName);
            p.Effect = type;
            p.Brightness = 100;
            if (type is EffectType.Static or EffectType.Temperature) p.PeriodSeconds = 4;
            Paint(ui.Cells, EffectEngine.Render(p, ui.Cells.Length, t, temp));
        }
        foreach (var (device, row, cells) in _mapUi)
        {
            row.Opacity = device.IsChecked ? 1 : 0.35;
            if (device.IsChecked) Paint(cells, EffectEngine.Render(cur, cells.Length, t, temp));
            else foreach (var c in cells) c.Color = Color.FromRgb(0x24, 0x28, 0x2C);
        }
    }

    private static void Paint(SolidColorBrush[] cells, Rgb[] frame)
    {
        for (int i = 0; i < cells.Length && i < frame.Length; i++)
        {
            var f = frame[i];
            // I LED spenti restano visibili come "slot" grigio scuro
            cells[i].Color = f.R + f.G + f.B < 24 ? Color.FromRgb(0x24, 0x28, 0x2C) : Color.FromRgb(f.R, f.G, f.B);
        }
    }

    // ------------------------------------------------------------------ utilità

    private static string Temp(float? t) => t is { } v ? $"{v:0} °C" : "n/d";

    private static Color ToColor(string hex) =>
        Rgb.TryParse(hex, out var c) ? Color.FromRgb(c.R, c.G, c.B) : Colors.Transparent;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Barra del titolo scura (Windows 11), coerente con il resto della finestra.</summary>
    private void DarkTitleBar()
    {
        try
        {
            int on = 1;
            DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref on, sizeof(int));
        }
        catch (DllNotFoundException) { }
    }
}
