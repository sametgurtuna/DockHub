using System.Globalization;
using DockHub.Core.Settings;

namespace DockHub;

/// <summary>
/// The words DockHub shows, in English and Turkish for now (German and Spanish follow with the settings window, as
/// in 1.x). The language setting is shared with 1.x; System follows Windows.
/// </summary>
internal static class Strings
{
    private static bool _turkish;

    public static void Apply(UiLanguage language) => _turkish = language switch
    {
        UiLanguage.Turkish => true,
        UiLanguage.System => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "tr",
        _ => false,
    };

    private static string T(string english, string turkish) => _turkish ? turkish : english;

    public static string Glass => T("Glass", "Cam");
    public static string GlassShaped => T("Shaped glass", "Şekilli cam");
    public static string GlassAcrylic => T("Acrylic", "Akrilik");
    public static string GlassAccent => T("Blur like 1.x", "1.x gibi bulanık");
    public static string GlassColor => T("Color only", "Yalnız renk");
    public static string Size => T("Size", "Boyut");
    public static string Small => T("Small", "Küçük");
    public static string Medium => T("Medium", "Orta");
    public static string Large => T("Large", "Büyük");
    public static string Edge => T("Position", "Konum");
    public static string Display => T("Display", "Ekran");
    public static string StartWithWindows => T("Start with Windows", "Windows ile başlat");
    public static string DisplayNumber(int number, bool main) => main ? T($"Display {number} (main)", $"Ekran {number} (ana)") : T($"Display {number}", $"Ekran {number}");
    public static string Bottom => T("Bottom", "Alt");
    public static string Top => T("Top", "Üst");
    public static string Left => T("Left", "Sol");
    public static string Right => T("Right", "Sağ");
    public static string Theme => T("Theme", "Tema");
    public static string Dark => T("Dark", "Koyu");
    public static string Light => T("Light", "Açık");
    public static string FollowWindows => T("Follow Windows", "Windows'a uy");
    public static string Layout => T("Style", "Biçim");
    public static string Floating => T("Floating", "Yüzen");
    public static string Attached => T("Attached to the edge", "Kenara yapışık");
    public static string FullWidth => T("Full width", "Tam genişlik");
    public static string AddWidget => T("Add widget", "Bileşen ekle");
    public static string RemoveFromDock => T("Remove from dock", "Dock'tan kaldır");
    public static string PinToDock => T("Pin to dock", "Dock'a sabitle");
    public static string CloseWindow => T("Close window", "Pencereyi kapat");
    public static string CloseWindows(int count) => T($"Close {count} windows", $"{count} pencereyi kapat");
    public static string ShowRunningApps => T("Show running apps", "Çalışan uygulamaları göster");
    public static string Variant => T("Look", "Görünüm");
    public static string ReplaceTaskbar => T("Hide the Windows taskbar", "Windows görev çubuğunu gizle");
    public static string SettingsFolder => T("Open settings folder", "Ayar klasörünü aç");
    public static string CopyReport => T("Copy report", "Raporu kopyala");
    public static string ExitDockHub => T("Exit DockHub", "DockHub'dan çık");
    public static string Start => T("Start", "Başlat");

    public static string Widget(string type) => type switch
    {
        "clock" => T("Clock", "Saat"),
        "system" => T("System monitor", "Sistem izleyici"),
        _ => type,
    };

    public static string WidgetVariant(string variant) => variant switch
    {
        "digital" => T("Digital", "Dijital"),
        "analog" => T("Analog", "Analog"),
        "calendar" => T("Calendar", "Takvim"),
        "numbers" => T("Numbers", "Sayılar"),
        "rings" => T("Rings", "Halkalar"),
        "bars" => T("Bars", "Çubuklar"),
        _ => variant,
    };
}
