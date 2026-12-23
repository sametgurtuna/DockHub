using System.Runtime.InteropServices;
using DockHub.Core.Diagnostics;
using static DockHub.Platform.Win32;

namespace DockHub.Platform;

/// <summary>
/// Where the icons on the desktop are, in screen pixels, asked from the desktop's own folder view (the shell's
/// documented way; no reading of Explorer's memory). Empty when the icons are hidden or Explorer isn't the shell.
/// Cached for a few seconds: placing widgets asks often, icons move rarely.
/// </summary>
public static class DesktopIcons
{
    private static List<RECT> s_cached = new();
    private static DateTime s_cachedAt;

    public static IReadOnlyList<RECT> Rects()
    {
        if (DateTime.UtcNow - s_cachedAt < TimeSpan.FromSeconds(5)) return s_cached;
        s_cachedAt = DateTime.UtcNow;
        try
        {
            s_cached = Read();
        }
        catch (Exception ex)
        {
            Log.Warn($"Desktop icons couldn't be read: {ex.Message}");
            s_cached = new();
        }
        return s_cached;
    }

    private const int SWC_DESKTOP = 8;
    private const int SWFO_NEEDDISPATCH = 1;
    private const uint SVGIO_ALLVIEW = 2;
    private static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly Guid ShellWindowsClsid = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");

    private static List<RECT> Read()
    {
        var rects = new List<RECT>();
        var type = Type.GetTypeFromCLSID(ShellWindowsClsid);
        if (type is null || Activator.CreateInstance(type) is not IShellWindows windows) return rects;
        object? dispatch = null, browserObject = null, viewObject = null;
        try
        {
            object loc = 0x0;
            object? root = null;
            dispatch = windows.FindWindowSW(ref loc, ref root!, SWC_DESKTOP, out _, SWFO_NEEDDISPATCH);
            if (dispatch is not IServiceProvider provider) return rects;
            var browserGuid = typeof(IShellBrowser).GUID;
            var service = SID_STopLevelBrowser;
            if (provider.QueryService(ref service, ref browserGuid, out browserObject) != 0 || browserObject is not IShellBrowser browser) return rects;
            if (browser.QueryActiveShellView(out viewObject) != 0 || viewObject is not IFolderView view) return rects;

            // The icons sit in the list view inside the view's window; their positions are in its client area.
            if (((IShellViewWindow)viewObject).GetWindow(out var defView) != 0) return rects;
            var list = FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
            if (list == IntPtr.Zero || !IsWindowVisible(list)) return rects;
            var origin = new POINT();
            ClientToScreen(list, ref origin);
            if (view.GetSpacing(out var spacing) != 0) return rects;
            if (view.ItemCount(SVGIO_ALLVIEW, out int count) != 0) return rects;
            for (int i = 0; i < count && i < 2000; i++)
            {
                if (view.Item(i, out var pidl) != 0 || pidl == IntPtr.Zero) continue;
                try
                {
                    if (view.GetItemPosition(pidl, out var at) != 0) continue;
                    int x = origin.X + at.X, y = origin.Y + at.Y;
                    rects.Add(new RECT { Left = x, Top = y, Right = x + spacing.X, Bottom = y + spacing.Y });
                }
                finally
                {
                    Marshal.FreeCoTaskMem(pidl);
                }
            }
        }
        finally
        {
            foreach (var o in new[] { viewObject, browserObject, dispatch, windows })
                if (o is not null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o);
        }
        return rects;
    }

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IShellWindows
    {
        int Count { get; }
        [return: MarshalAs(UnmanagedType.IDispatch)] object Item(object index);
        [return: MarshalAs(UnmanagedType.IUnknown)] object _NewEnum();
        void Register([MarshalAs(UnmanagedType.IDispatch)] object pid, int hwnd, int swClass, out int cookie);
        void RegisterPending(int threadId, ref object loc, ref object locRoot, int swClass, out int cookie);
        void Revoke(int cookie);
        void OnNavigate(int cookie, ref object loc);
        void OnActivated(int cookie, bool active);
        [return: MarshalAs(UnmanagedType.IDispatch)] object FindWindowSW(ref object loc, ref object locRoot, int swClass, out int hwnd, int options);
        void OnCreated(int cookie, [MarshalAs(UnmanagedType.IUnknown)] object punk);
        bool ProcessAttachDetach(bool attach);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [PreserveSig] int QueryService(ref Guid service, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? result);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        [PreserveSig] int GetWindow(out IntPtr hwnd);
        [PreserveSig] int ContextSensitiveHelp(bool enter);
        [PreserveSig] int InsertMenusSB(IntPtr menu, IntPtr widths);
        [PreserveSig] int SetMenuSB(IntPtr menu, IntPtr shared, IntPtr active);
        [PreserveSig] int RemoveMenusSB(IntPtr menu);
        [PreserveSig] int SetStatusTextSB(IntPtr text);
        [PreserveSig] int EnableModelessSB(bool enable);
        [PreserveSig] int TranslateAcceleratorSB(IntPtr msg, ushort id);
        [PreserveSig] int BrowseObject(IntPtr pidl, uint flags);
        [PreserveSig] int GetViewStateStream(uint mode, out IntPtr stream);
        [PreserveSig] int GetControlWindow(uint id, out IntPtr hwnd);
        [PreserveSig] int SendControlMsg(uint id, uint msg, IntPtr wParam, IntPtr lParam, out IntPtr result);
        [PreserveSig] int QueryActiveShellView([MarshalAs(UnmanagedType.Interface)] out object? view);
    }

    /// <summary>The first methods of IShellView (IOleWindow): the view's window.</summary>
    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellViewWindow
    {
        [PreserveSig] int GetWindow(out IntPtr hwnd);
    }

    [ComImport, Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderView
    {
        [PreserveSig] int GetCurrentViewMode(out uint mode);
        [PreserveSig] int SetCurrentViewMode(uint mode);
        [PreserveSig] int GetFolder(ref Guid riid, out IntPtr folder);
        [PreserveSig] int Item(int index, out IntPtr pidl);
        [PreserveSig] int ItemCount(uint flags, out int count);
        [PreserveSig] int Items(uint flags, ref Guid riid, out IntPtr items);
        [PreserveSig] int GetSelectionMarkedItem(out int item);
        [PreserveSig] int GetFocusedItem(out int item);
        [PreserveSig] int GetItemPosition(IntPtr pidl, out POINT point);
        [PreserveSig] int GetSpacing(out POINT spacing);
    }
}
