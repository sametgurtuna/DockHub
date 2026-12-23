// The readers of 1.x (src/CustomDock/Services/Battery) are compiled into this project as they are, so a device fixed
// or added there works here too. These few names are what they expect around them.

namespace CustomDock.Core
{
    internal static class Log
    {
        public static void Info(string message) => DockHub.Core.Diagnostics.Log.Info(message);

        public static void Warn(string message) => DockHub.Core.Diagnostics.Log.Warn(message);

        public static void Error(Exception e, string message) => DockHub.Core.Diagnostics.Log.Warn($"{message}: {e.Message.Split('\n')[0].Trim()}");

        /// <summary>1.x writes these in debug mode only.</summary>
        public static void Debug(string message)
        {
        }
    }

    internal static class L
    {
        /// <summary>Set by the first scan's caller: the app's language.</summary>
        public static string Code { get; set; } = "en";

        public static string T(string english) => DockHub.Core.Language.Phrases.Get(Code, english);
    }

    internal static class AppPaths
    {
        public static string Root { get; set; } = "";
    }
}

namespace CustomDock.Services
{
    using CustomDock.Core;

    public sealed partial class DeviceBatteryService
    {
        private static readonly Lock Gate = new();
        private static BatteryDeviceCatalog s_catalog = BatteryDeviceCatalog.BuiltIn;
        private static DateTime s_catalogStamp = DateTime.MinValue;

        // The dock's widget scans on a timer of its own: controllers coming and going don't start one here.
        private readonly bool _listening = false;

        private void Refresh()
        {
        }

        private DeviceBatteryService() => WatchGamepads();

        private static DeviceBatteryService? s_awake;

        /// <summary>Wireless receivers and cables (HyperX, Compx, PlayStation, Razer, Logitech, the user's own file) and game controllers. Slow: never on the UI thread.</summary>
        internal static IReadOnlyList<BatteryDeviceInfo> ScanHardware()
        {
            lock (Gate)
            {
                // Windows' list of controllers starts empty until someone listens.
                s_awake ??= new DeviceBatteryService();
                var catalog = Catalog();
                var paths = EnumerateHidPaths();
                var found = new List<BatteryDeviceInfo>();
                found.AddRange(ScanHyperX(paths, catalog));
                found.AddRange(ScanCompxMice(paths, catalog));
                found.AddRange(ScanPlayStation(paths, catalog));
                found.AddRange(ScanRazer(paths, catalog));
                found.AddRange(ScanLogitech(paths, catalog));
                found.AddRange(ScanHidRequests(paths, catalog));
                found.AddRange(ScanGamepads());
                return found;
            }
        }

        /// <summary>1.x's battery-devices.json in DockHub's folder adds devices; read again when it changes.</summary>
        private static BatteryDeviceCatalog Catalog()
        {
            DateTime stamp;
            try { stamp = File.Exists(BatteryDeviceCatalog.UserFile) ? File.GetLastWriteTimeUtc(BatteryDeviceCatalog.UserFile) : DateTime.MinValue; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { stamp = DateTime.MinValue; }
            if (stamp != s_catalogStamp)
            {
                s_catalogStamp = stamp;
                s_catalog = BatteryDeviceCatalog.Load();
            }
            return s_catalog;
        }
    }
}
