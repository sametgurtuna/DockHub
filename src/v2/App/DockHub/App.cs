using DockHub.Core.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.XamlTypeInfo;

namespace DockHub;

internal sealed class App : Application, IXamlMetadataProvider
{
    private bool? _controlResources;

    // A XAML app gets this from its generated code. Without it the control styles (themeresources.xaml) can't
    // name the types of WinUI's control library, the parse stops halfway and later keys are missing.
    private XamlControlsXamlMetaDataProvider? _controls;
    private XamlControlsXamlMetaDataProvider Controls => _controls ??= new XamlControlsXamlMetaDataProvider();

    public IXamlType GetXamlType(Type type) => Controls.GetXamlType(type);

    public IXamlType GetXamlType(string fullName) => Controls.GetXamlType(fullName);

    public XmlnsDefinition[] GetXmlnsDefinitions() => Controls.GetXmlnsDefinitions();

    public App()
    {
        UnhandledException += (_, e) =>
        {
            // A UI error never takes the dock (and with it the taskbar) down: it is logged and the dock goes on.
            Log.Error("UI error", e.Exception);
            e.Handled = true;
        };
    }

    public static new App Current => (App)Application.Current;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Log.Info($"launched {Program.SinceProcessStart.TotalMilliseconds:0} ms after the process started (Main +{Program.SinceMain.ElapsedMilliseconds} ms)");
        AppHost.Start();
    }

    /// <summary>
    /// The WinUI control styles (menus need them) load on first use, not at startup: the dock draws with plain
    /// elements and its own colors, so the first frame doesn't wait for them.
    /// </summary>
    public bool EnsureControlResources()
    {
        if (_controlResources is { } loaded) return loaded;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            Resources.MergedDictionaries.Add(new XamlControlsResources());
            _controlResources = true;
            Log.Info($"control styles loaded in {clock.ElapsedMilliseconds} ms");
        }
        catch (Exception e)
        {
            // The styles come from the app's resource index (DockHub.pri). Without them menus draw with WinUI's
            // built-in look, if at all: logged once, and the dock goes on.
            _controlResources = false;
            Log.Error("control styles", e);
        }
        return _controlResources.Value;
    }
}
