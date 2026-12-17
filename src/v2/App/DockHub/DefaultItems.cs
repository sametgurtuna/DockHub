using DockHub.Core.Settings;

namespace DockHub;

/// <summary>What a new install's dock starts with: everyday apps that come with Windows 11, then the clock and the system monitor.</summary>
internal static class DefaultItems
{
    public static IEnumerable<DockItemNode> Create()
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        yield return DockItemNode.App(Path.Combine(windows, "explorer.exe"), "File Explorer");
        yield return DockItemNode.App(@"shell:AppsFolder\MSEdge", "Microsoft Edge");
        yield return DockItemNode.App(@"shell:AppsFolder\windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel", "Settings");
        yield return DockItemNode.App(@"shell:AppsFolder\Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", "Terminal");
        yield return DockItemNode.App(Path.Combine(system, "notepad.exe"), "Notepad");
        yield return DockItemNode.App(Path.Combine(system, "taskmgr.exe"), "Task Manager");
        yield return DockItemNode.Separator();
        yield return DockItemNode.NewWidget("clock", "digital");
        yield return DockItemNode.NewWidget("system", "rings");
    }
}
