using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using CustomDock.Core;
using CustomDock.Dock;
using Microsoft.Win32;

namespace CustomDock.Widgets;

/// <summary>
/// How long the PC has been on, when it last started, whether Windows waits for a restart and how many updates are
/// waiting. Updates are counted in the background every six hours with the Windows Update agent (no rights needed).
/// </summary>
public sealed class UptimeWidget : WidgetBase
{
    public const string Icon = "M12,3 A9,9 0 1 1 3.5,9 M3,4 V9 H8 M12,7 V12 L15.5,14";

    private static readonly TimeSpan UpdatesInterval = TimeSpan.FromHours(6);
    private static int? s_pendingUpdates;
    private static DateTime s_updatesCheckedAt;
    private static bool s_checkingUpdates;

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly StackPanel _textLayout;
    private readonly TextBlock _textValue;
    private readonly StackPanel _detailsLayout;
    private readonly TextBlock _detailsValue;
    private readonly TextBlock _detailsCaption;
    private readonly Popup _popup;
    private readonly StackPanel _panel;
    private bool _restartPending;

    public UptimeWidget()
    {
        Background = System.Windows.Media.Brushes.Transparent;
        _textValue = WidgetUi.Text("TitleText", "-", 15);
        _textLayout = new StackPanel { Name = "Layout_text", VerticalAlignment = VerticalAlignment.Center, Children = { WidgetUi.Text("CaptionText", L.T("Uptime")), _textValue } };
        _detailsValue = WidgetUi.Text("TitleText", "-", 14);
        _detailsCaption = WidgetUi.Text("CaptionText");
        _detailsLayout = new StackPanel
        {
            Name = "Layout_details",
            VerticalAlignment = VerticalAlignment.Center,
            Children = { WidgetUi.Text("CaptionText", L.T("On for")), _detailsValue, _detailsCaption },
        };
        (_popup, _, _panel) = WidgetUi.Flyout(FlyoutSize.Narrow, L.T("Uptime"), null);
        Content = new Grid { Background = System.Windows.Media.Brushes.Transparent, Children = { _textLayout, _detailsLayout, _popup } };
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

    private static TimeSpan Uptime => TimeSpan.FromMilliseconds(Environment.TickCount64);

    protected override void OnAttached()
    {
        Refresh();
        if (IsPreview) return;
        _timer.Start();
    }

    protected override void OnDetached() => _timer.Stop();

    protected override void OnVariantChanged()
    {
        ShowLayout(_textLayout, _detailsLayout);
        Render();
    }

    private void Refresh()
    {
        _restartPending = !IsPreview && RestartPending();
        if (!IsPreview && !s_checkingUpdates && DateTime.Now - s_updatesCheckedAt > UpdatesInterval) _ = CountUpdatesAsync();
        Render();
    }

    /// <summary>The keys Windows Update and servicing leave while they wait for a restart (readable by any user).</summary>
    private static bool RestartPending()
    {
        try
        {
            using var update = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
            using var servicing = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
            return update is not null || servicing is not null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private async Task CountUpdatesAsync()
    {
        s_checkingUpdates = true;
        try
        {
            s_pendingUpdates = await Task.Run(CountUpdates);
            s_updatesCheckedAt = DateTime.Now;
        }
        finally
        {
            s_checkingUpdates = false;
        }
        Render();
    }

    /// <summary>Updates that are offered and not installed, from the Windows Update agent's cache; null when it can't say.</summary>
    private static int? CountUpdates()
    {
        try
        {
            var type = Type.GetTypeFromProgID("Microsoft.Update.Session");
            if (type is null) return null;
            dynamic session = Activator.CreateInstance(type)!;
            dynamic searcher = session.CreateUpdateSearcher();
            searcher.Online = false;
            dynamic result = searcher.Search("IsInstalled=0 and IsHidden=0 and Type='Software'");
            return (int)result.Updates.Count;
        }
        catch (Exception ex)
        {
            Log.Debug($"Windows Update can't be asked: {ex.Message}");
            return null;
        }
    }

    internal static string Duration(TimeSpan span)
    {
        var (days, hours, minutes) = UptimeMath.Parts(span);
        if (days > 0) return L.T("{0} d {1} h", days, hours);
        if (hours > 0) return L.T("{0} h {1} min", hours, minutes);
        return L.T("{0} min", minutes);
    }

    private string Brush => _restartPending || UptimeMath.Long(Uptime) ? "AccentOrangeBrush" : "TextPrimaryBrush";

    private void Render()
    {
        var uptime = IsPreview ? new TimeSpan(2, 5, 41, 0) : Uptime;
        string text = Duration(uptime);
        _textValue.Text = text;
        _detailsValue.Text = text;
        _textValue.SetResourceReference(TextBlock.ForegroundProperty, Brush);
        _detailsValue.SetResourceReference(TextBlock.ForegroundProperty, Brush);
        _detailsCaption.Text = _restartPending
            ? L.T("Restart to finish updates")
            : L.T("Since {0}", (DateTime.Now - uptime).ToString("g", CultureInfo.CurrentCulture));

        var lines = new List<string> { L.T("On for {0}, since {1}", text, (DateTime.Now - uptime).ToString("g", CultureInfo.CurrentCulture)) };
        if (_restartPending) lines.Add(L.T("Windows waits for a restart to finish updates."));
        if (s_pendingUpdates is > 0) lines.Add(L.T("{0} updates waiting", s_pendingUpdates));
        ToolTip = string.Join("\n", lines);
        if (_popup.IsOpen) BuildPanel();
        RefreshCompact();
    }

    private void BuildPanel()
    {
        _panel.Children.Clear();
        var uptime = Uptime;
        _panel.Children.Add(WidgetUi.InfoRow(L.T("On for"), Duration(uptime), Brush));
        _panel.Children.Add(WidgetUi.InfoRow(L.T("Started"), (DateTime.Now - uptime).ToString("g", CultureInfo.CurrentCulture)));
        _panel.Children.Add(WidgetUi.InfoRow(L.T("Restart needed"), _restartPending ? L.T("Yes") : L.T("No"), _restartPending ? "AccentOrangeBrush" : "TextPrimaryBrush"));
        _panel.Children.Add(WidgetUi.InfoRow(L.T("Updates waiting"),
            s_checkingUpdates ? L.T("Checking…") : s_pendingUpdates is { } count ? count.ToString(CultureInfo.CurrentCulture) : L.T("Unknown"),
            s_pendingUpdates is > 0 ? "AccentOrangeBrush" : "TextPrimaryBrush"));
        if (UptimeMath.Long(uptime) && !_restartPending)
            _panel.Children.Add(WidgetUi.Note(L.T("A restart now and then clears memory leaks and finishes updates.")));
        _panel.Children.Add(WidgetUi.Buttons(
            (L.T("Windows Update"), () => WidgetUi.Open("ms-settings:windowsupdate")),
            (L.T("Restart…"), AskRestart)));
    }

    private void AskRestart()
    {
        ClosePopup(_popup);
        if (ConfirmDialog.Show(L.T("Restart the PC now?"), L.T("Save your work first: Windows closes the open apps."), "", null,
                new DialogButton("cancel", L.T("Cancel"), IsCancel: true),
                new DialogButton("restart", L.T("Restart"), DialogButtonKind.Danger)) == "restart")
            WidgetUi.Open("shutdown.exe", "/r /t 0");
    }

    protected override void UpdateCompact(CompactTile tile)
    {
        tile.ShowGlyph(Descriptor.Icon, _restartPending || UptimeMath.Long(Uptime) ? "AccentOrangeBrush" : "TextPrimaryBrush");
        var (days, hours, _) = UptimeMath.Parts(Uptime);
        tile.Text = days > 0 ? L.T("{0}d", days) : L.T("{0}h", hours);
    }
}
