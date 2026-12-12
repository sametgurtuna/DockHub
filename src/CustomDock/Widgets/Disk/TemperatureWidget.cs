using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Dock;

namespace CustomDock.Widgets;

public sealed class TemperatureSettings : ObservableObject
{
    private bool _fahrenheit;

    public bool Fahrenheit { get => _fahrenheit; set => Set(ref _fahrenheit, value); }
}

/// <summary>A reading: a sensor's name, its temperature and, for graphics cards, the fan.</summary>
public sealed record TemperatureReading(string Name, double Celsius, double? FanPercent = null);

/// <summary>
/// Reads the temperatures Windows hands out without administrator rights: the ACPI thermal zones (usually the CPU
/// package or the motherboard) and NVIDIA graphics cards through nvidia-smi. One reader for all widgets, every 10
/// seconds while one is on the dock, keeping the last 10 minutes.
/// </summary>
internal static class TemperatureSensors
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);
    public const int HistoryLength = 60;

    private static readonly DispatcherTimer Timer = new() { Interval = Interval };
    private static readonly List<double> s_history = new();
    private static int s_users;
    private static bool s_reading;
    private static string? s_nvidiaSmi;
    private static bool s_lookedForNvidia;

    public static IReadOnlyList<TemperatureReading> Latest { get; private set; } = Array.Empty<TemperatureReading>();

    /// <summary>The hottest reading of each sample.</summary>
    public static IReadOnlyList<double> History => s_history;

    public static bool HasRead { get; private set; }

    public static event Action? Updated;

    static TemperatureSensors() => Timer.Tick += (_, _) => _ = ReadAsync();

    public static void Use()
    {
        if (s_users++ == 0)
        {
            Timer.Start();
            _ = ReadAsync();
        }
    }

    public static void Release()
    {
        if (--s_users <= 0)
        {
            s_users = 0;
            Timer.Stop();
        }
    }

    private static async Task ReadAsync()
    {
        if (s_reading) return;
        s_reading = true;
        try
        {
            var readings = await Task.Run(Read);
            Latest = readings;
            HasRead = true;
            if (readings.Count > 0)
            {
                s_history.Add(readings.Max(r => r.Celsius));
                if (s_history.Count > HistoryLength) s_history.RemoveAt(0);
            }
            Updated?.Invoke();
        }
        finally
        {
            s_reading = false;
        }
    }

    private static List<TemperatureReading> Read()
    {
        var list = new List<TemperatureReading>();
        list.AddRange(ReadThermalZones());
        list.AddRange(ReadNvidia());
        return list;
    }

    /// <summary>The "Thermal Zone Information" counters, which any user may read (unlike MSAcpi_ThermalZoneTemperature).</summary>
    private static IEnumerable<TemperatureReading> ReadThermalZones()
    {
        var list = new List<TemperatureReading>();
        try
        {
            using var searcher = new ManagementObjectSearcher("root\\CIMV2",
                "SELECT Name, Temperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation");
            int index = 0;
            foreach (ManagementObject zone in searcher.Get())
            {
                using (zone)
                {
                    index++;
                    if (zone["Temperature"] is not { } raw) continue;
                    double celsius = TemperatureMath.KelvinToCelsius(Convert.ToDouble(raw, CultureInfo.InvariantCulture));
                    if (!TemperatureMath.Plausible(celsius)) continue;
                    list.Add(new TemperatureReading(index == 1 ? L.T("System") : L.T("System {0}", index), celsius));
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"Thermal zones can't be read: {ex.Message}");
        }
        return list;
    }

    private static IEnumerable<TemperatureReading> ReadNvidia()
    {
        if (!s_lookedForNvidia)
        {
            s_lookedForNvidia = true;
            s_nvidiaSmi = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe"),
            }.FirstOrDefault(File.Exists);
        }
        if (s_nvidiaSmi is null) return Array.Empty<TemperatureReading>();
        var list = new List<TemperatureReading>();
        try
        {
            using var process = Process.Start(new ProcessStartInfo(s_nvidiaSmi, "--query-gpu=name,temperature.gpu,fan.speed --format=csv,noheader,nounits")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            });
            if (process is null) return list;
            string output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(3000)) process.Kill();
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = line.Split(',', StringSplitOptions.TrimEntries);
                if (parts.Length < 2 || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var celsius)) continue;
                double? fan = parts.Length > 2 && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : null;
                list.Add(new TemperatureReading(parts[0], celsius, fan));
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"nvidia-smi failed: {ex.Message}");
            s_nvidiaSmi = null;
        }
        return list;
    }
}

/// <summary>The hottest sensor on the dock; every sensor, the fan and the last 10 minutes in the panel.</summary>
public sealed class TemperatureWidget : WidgetBase
{
    public const string Icon = "M14,14.76 V4.5 A2.5,2.5 0 0 0 9,4.5 V14.76 A4.5,4.5 0 1 0 14,14.76 Z M11.5,10 V17.5";

    private readonly StackPanel _numberLayout;
    private readonly TextBlock _numberValue;
    private readonly StackPanel _chartLayout;
    private readonly TextBlock _chartValue;
    private readonly TextBlock _chartCaption;
    private readonly Sparkline _chart;
    private readonly Popup _popup;
    private readonly StackPanel _panel;
    private TemperatureSettings _settings = new();
    private IReadOnlyList<TemperatureReading> _readings = Array.Empty<TemperatureReading>();
    private IReadOnlyList<double> _history = Array.Empty<double>();
    private bool _read;

    public TemperatureWidget()
    {
        Background = System.Windows.Media.Brushes.Transparent;
        _numberValue = WidgetUi.Text("TitleText", "-", 15);
        _numberLayout = new StackPanel
        {
            Name = "Layout_number",
            VerticalAlignment = VerticalAlignment.Center,
            Children = { WidgetUi.Text("CaptionText", L.T("Temp.")), _numberValue },
        };
        _chartValue = WidgetUi.Text("TitleText", "-", 14);
        _chartCaption = WidgetUi.Text("CaptionText", L.T("Temperature"));
        _chart = new Sparkline { Width = 64, Height = 24, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, SecondaryStroke = System.Windows.Media.Brushes.Transparent };
        _chartLayout = new StackPanel
        {
            Name = "Layout_chart",
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _chartCaption, _chartValue } }, _chart },
        };
        (_popup, _, _panel) = WidgetUi.Flyout(FlyoutSize.Standard, L.T("Temperatures"), null);
        Content = new Grid { Background = System.Windows.Media.Brushes.Transparent, Children = { _numberLayout, _chartLayout, _popup } };
        Cursor = System.Windows.Input.Cursors.Hand;
        MouseLeftButtonUp += (_, e) =>
        {
            if (DockDragHelper.JustDragged) return;
            e.Handled = true;
            BuildPanel();
            OpenPopup(_popup);
        };
    }

    protected override void OnAttached()
    {
        _settings = GetSettings<TemperatureSettings>();
        _settings.PropertyChanged += OnSettingsChanged;
        if (IsPreview)
        {
            _readings = new[] { new TemperatureReading(L.T("System"), 52), new TemperatureReading("GeForce RTX 4070", 61, 38) };
            _history = new double[] { 55, 57, 58, 61, 60, 64, 62, 61, 59, 61 };
            _read = true;
            Render();
            return;
        }
        TemperatureSensors.Updated += OnUpdated;
        TemperatureSensors.Use();
        OnUpdated();
    }

    protected override void OnDetached()
    {
        _settings.PropertyChanged -= OnSettingsChanged;
        if (IsPreview) return;
        TemperatureSensors.Updated -= OnUpdated;
        TemperatureSensors.Release();
    }

    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Render();

    private void OnUpdated()
    {
        _readings = TemperatureSensors.Latest;
        _history = TemperatureSensors.History.ToList();
        _read = TemperatureSensors.HasRead;
        Render();
    }

    protected override void OnVariantChanged()
    {
        ShowLayout(_numberLayout, _chartLayout);
        Render();
    }

    private string Degrees(double celsius)
    {
        double value = _settings.Fahrenheit ? TemperatureMath.ToFahrenheit(celsius) : celsius;
        return $"{Math.Round(value).ToString(CultureInfo.CurrentCulture)}°";
    }

    private TemperatureReading? Hottest => _readings.OrderByDescending(r => r.Celsius).FirstOrDefault();

    private void Render()
    {
        var hottest = Hottest;
        string brush = hottest is null ? "TextSecondaryBrush" : TemperatureMath.BrushFor(hottest.Celsius);
        string text = hottest is null ? (_read ? L.T("n/a") : "…") : Degrees(hottest.Celsius);
        foreach (var value in new[] { _numberValue, _chartValue })
        {
            value.Text = text;
            value.SetResourceReference(TextBlock.ForegroundProperty, brush);
        }
        _chartCaption.Text = hottest?.Name ?? L.T("Temperature");
        _chart.SetResourceReference(Sparkline.PrimaryStrokeProperty, hottest is null ? "AccentGreenBrush" : brush);
        _chart.SetData(_history, Array.Empty<double>());
        ToolTip = _readings.Count == 0
            ? (_read ? L.T("This PC shares no temperatures without administrator rights.") : L.T("Reading…"))
            : string.Join("\n", _readings.Select(r => $"{r.Name}: {Degrees(r.Celsius)}" + (r.FanPercent is { } fan ? " · " + L.T("fan {0}%", Math.Round(fan)) : "")));
        if (_popup.IsOpen) BuildPanel();
        RefreshCompact();
    }

    private void BuildPanel()
    {
        _panel.Children.Clear();
        if (_readings.Count == 0)
        {
            _panel.Children.Add(_read
                ? WidgetUi.EmptyState("", L.T("No temperatures to show"),
                    L.T("Windows shares temperatures only on some PCs without administrator rights: the ACPI thermal zones and NVIDIA graphics cards. DockHub doesn't ask for administrator rights."))
                : WidgetUi.EmptyState("", L.T("Reading…")));
            return;
        }
        foreach (var reading in _readings)
        {
            _panel.Children.Add(WidgetUi.InfoRow(reading.Name, Degrees(reading.Celsius), TemperatureMath.BrushFor(reading.Celsius)));
            if (reading.FanPercent is { } fan)
                _panel.Children.Add(WidgetUi.InfoRow("    " + L.T("Fan"), $"{Math.Round(fan).ToString(CultureInfo.CurrentCulture)}%"));
        }
        var chart = new Sparkline { Height = 48, Margin = new Thickness(4, 10, 4, 4), SecondaryStroke = System.Windows.Media.Brushes.Transparent };
        chart.SetResourceReference(Sparkline.PrimaryStrokeProperty, Hottest is { } h ? TemperatureMath.BrushFor(h.Celsius) : "AccentGreenBrush");
        chart.SetData(_history, Array.Empty<double>());
        _panel.Children.Add(chart);
        _panel.Children.Add(WidgetUi.Note(L.T("The hottest sensor over the last 10 minutes. Thermal zones are often the motherboard rather than the CPU cores; other sensors need administrator rights, which DockHub doesn't ask for.")));
    }

    protected override void UpdateCompact(CompactTile tile)
    {
        var hottest = Hottest;
        tile.ShowGlyph(Descriptor.Icon, hottest is null ? "TextSecondaryBrush" : TemperatureMath.BrushFor(hottest.Celsius));
        tile.Text = hottest is null ? null : Degrees(hottest.Celsius);
    }
}
