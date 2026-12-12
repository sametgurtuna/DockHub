using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Windows.UI.ViewManagement;

namespace CustomDock.Core;

/// <summary>Swaps Dark/Light theme resource dictionaries at runtime and applies the Windows accent color.</summary>
public static class ThemeManager
{
    private static ThemePreference _preference = ThemePreference.Dark;
    private static bool _listening;
    private static UISettings? _uiSettings;

    public static bool IsDark { get; private set; } = true;

    /// <summary>A Windows contrast theme is active; colors come from the system palette.</summary>
    public static bool IsHighContrast { get; private set; }

    private static bool IsLightColor(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255 > 0.5;

    public static event Action? ThemeChanged;

    /// <summary>The Liquid Glass material is on (never with a contrast theme).</summary>
    public static bool IsLiquid { get; private set; }

    public static void Apply(ThemePreference preference)
    {
        _preference = preference;
        if (!_listening)
        {
            _listening = true;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }

        bool dark = preference switch
        {
            ThemePreference.Light => false,
            ThemePreference.System => !SystemUsesLightTheme(),
            ThemePreference.Auto => AutoIsDark(),
            _ => true,
        };
        WatchAuto(preference == ThemePreference.Auto);

        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var existing = dictionaries.FirstOrDefault(d =>
            d.Source is { } s && (s.OriginalString.EndsWith("Dark.xaml") || s.OriginalString.EndsWith("Light.xaml") ||
                                  s.OriginalString.EndsWith("HighContrast.xaml")));

        // A Windows contrast theme overrides the chosen theme: every color comes from the system palette.
        bool highContrast = SystemParameters.HighContrast;
        if (highContrast) dark = !IsLightColor(SystemColors.WindowColor);
        string file = highContrast ? "HighContrast" : dark ? "Dark" : "Light";
        var dictionary = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/DockHub;component/Themes/{file}.xaml"),
        };
        if (!highContrast) ApplyAccent(dictionary, dark);
        IsHighContrast = highContrast;
        IsLiquid = !highContrast && AppServices.Config.LiquidGlass;
        if (IsLiquid)
        {
            // The material's keys replace the theme's (a merged dictionary would rank below the theme's own keys).
            var liquid = new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/DockHub;component/Themes/Liquid{(dark ? "Dark" : "Light")}.xaml"),
            };
            foreach (var key in liquid.Keys) dictionary[key] = liquid[key];
        }

        if (!highContrast) ApplyThemeColors(dictionary);

        if (existing is null)
            dictionaries.Insert(0, dictionary);
        else
            dictionaries[dictionaries.IndexOf(existing)] = dictionary;

        IsDark = dark;
        ThemeChanged?.Invoke();
    }

    // ------------------------------------------------------------------ Automatic theme

    private static bool _watchingAuto;

    private static bool AutoIsDark()
    {
        var config = AppServices.Config;
        var sun = config.AutoThemeByHours ? null : Services.WeatherHub.Instance.Latest?.Sun;
        var now = DateTime.UtcNow;
        return AutoTheme.IsDark(now, TimeZoneInfo.Local.GetUtcOffset(now), sun,
            config.AutoThemeLightAt ?? AutoTheme.DefaultLightAt, config.AutoThemeDarkAt ?? AutoTheme.DefaultDarkAt);
    }

    /// <summary>The automatic theme looks again every minute and when new weather (sunrise, sunset) comes in.</summary>
    private static void WatchAuto(bool on)
    {
        if (on == _watchingAuto) return;
        _watchingAuto = on;
        if (on)
        {
            AppServices.Clock.MinuteTick += OnAutoTick;
            Services.WeatherHub.Instance.DataUpdated += RecheckAuto;
        }
        else
        {
            AppServices.Clock.MinuteTick -= OnAutoTick;
            Services.WeatherHub.Instance.DataUpdated -= RecheckAuto;
        }
    }

    private static void OnAutoTick(object? sender, DateTime now) => RecheckAuto();

    /// <summary>Applies the theme again if the automatic one should change now (or its times were changed).</summary>
    public static void RecheckAuto()
    {
        if (_preference != ThemePreference.Auto) return;
        if (AutoIsDark() != IsDark) Apply(_preference);
    }

    /// <summary>Applies the Windows accent color (lighter tint in dark theme, darker tint in light theme).</summary>
    private static void ApplyAccent(ResourceDictionary dictionary, bool dark)
    {
        try
        {
            _uiSettings ??= new UISettings();
            var c = _uiSettings.GetColorValue(dark ? UIColorType.AccentLight2 : UIColorType.AccentDark1);
            var accent = Color.FromArgb(255, c.R, c.G, c.B);
            dictionary["AccentBrush"] = Frozen(accent);
            dictionary["SelectionBrush"] = Frozen(Color.FromArgb(0x33, c.R, c.G, c.B));
            dictionary["ActiveIndicatorBrush"] = Frozen(accent);
            // Black text on light accent, white text on dark accent
            double luminance = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255;
            dictionary["OnAccentBrush"] = Frozen(luminance > 0.55 ? Colors.Black : Colors.White);
        }
        catch
        {
            dictionary["ActiveIndicatorBrush"] = dictionary["AccentBrush"];
        }
    }

    /// <summary>A store theme's own tint and accent replace the theme's and the Windows accent color.</summary>
    private static void ApplyThemeColors(ResourceDictionary dictionary)
    {
        var config = AppServices.Config;
        if (ThemeColors.Parse(config.ThemeTint) is { } t)
        {
            var tint = Color.FromArgb(255, t.R, t.G, t.B);
            dictionary["DockTintBrush"] = Frozen(tint);
            dictionary["DockSolidBrush"] = Frozen(Mix(tint, IsLightColor(tint) ? Colors.White : Colors.Black, 0.06));
        }
        if (ThemeColors.Parse(config.ThemeAccent) is { } a)
        {
            var accent = Color.FromArgb(255, a.R, a.G, a.B);
            dictionary["AccentBrush"] = Frozen(accent);
            dictionary["SelectionBrush"] = Frozen(Color.FromArgb(0x33, a.R, a.G, a.B));
            dictionary["ActiveIndicatorBrush"] = Frozen(accent);
            dictionary["OnAccentBrush"] = Frozen(IsLightColor(accent) ? Colors.Black : Colors.White);
        }
    }

    private static Color Mix(Color a, Color b, double amount) => Color.FromArgb(255,
        (byte)(a.R + (b.R - a.R) * amount), (byte)(a.G + (b.G - a.G) * amount), (byte)(a.B + (b.B - a.B) * amount));

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public static bool SystemUsesLightTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int value && value != 0;
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle or UserPreferenceCategory.Accessibility))
            return;
        Application.Current?.Dispatcher.BeginInvoke(() => Apply(_preference));
    }
}
