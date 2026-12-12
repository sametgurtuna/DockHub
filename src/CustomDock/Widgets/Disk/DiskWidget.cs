using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using CustomDock.Controls;
using CustomDock.Core;
using CustomDock.Dock;

namespace CustomDock.Widgets;

/// <summary>A drive the widget can show: "" is the fullest one.</summary>
public sealed record DriveChoice(string Id, string Label)
{
    public override string ToString() => Label;
}

public sealed class DiskSettings : ObservableObject
{
    private string _drive = "";

    /// <summary>The drive shown on the dock ("C:\"), or empty for the fullest.</summary>
    public string Drive { get => _drive; set => Set(ref _drive, value ?? ""); }

    /// <summary>The choices for Settings: the fullest drive, then every drive there is now.</summary>
    public static IReadOnlyList<DriveChoice> Choices =>
        new[] { new DriveChoice("", L.T("The fullest drive")) }
            .Concat(DiskWidget.ReadDrives().Select(d => new DriveChoice(d.Name, d.Title)))
            .ToList();
}

/// <summary>How full the drives are: the fullest (or a chosen) one on the dock, every drive in the panel.</summary>
public sealed class DiskWidget : WidgetBase
{
    public const string Icon = "M4,6 H20 A1,1 0 0 1 21,7 V11 A1,1 0 0 1 20,12 H4 A1,1 0 0 1 3,11 V7 A1,1 0 0 1 4,6 Z M4,12 H20 A1,1 0 0 1 21,13 V17 A1,1 0 0 1 20,18 H4 A1,1 0 0 1 3,17 V13 A1,1 0 0 1 4,12 Z M17,9 H17.01 M17,15 H17.01";

    internal sealed record DriveState(string Name, string Title, long Total, long Free, bool Removable)
    {
        public double Used => DiskMath.UsedPercent(Total, Free);
        public string Letter => Name.TrimEnd('\\');
    }

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    private readonly DispatcherTimer _timer = new() { Interval = Interval };
    private readonly StackPanel _ringLayout;
    private readonly RingGauge _ring;
    private readonly TextBlock _ringValue;
    private readonly TextBlock _ringCaption;
    private readonly StackPanel _barLayout;
    private readonly StackPanel _allLayout;
    private readonly Popup _popup;
    private readonly StackPanel _panel;
    private DiskSettings _settings = new();
    private IReadOnlyList<DriveState> _drives = Array.Empty<DriveState>();

    public DiskWidget()
    {
        Background = System.Windows.Media.Brushes.Transparent;
        var ring = WidgetUi.Ring("C:", "AccentGreenBrush", "GreenTrackBrush");
        (_ring, _ringValue, _ringCaption) = (ring.Ring, ring.Value, (TextBlock)ring.Panel.Children[1]);
        _ringLayout = new StackPanel { Name = "Layout_ring", VerticalAlignment = VerticalAlignment.Center, Children = { ring.Panel } };
        _barLayout = new StackPanel { Name = "Layout_bar", VerticalAlignment = VerticalAlignment.Center };
        _allLayout = new StackPanel { Name = "Layout_all", VerticalAlignment = VerticalAlignment.Center };

        (_popup, _, _panel) = WidgetUi.Flyout(FlyoutSize.Standard, L.T("Disk space"), null);
        Content = new Grid { Background = System.Windows.Media.Brushes.Transparent, Children = { _ringLayout, _barLayout, _allLayout, _popup } };
        Cursor = System.Windows.Input.Cursors.Hand;
        MouseLeftButtonUp += (_, e) =>
        {
            if (DockDragHelper.JustDragged) return;
            e.Handled = true;
            BuildPanel();
            OpenPopup(_popup);
        };
        _timer.Tick += (_, _) => Refresh();
    }

    /// <summary>The fixed and removable drives that are ready (no network, CD or empty card readers).</summary>
    internal static IReadOnlyList<DriveState> ReadDrives()
    {
        var list = new List<DriveState>();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || !drive.IsReady || drive.TotalSize <= 0) continue;
                    string letter = drive.Name.TrimEnd('\\');
                    string label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? letter : $"{drive.VolumeLabel} ({letter})";
                    list.Add(new DriveState(drive.Name, label, drive.TotalSize, drive.AvailableFreeSpace, drive.DriveType == DriveType.Removable));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Drives can't be read: {ex.Message}");
        }
        return list;
    }

    protected override void OnAttached()
    {
        _settings = GetSettings<DiskSettings>();
        if (IsPreview)
        {
            _drives = new[]
            {
                new DriveState("C:\\", "Windows (C:)", 512L << 30, 84L << 30, false),
                new DriveState("D:\\", "Data (D:)", 2048L << 30, 1100L << 30, false),
            };
            Render();
            return;
        }
        _settings.PropertyChanged += OnSettingsChanged;
        Refresh();
        _timer.Start();
    }

    protected override void OnDetached()
    {
        _settings.PropertyChanged -= OnSettingsChanged;
        _timer.Stop();
    }

    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Render();

    protected override void OnVariantChanged()
    {
        ShowLayout(_ringLayout, _barLayout, _allLayout);
        Render();
    }

    private async void Refresh()
    {
        // Reading a slow USB drive must not hold up the dock.
        _drives = await Task.Run(ReadDrives);
        Render();
    }

    private DriveState? Shown => DiskMath.Pick(_drives, d => d.Name, d => d.Used, _settings.Drive);

    internal static string SizeText(long bytes)
    {
        var (value, unit) = DiskMath.Size(bytes);
        return $"{value.ToString(CultureInfo.CurrentCulture)} {unit}";
    }

    private static string Percent(double value) => $"{Math.Round(value).ToString(CultureInfo.CurrentCulture)}%";

    private void Render()
    {
        var shown = Shown;
        string fill = shown is null ? "TextSecondaryBrush" : DiskMath.BrushFor(shown.Used);
        _ring.SetResourceReference(RingGauge.FillProperty, fill);
        _ring.SetResourceReference(RingGauge.TrackProperty, WidgetUi.TrackFor(fill));
        _ring.Value = shown?.Used ?? 0;
        _ring.Maximum = 100;
        _ringValue.Text = shown is null ? "-" : Math.Round(shown.Used).ToString(CultureInfo.CurrentCulture);
        _ringCaption.Text = shown?.Letter ?? L.T("Disk");

        _barLayout.Children.Clear();
        if (shown is not null) _barLayout.Children.Add(DriveBar(shown, 150));
        _allLayout.Children.Clear();
        foreach (var drive in _drives.Take(3)) _allLayout.Children.Add(DriveBar(drive, 190, compact: _drives.Count > 1));

        ToolTip = _drives.Count == 0
            ? L.T("No drives can be read.")
            : string.Join("\n", _drives.Select(d => L.T("{0}: {1} free of {2}", d.Title, SizeText(d.Free), SizeText(d.Total))));
        if (_popup.IsOpen) BuildPanel();
        RefreshCompact();
    }

    /// <summary>A drive's letter, its bar and its free space.</summary>
    private static FrameworkElement DriveBar(DriveState drive, double width, bool compact = false)
    {
        string fill = DiskMath.BrushFor(drive.Used);
        var bar = WidgetUi.Bar(drive.Letter, fill, WidgetUi.TrackFor(fill), width);
        bar.Value.Text = Percent(drive.Used);
        bar.Track.SizeChanged += (_, _) => bar.Fill.Width = bar.Track.ActualWidth * drive.Used / 100;
        if (compact) return bar.Row;
        var free = WidgetUi.Text("CaptionText", L.T("{0} free", SizeText(drive.Free)));
        return new StackPanel { Children = { bar.Row, free } };
    }

    private void BuildPanel()
    {
        _panel.Children.Clear();
        if (_drives.Count == 0)
        {
            _panel.Children.Add(WidgetUi.EmptyState("\uEDA2", L.T("No drives can be read.")));
            return;
        }
        foreach (var drive in _drives)
        {
            var d = drive;
            string fill = DiskMath.BrushFor(drive.Used);
            var title = WidgetUi.Text("TitleText", drive.Title, 12.5);
            var detail = WidgetUi.Text("CaptionText", L.T("{0} free of {1}", SizeText(drive.Free), SizeText(drive.Total)) +
                                                      (drive.Removable ? " · " + L.T("Removable") : ""));
            var track = new Grid { Height = 6, Margin = new Thickness(0, 5, 0, 3) };
            var back = new Border { CornerRadius = new CornerRadius(3) };
            back.SetResourceReference(Border.BackgroundProperty, WidgetUi.TrackFor(fill));
            var front = new Border { CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left };
            front.SetResourceReference(Border.BackgroundProperty, fill);
            track.Children.Add(back);
            track.Children.Add(front);
            track.SizeChanged += (_, _) => front.Width = track.ActualWidth * d.Used / 100;
            var percent = WidgetUi.Text("TitleText", Percent(drive.Used), 12.5);
            percent.HorizontalAlignment = HorizontalAlignment.Right;
            percent.SetResourceReference(TextBlock.ForegroundProperty, fill);
            var head = new Grid { Children = { title, percent } };
            var row = WidgetUi.HoverRow(new StackPanel { Children = { head, track, detail } }, () => WidgetUi.Open(d.Name));
            row.ToolTip = L.T("Open {0}", drive.Letter);
            _panel.Children.Add(row);
        }
        _panel.Children.Add(WidgetUi.Buttons(
            (L.T("Disk Cleanup"), () => WidgetUi.Open("cleanmgr.exe")),
            (L.T("Storage settings"), () => WidgetUi.Open("ms-settings:storagesense"))));
    }

    protected override void UpdateCompact(CompactTile tile)
    {
        var shown = Shown;
        if (shown is null)
        {
            tile.ShowGlyph(Descriptor.Icon, "TextSecondaryBrush");
            tile.Text = null;
            return;
        }
        string fill = DiskMath.BrushFor(shown.Used);
        tile.ShowRing(shown.Used, 100, fill, WidgetUi.TrackFor(fill), shown.Letter.TrimEnd(':'));
        tile.Text = Percent(shown.Used);
    }
}
