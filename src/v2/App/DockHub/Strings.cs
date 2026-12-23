using System.Globalization;
using DockHub.Core.Settings;

namespace DockHub;

/// <summary>
/// The words DockHub shows, in English and Turkish for now (German and Spanish follow with the settings window, as
/// in 1.x). The language setting is shared with 1.x; System follows Windows.
/// </summary>
internal static partial class Strings
{
    private static bool _turkish;

    /// <summary>"en", "tr", "de" or "es".</summary>
    public static string Code { get; private set; } = "en";

    public static void Apply(UiLanguage language)
    {
        Code = language switch
        {
            UiLanguage.English => "en",
            UiLanguage.Turkish => "tr",
            UiLanguage.German => "de",
            UiLanguage.Spanish => "es",
            _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName is "tr" or "de" or "es" ? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName : "en",
        };
        DockHub.Core.Language.Phrases.Current = Code;
        _turkish = Code == "tr";
    }

    /// <summary>A text by its English words, from the translation tables (1.x's and 2.0's).</summary>
    public static string L(string english) => DockHub.Core.Language.Phrases.Get(Code, english);

    public static string L(string english, params object?[] values) => string.Format(CultureInfo.CurrentCulture, L(english), values);

    private static string T(string english, string turkish) => _turkish ? turkish : L(english);

    public static bool IsTurkish => _turkish;

    static Strings() => DockHub.Core.Assistant.AssistantText.Translate = AssistantSentence;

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
    public static string AccentColor => T("Accent color", "Vurgu rengi");
    public static string AccentHint => T("For the open app's mark, buttons and highlights. The first follows Windows.", "Açık uygulama işareti, düğmeler ve vurgular için. İlki Windows'un rengini izler.");
    public static string AccentWindows => T("Windows' accent color", "Windows'un vurgu rengi");
    public static string AccentName(string name) => name switch
    {
        "blue" => T("Blue", "Mavi"),
        "purple" => T("Purple", "Mor"),
        "pink" => T("Pink", "Pembe"),
        "red" => T("Red", "Kırmızı"),
        "orange" => T("Orange", "Turuncu"),
        "yellow" => T("Yellow", "Sarı"),
        "green" => T("Green", "Yeşil"),
        "teal" => T("Teal", "Turkuaz"),
        "graphite" => T("Graphite", "Grafit"),
        _ => name,
    };
    public static string Layout => T("Style", "Biçim");
    public static string Floating => T("Floating", "Yüzen");
    public static string Attached => T("Attached to the edge", "Kenara yapışık");
    public static string FullWidth => T("Full width", "Tam genişlik");
    public static string AddWidget => T("Add widget", "Bileşen ekle");
    public static string RemoveFromDock => T("Remove from dock", "Dock'tan kaldır");
    public static string PinToDock => T("Pin to dock", "Dock'a sabitle");
    public static string CloseWindow => T("Close window", "Pencereyi kapat");
    public static string CloseWindows(int count) => T($"Close {count} windows", $"{count} pencereyi kapat");
    public static string Minimized => T("Minimized", "Simge durumunda");
    public static string PreviewPeek => T("Peek at windows", "Pencerelere göz at");
    public static string WinNumbers => T("Win+1 to Win+9 open dock apps", "Win+1 ile Win+9 dock uygulamalarını açar");
    public static string WinNumbersHint => T("While DockHub has the taskbar's place. Shift opens a new window.", "DockHub görev çubuğunun yerindeyken. Shift ile yeni pencere açılır.");
    public static string ShortcutOff => T("Off", "Kapalı");
    public static string PageKeyboard => T("Keyboard", "Klavye");
    public static string ShortcutHint => T("Click, then press the keys. Backspace turns it off.", "Tıklayıp tuşlara basın. Geri silme tuşu kapatır.");
    public static string ShortcutPress => T("Press the keys...", "Tuşlara basın...");
    public static string ShortcutNeedsModifier => T("Add Ctrl, Alt or Win", "Ctrl, Alt ya da Win ekleyin");
    public static string ShortcutDefault => T("Default", "Varsayılan");
    public static string Notch => T("Notch", "Çentik");
    public static string MediaNotch => T("Media notch", "Medya çentiği");
    public static string MediaNotchHint => T("A pill at the top of the screen shows what is playing; rest the pointer on it for the title, click it for the controls.",
        "Ekranın üstündeki bir kapsül çalanı gösterir; imleci üstüne getirince adı, tıklayınca kontroller açılır.");
    public static string NotchSize => T("Notch size", "Çentik boyutu");
    public static string NotchColors => T("Notch colors", "Çentik renkleri");
    public static string NotchColorsHint => T("From the cover tints the notch with the colors of the album cover.", "Kapaktan seçeneği çentiği albüm kapağının renkleriyle boyar.");
    public static string FromTheCover => T("From the cover", "Kapaktan");
    public static string Black => T("Black", "Siyah");
    public static string LikeTheTheme => T("Theme", "Tema");
    public static string NotchDisplay => T("Notch display", "Çentik ekranı");
    public static string Playing => T("Playing", "Çalıyor");
    public static string ShowLyrics => T("Show lyrics", "Şarkı sözlerini göster");
    public static string ShowLyricsHint => T("Looked up on LRCLIB (lrclib.net) when the notch opens on a song.",
        "Çentik bir şarkıda açılınca LRCLIB'de (lrclib.net) aranır.");
    public static string NotchNotices => T("Device and battery notices", "Cihaz ve pil bildirimleri");
    public static string NotchNoticesHint => T("USB and Bluetooth devices, audio outputs, the charger, a low battery and battery saver show in the notch for a moment.",
        "USB ve Bluetooth cihazlar, ses çıkışları, şarj aleti, azalan pil ve pil tasarrufu çentikte bir an görünür.");
    public static string NotchDesktopOnly => T("Music only on the desktop", "Müzik yalnızca masaüstünde");
    public static string NotchDesktopOnlyHint => T("The notch shows what plays only while no app is in front; notices still come.",
        "Çentik çalanı yalnızca önde bir uygulama yokken gösterir; bildirimler yine gelir.");
    public static string Volume => T("Volume", "Ses");
    public static string SideIndicator => T("Volume and brightness indicator", "Ses ve parlaklık göstergesi");
    public static string SideIndicatorHint => T("A pill in the notch's style grows out of the right edge of the screen when the volume, the brightness or the microphone's mute changes. Point at the middle of that edge to open it yourself. Scroll or drag on it to adjust, and its button opens the volume of every app and the audio output.",
        "Ses, parlaklık veya mikrofonun sessiz durumu değiştiğinde ekranın sağ kenarından çentik tarzında bir hap büyüyerek çıkar. Kendin açmak için o kenarın ortasına gel. Üzerinde tekerleği çevirerek veya sürükleyerek ayarla; düğmesi her uygulamanın sesini ve ses çıkışını açar.");
    public static string HideWindowsVolume => T("Hide the Windows volume indicator", "Windows ses göstergesini gizle");
    public static string HideWindowsVolumeHint => T("Windows' own indicator stays away while DockHub's shows the change. It comes back when this is off or DockHub closes. Some newer Windows 11 versions do not allow hiding it.",
        "DockHub'ın göstergesi değişikliği gösterirken Windows'un kendi göstergesi çıkmaz. Bu kapatıldığında veya DockHub kapandığında geri gelir. Bazı yeni Windows 11 sürümleri gizlenmesine izin vermez.");
    public static string VolumeMixer => T("Volume mixer", "Ses karıştırıcı");
    public static string NoAppsPlaying => T("No apps currently playing audio", "Şu anda ses çalan uygulama yok");
    public static string SystemSounds => T("System sounds", "Sistem sesleri");
    public static string Microphone => T("Microphone", "Mikrofon");
    public static string Brightness => T("Brightness", "Parlaklık");

    /// <summary>A percent as each language writes it: "40%", "%40".</summary>
    public static string Percent(int value) => T($"{value}%", $"%{value}");
    public static string Connected => T("Connected", "Bağlandı");
    public static string Disconnected => T("Disconnected", "Bağlantı kesildi");
    public static string OutputDevice => T("Output device", "Çıkış cihazı");
    public static string Charging => T("Charging", "Şarj oluyor");
    public static string OnBattery => T("On battery", "Pilde");
    public static string BatteryLow => T("Battery low", "Pil azaldı");
    public static string BatterySaverOn => T("Battery saver on", "Pil tasarrufu açık");
    public static string BatterySaverOff => T("Battery saver off", "Pil tasarrufu kapalı");
    public static string UsbDevice => T("USB device", "USB cihazı");
    public static string BluetoothDevice => T("Bluetooth device", "Bluetooth cihazı");

    /// <summary>"about 2 h 5 min left", as 1.x said it.</summary>
    public static string TimeLeft(TimeSpan time)
    {
        string span = time.TotalHours >= 1
            ? T($"{(int)time.TotalHours} h {time.Minutes} min", $"{(int)time.TotalHours} sa {time.Minutes} dk")
            : T($"{Math.Max(1, time.Minutes)} min", $"{Math.Max(1, time.Minutes)} dk");
        return T($"about {span} left", $"yaklaşık {span} kaldı");
    }
    public static string SameAsTheDock => T("Same as the dock", "Dock ile aynı");
    public static string Dragging => T("Dragging", "Sürükleme");
    public static string DragZones => T("Zones while dragging", "Sürüklerken bölgeler");
    public static string DragZonesHint => T("Hold Shift while you drag a window: the zones of that display appear, and the window takes the one you drop it on.",
        "Bir pencereyi sürüklerken Shift'e basılı tut: o ekranın bölgeleri belirir, pencere bıraktığın bölgeye oturur.");
    public static string ZonesOn(string display) => T($"Zones on {display}", $"{display} bölgeleri");
    public static string Pixels(int width, int height) => T($"{width} × {height} pixels", $"{width} × {height} piksel");
    public static string TwoHalves => T("Two halves", "İki yarım");
    public static string ThreeColumns => T("Three columns", "Üç sütun");
    public static string FourCorners => T("Four corners", "Dört köşe");
    public static string WideCenter => T("Wide center (1/4, 1/2, 1/4)", "Geniş orta (1/4, 1/2, 1/4)");
    public static string ShortcutName(string action) => action switch
    {
        "toggle-dock" => T("Show the dock", "Dock'u göster"),
        "focus-dock" => T("Move focus to the dock", "Odağı dock'a taşı"),
        "open-settings" => T("Open DockHub settings", "DockHub ayarlarını aç"),
        "toggle-auto-hide" => T("Turn auto-hide on or off", "Otomatik gizlemeyi aç ya da kapat"),
        "control-center" => T("Open the control center", "Kontrol merkezini aç"),
        "open-launcher" => T("Open the Start menu to search", "Aramak için Başlat menüsünü aç"),
        "desktop-widgets" => T("Show the desktop widgets", "Masaüstü widget'larını göster"),
        "stage-manager" => L("Turn the stage manager on or off"),
        "focus-mode" => L("Turn focus mode on or off"),
        "voice" => T("Speak a command", "Sesli komut ver"),
        "snap-left" => T("Window to the left", "Pencere sola"),
        "snap-right" => T("Window to the right", "Pencere sağa"),
        "snap-maximize" => T("Maximize the window", "Pencereyi ekranı kaplat"),
        "snap-center" => T("Center the window", "Pencereyi ortala"),
        "snap-top-left" => T("Window to the top left corner", "Pencere sol üst köşeye"),
        "snap-top-right" => T("Window to the top right corner", "Pencere sağ üst köşeye"),
        "snap-bottom-left" => T("Window to the bottom left corner", "Pencere sol alt köşeye"),
        "snap-bottom-right" => T("Window to the bottom right corner", "Pencere sağ alt köşeye"),
        "snap-toggle-maximize" => T("Maximize or restore the window", "Pencereyi kaplat ya da geri al"),
        "snap-next-display" => T("Window to the next display", "Pencere sonraki ekrana"),
        "snap-previous-display" => T("Window to the previous display", "Pencere önceki ekrana"),
        _ => action,
    };
    public static string PreviewPeekHint => T("Resting on a window preview shows that window alone.", "Bir pencere önizlemesinin üstünde durunca yalnız o pencere görünür.");
    public static string ShowRunningApps => T("Show running apps", "Çalışan uygulamaları göster");
    public static string Variant => T("Look", "Görünüm");
    public static string ReplaceTaskbar => T("Hide the Windows taskbar", "Windows görev çubuğunu gizle");
    public static string SettingsFolder => T("Open settings folder", "Ayar klasörünü aç");
    public static string CopyReport => T("Copy report", "Raporu kopyala");
    public static string ExitDockHub => T("Exit DockHub", "DockHub'dan çık");
    public static string Start => T("Start", "Başlat");

    // Settings window
    public static string Settings => T("Settings", "Ayarlar");
    public static string SettingsMenu => T("Settings...", "Ayarlar...");
    public static string PageDock => T("Dock", "Dock");
    public static string PageLook => T("Look", "Görünüm");
    public static string PageBehavior => T("Behavior", "Davranış");
    public static string PageItems => T("Items", "Öğeler");
    public static string AddApp => T("Add an app…", "Uygulama ekle…");
    public static string AddSeparator => T("Add a separator", "Ayırıcı ekle");
    public static string NoItems => T("The dock is empty.", "Dock boş.");
    public static string MoveUp => T("Move up", "Yukarı taşı");
    public static string MoveDown => T("Move down", "Aşağı taşı");
    public static string Remove => T("Remove", "Kaldır");
    public static string App => T("App", "Uygulama");
    public static string Group => T("Group", "Grup");
    public static string Separator => T("Separator", "Ayırıcı");
    public static string GroupOf(int count) => T($"Group of {count}", $"{count} öğelik grup");
    public static string WidgetNotIn2 => T("Not in 2.0 yet: kept for 1.x", "2.0'da henüz yok: 1.x için saklanıyor");
    public static string OnTheDesktop => T("On the desktop", "Masaüstünde");
    public static string PageAbout => T("About", "Hakkında");
    public static string EdgeHint => T("The screen edge the dock stands on.", "Dock'un durduğu ekran kenarı.");
    public static string DisplayHint => T("With several displays, the one the dock is on.", "Birden çok ekran varsa dock'un olduğu ekran.");
    public static string SizeHint => T("How big the icons are.", "İkonların büyüklüğü.");
    public static string LayoutHint => T("Floating keeps a gap to the edge; attached sits on it like the taskbar.", "Yüzen kenarla arada boşluk bırakır; yapışık görev çubuğu gibi kenarda durur.");
    public static string FullWidthHint => T("The bar runs along the whole edge.", "Çubuk kenar boyunca uzanır.");
    public static string Alignment => T("Icons", "İkonlar");
    public static string AlignStart => T("At the start", "Başta");
    public static string AlignCenter => T("In the middle", "Ortada");
    public static string EdgeMargin => T("Gap to the edge", "Kenara uzaklık");
    public static string Magnification => T("Magnification", "Büyütme");
    public static string MagnificationHint => T("How much icons grow under the pointer.", "İşaretçinin altındaki ikonların ne kadar büyüdüğü.");
    public static string AutoHide => T("Hide automatically", "Otomatik gizle");
    public static string AutoHideHint => T("The dock slides away and comes back when the pointer reaches the edge.", "Dock kayarak gizlenir, işaretçi kenara gelince geri gelir.");
    public static string HideOnFullscreen => T("Step aside for full-screen apps", "Tam ekran uygulamalara yer aç");
    public static string GlassHint => T("What is behind the bar.", "Çubuğun arkasında ne olduğu.");
    public static string TintOpacity => T("Tint", "Renk yoğunluğu");
    public static string RunningMark => T("Running mark", "Çalışma işareti");
    public static string MarkLine => T("Line", "Çizgi");
    public static string MarkDots => T("A dot per window", "Pencere başına nokta");
    public static string MarkOff => T("None", "Yok");
    public static string Motion => T("Motion", "Hareket");
    public static string MotionSystem => T("As Windows", "Windows gibi");
    public static string MotionFull => T("Full", "Tam");
    public static string MotionReduced => T("Reduced", "Azaltılmış");
    public static string MotionOff => T("Off", "Kapalı");
    public static string ReplaceTaskbarHint => T("DockHub takes the taskbar's place; it always comes back when DockHub exits.", "DockHub görev çubuğunun yerini alır; DockHub kapanınca görev çubuğu hep geri gelir.");
    public static string ShowStartButton => T("Show the Start button", "Başlat düğmesini göster");
    public static string ShowRunningAppsHint => T("Apps with windows and no pin get a place after your own items.", "Penceresi olan ama sabitlenmemiş uygulamalar kendi öğelerinden sonra yer alır.");
    public static string StartWithWindowsHint => T("DockHub starts when you sign in.", "Oturum açınca DockHub başlar.");
    public static string BatterySaving => T("Battery saving", "Pil tasarrufu");
    public static string BatterySavingHint => T("Less motion and fewer widget updates.", "Daha az hareket ve daha seyrek widget güncellemesi.");
    public static string BatteryAuto => T("On battery or energy saver", "Pilde ya da enerji tasarrufunda");
    public static string BatteryAlways => T("Always", "Her zaman");
    public static string BatteryNever => T("Never", "Hiçbir zaman");
    public static string Language => T("Language", "Dil");
    public static string LanguageSystem => T("As Windows", "Windows gibi");
    public static string TimeFormat => T("Clock", "Saat biçimi");
    public static string Time24 => T("24-hour", "24 saat");
    public static string Time12 => T("12-hour", "12 saat");
    public static string Version(string version) => T($"Version {version} (in development)", $"Sürüm {version} (geliştiriliyor)");
    public static string SharedWith1x => T("Your dock, widgets and most settings are shared with DockHub 1.x; settings only 2.0 has are kept apart.", "Dock'un, widget'ların ve çoğu ayar DockHub 1.x ile ortak; yalnız 2.0'da olan ayarlar ayrı tutulur.");

    public static string Widget(string type) => type switch
    {
        "clock" => T("Clock", "Saat"),
        "system" => T("System monitor", "Sistem izleyici"),
        "world-clock" => T("World clock", "Dünya saati"),
        "stopwatch" => T("Stopwatch", "Kronometre"),
        "focus" => T("Focus timer", "Odak zamanlayıcı"),
        "countdown" => T("Countdown", "Geri sayım"),
        "time-progress" => T("Time progress", "Zaman ilerlemesi"),
        "hydration" => T("Water", "Su"),
        "notes" => T("Sticky note", "Yapışkan not"),
        "todo" => T("To do", "Yapılacaklar"),
        "habits" => T("Habits", "Alışkanlıklar"),
        "uptime" => T("Uptime", "Açık kalma süresi"),
        "event-countdown" => T("Event countdown", "Etkinlik sayacı"),
        "chance" => T("Dice and wheel", "Zar ve çark"),
        "disk" => T("Disk space", "Disk alanı"),
        "network" => T("Network speed", "Ağ hızı"),
        "network-info" => T("Wi-Fi and IP", "Wi-Fi ve IP"),
        "ping" => T("Ping", "Ping"),
        "recycle-bin" => T("Recycle Bin", "Geri Dönüşüm Kutusu"),
        "health" => T("System health", "Sistem sağlığı"),
        "status" => T("Status", "Durum"),
        "weather" => T("Weather", "Hava durumu"),
        "air-quality" => T("Air quality", "Hava kalitesi"),
        "sky" => T("Moon and sun", "Ay ve güneş"),
        "crypto" => T("Crypto", "Kripto"),
        "currency" => T("Exchange rates", "Döviz kurları"),
        "stocks" => T("Stocks", "Hisseler"),
        "news" => T("News", "Haberler"),
        "holidays" => T("Holidays", "Resmî tatiller"),
        "prayer" => T("Prayer times", "Namaz vakitleri"),
        "alarm" => T("Alarm", "Alarm"),
        "reminders" => T("Reminders", "Hatırlatıcılar"),
        "calendar" => T("Calendar", "Takvim"),
        "meetings" => T("Meetings", "Toplantılar"),
        "stack" => T("Stack", "Yığın"),
        "speed-test" => T("Speed test", "Hız testi"),
        "gpu" => T("Graphics card", "Ekran kartı"),
        "temperatures" => T("Temperatures", "Sıcaklıklar"),
        "media" => T("Media", "Medya"),
        "audio" => T("Volume", "Ses"),
        "display" => T("Brightness", "Parlaklık"),
        "radios" => T("Wi-Fi and Bluetooth", "Wi-Fi ve Bluetooth"),
        "power-mode" => T("Power mode", "Güç modu"),
        "screenshot" => T("Screenshot", "Ekran resmi"),
        "control-center" => T("Control center", "Kontrol merkezi"),
        "github" => "GitHub",
        "home-assistant" => "Home Assistant",
        "sports" => T("Scores", "Skorlar"),
        "clipboard" => T("Clipboard history", "Pano geçmişi"),
        "battery-devices" => T("Device batteries", "Cihaz pilleri"),
        "pet" => T("Pet", "Evcil hayvan"),
        "ai-usage" => T("AI usage", "AI kullanımı"),
        "assistant" => T("Assistant", "Asistan"),
        "designed" => T("Designed widget", "Tasarlanan widget"),
        "do-not-disturb" => T("Do not disturb", "Rahatsız etmeyin"),
        _ => type,
    };

    public static string Edit => T("Edit", "Düzenle");
    public static string Done => T("Done", "Bitti");
    public static string WidgetsHeading => T("Widgets", "Widget'lar");
    public static string StartWidgetsEmpty => T("Add weather, your calendar, reminders and more with Edit.", "Hava durumu, takvim, hatırlatıcılar ve fazlasını Düzenle ile ekleyin.");

    public static string WidgetVariant(string variant) => variant switch
    {
        "digital" => T("Digital", "Dijital"),
        "analog" => T("Analog", "Analog"),
        "calendar" => T("Calendar", "Takvim"),
        "numbers" => T("Numbers", "Sayılar"),
        "rings" => T("Rings", "Halkalar"),
        "bars" => T("Bars", "Çubuklar"),
        "single" => T("Single", "Tek"),
        "multi" => T("Several", "Birkaç"),
        "default" => T("Standard", "Standart"),
        "bar" => T("Bar", "Çubuk"),
        "ring" => T("Ring", "Halka"),
        "timer" => T("Next glass", "Sonraki bardak"),
        "progress" => T("Daily goal", "Günlük hedef"),
        "sticky" => T("Sticky note", "Yapışkan not"),
        "list" => T("List", "Liste"),
        "count" => T("Count", "Sayı"),
        "text" => T("Text", "Metin"),
        "details" => T("Detailed", "Ayrıntılı"),
        "next" => T("Next", "Sıradaki"),
        "dice" => T("Dice", "Zar"),
        "all" => T("All drives", "Tüm sürücüler"),
        "chart" => T("Chart", "Grafik"),
        "signal" => T("Signal", "Sinyal"),
        "number" => T("Number", "Sayı"),
        "icon" => T("Icon only", "Yalnız simge"),
        "icons" => T("Icons only", "Yalnız simgeler"),
        "percent" => T("Percentages", "Yüzdeler"),
        "current" => T("Current", "Şu an"),
        "conditions" => T("Conditions", "Koşullar"),
        "hourly" => T("Hourly", "Saatlik"),
        "moon" => T("Moon", "Ay"),
        "sun" => T("Sun", "Güneş"),
        "both" => T("Both", "İkisi"),
        "ticker" => T("Headlines", "Başlıklar"),
        "compact" => T("Compact", "Kısa"),
        "countdown" => T("Countdown", "Geri sayım"),
        "full" => T("Full", "Tam"),
        "timeline" => T("Timeline", "Zaman çizelgesi"),
        "stack" => T("Stack", "Yığın"),
        "mini" => T("Mini", "Mini"),
        "slider" => T("Slider", "Kaydırıcı"),
        "buttons" => T("Buttons", "Düğmeler"),
        "status" => T("Status", "Durum"),
        "favorite" => T("Favorite", "Favori"),
        "score" => T("Score", "Skor"),
        "latest" => T("Latest item", "Son kopyalanan"),
        "pet" => T("Pet", "Hayvan"),
        "named" => T("With its name", "Adıyla"),
        "design" => T("As designed", "Tasarlandığı gibi"),
        _ => variant,
    };

    // Control center
    public static string ControlCenter => T("Control center", "Kontrol merkezi");
    public static string On => T("On", "Açık");
    public static string Off => T("Off", "Kapalı");
    public static string NotAvailable => T("Not available", "Yok");
    public static string DarkMode => T("Dark mode", "Karanlık mod");
    public static string Sound => T("Sound", "Ses");
    public static string Muted => T("Muted", "Sessiz");
    public static string NoOutput => T("No output device", "Ses çıkışı yok");
    public static string PowerMode => T("Power mode", "Güç modu");
    public static string Efficiency => T("Efficiency", "Verimlilik");
    public static string Balanced => T("Balanced", "Dengeli");
    public static string Performance => T("Performance", "Performans");
    public static string PowerManaged => T("Windows sets the power mode on this PC", "Bu bilgisayarda güç modunu Windows seçiyor");
    public static string BatteryLine(int percent, bool onBattery) => onBattery
        ? T($"Battery {percent}%, on battery", $"Pil %{percent}, pilden çalışıyor")
        : T($"Battery {percent}%, plugged in", $"Pil %{percent}, prizde");
    public static string NothingPlaying => T("Nothing is playing", "Çalan bir şey yok");
    public static string Screenshot => T("Screenshot", "Ekran resmi");
    public static string Lock => T("Lock", "Kilitle");
    public static string WindowsSettings => T("Windows", "Windows");

    // Top bar
    public static string TopBar => T("Top bar", "Üst çubuk");
    public static string TopBarHint => T("A thin bar on the other edge for widgets, the clock and the control center, like a Mac's menu bar.",
        "Diğer kenarda widget'lar, saat ve kontrol merkezi için ince bir çubuk, Mac'teki menü çubuğu gibi.");
    public static string ShowClock => T("Show the clock", "Saati göster");
    public static string ShowControlCenterButton => T("Show the control center button", "Kontrol merkezi düğmesini göster");
    public static string WifiNetworks => T("Wi-Fi networks", "Wi-Fi ağları");
    public static string BluetoothDevices => T("Bluetooth devices", "Bluetooth cihazları");
    public static string Looking => T("Looking…", "Aranıyor…");
    public static string NoNetworks => T("No networks found", "Ağ bulunamadı");
    public static string NoNetworkAccess => T("Windows didn't let DockHub see the networks", "Windows, DockHub'ın ağları görmesine izin vermedi");
    public static string LocationSettings => T("Location access settings", "Konum erişimi ayarları");
    public static string MoreWifiSettings => T("More Wi-Fi settings", "Diğer Wi-Fi ayarları");
    public static string MoreBluetoothSettings => T("More Bluetooth settings", "Diğer Bluetooth ayarları");
    public static string Connecting => T("Connecting…", "Bağlanıyor…");
    public static string WrongPassword => T("Wrong password, try again", "Parola yanlış, yeniden dene");
    public static string Password => T("Password", "Parola");
    public static string CouldNotConnect => T("Couldn't connect", "Bağlanılamadı");
    public static string NoPairedDevices => T("No paired devices", "Eşleştirilmiş cihaz yok");
    public static string ConnectedNow => T("Connected", "Bağlı");
    public static string NotConnected => T("Not connected", "Bağlı değil");
    public static string ShowOnAllDisplays => T("Show on all displays", "Tüm ekranlarda göster");
    public static string ShowOnAllDisplaysHint => T("A dock on every display, with the same apps", "Her ekranda aynı uygulamalarla bir dock");
    public static string RunningOnOwnDisplay => T("Each dock lists its display's apps", "Her dock kendi ekranındaki uygulamaları gösterir");
    public static string RunningOnOwnDisplayHint => T("A running app shows on the dock of the display its windows are on", "Çalışan uygulama, penceresinin olduğu ekranın dock'unda görünür");
    public static string ShowOn => T("Show on", "Göster");
    public static string MainDock => T("Main dock", "Ana dock");
    public static string MoveToBar => T("Move to the top bar", "Üst çubuğa taşı");
    public static string MoveToDesktop => T("Move to the desktop", "Masaüstüne taşı");
    public static string Desktop => T("Desktop", "Masaüstü");
    public static string DesktopWidgets => T("Desktop widgets", "Masaüstü widget'ları");
    public static string DesktopEdit => T("Edit desktop widgets", "Masaüstü widget'larını düzenle");
    public static string DesktopEditHint => T("Drag to move, hold Alt to place freely. Arrow keys move the selected one.", "Taşımak için sürükleyin, serbest bırakmak için Alt'ı basılı tutun. Ok tuşları seçileni kaydırır.");
    public static string DesktopResize => T("Drag to resize", "Boyutlandırmak için sürükleyin");
    public static string DesktopStackWith => T("Stack with", "Üst üste koy");
    public static string DesktopNextInStack => T("Next in the stack", "Yığında sonraki");
    public static string DesktopSmartStack => T("Turn by itself to what matters now", "O an önemli olana kendiliğinden dön");
    public static string DesktopLeaveStack => T("Take out of the stack", "Yığından çıkar");
    public static string DesktopLook => T("Cards", "Kartlar");
    public static string DesktopLookGlass => T("Glass", "Cam");
    public static string DesktopLookSolid => T("Solid", "Düz");
    public static string DesktopLookClear => T("None", "Yok");
    public static string DesktopCorner => T("Corner roundness", "Köşe yuvarlaklığı");
    public static string DesktopHint => T("Move a widget to the desktop from its menu on the dock, or on the items page.", "Bir widget'ı dock'taki menüsünden ya da öğeler sayfasından masaüstüne taşıyın.");
    public static string MoveToDock => T("Move to the dock", "Dock'a taşı");
    public static string RemoveFromBar => T("Remove from the top bar", "Üst çubuktan kaldır");
    public static string TurnOffTopBar => T("Turn off the top bar", "Üst çubuğu kapat");
    public static string TopBarHides => T("The top bar hides itself", "Üst çubuk kendini gizlesin");
    public static string GlassSameAsDock => T("Same as the dock", "Dock'unki gibi");
    public static string SearchApps => T("Search apps, settings and files", "Uygulama, ayar ve dosya ara");
    public static string WindowsSettingsPage => T("Windows settings", "Windows ayarları");
    public static string Pinned => T("Pinned", "Sabitlenenler");
    public static string Frequent => T("Used often", "Sık kullanılanlar");
    public static string Suggested => T("Suggested", "Önerilenler");
    public static string QuickNotes => T("Notes", "Notlar");
    public static string MoveToFolder => T("Move to a folder", "Klasöre taşı");
    public static string Back => T("Back", "Geri");
    public static string NewFolder => T("New folder", "Yeni klasör");
    public static string NewFolderName => T("Folder", "Klasör");
    public static string TakeOutOfFolder => T("Take out of the folder", "Klasörden çıkar");
    public static string EnterAddsNote => T("Enter adds it to your notes", "Enter notlarınıza ekler");
    public static string RateUnavailable => T("The rate couldn't be fetched", "Kur alınamadı");
    public static string AllApps => T("All apps", "Tüm uygulamalar");
    public static string NoResults => T("Nothing found", "Bir şey bulunamadı");
    public static string LoadingApps => T("Finding apps...", "Uygulamalar bulunuyor...");
    public static string PinToStart => T("Pin to Start", "Başlat'a sabitle");
    public static string UnpinFromStart => T("Unpin from Start", "Başlat'tan kaldır");
    public static string AddToDock => T("Add to the dock", "Dock'a ekle");
    public static string Sleep => T("Sleep", "Uyku");
    public static string Restart => T("Restart", "Yeniden başlat");
    public static string ShutDown => T("Shut down", "Kapat");
    public static string SignOut => T("Sign out", "Oturumu kapat");
    public static string StartButtonOpens => T("The Start button opens", "Başlat düğmesi şunu açsın");
    public static string DockHubStart => T("DockHub's Start menu", "DockHub'ın Başlat menüsü");
    public static string SearchTheWeb => T("Search the web for \"{0}\"", "Web'de ara: \"{0}\"");
    public static string OpensYourBrowser => T("Opens your browser", "Tarayıcın açılır");
    public static string SettingsPage(string page) => T("DockHub settings: ", "DockHub ayarları: ") + page;
    public static string TaskManager => T("Task Manager", "Görev Yöneticisi");
    public static string LockComputer => T("Lock the computer", "Bilgisayarı kilitle");
    public static string EnterCopies => T("Enter copies the result", "Enter sonucu kopyalar");
    public static string WindowsStart => T("Windows' Start", "Windows'un Başlat'ı");
    public static string Category(DockHub.Core.Start.StartCategory c) => c switch
    {
        DockHub.Core.Start.StartCategory.Productivity => T("Productivity", "Verimlilik"),
        DockHub.Core.Start.StartCategory.Development => T("Development", "Geliştirme"),
        DockHub.Core.Start.StartCategory.Internet => T("Internet", "İnternet"),
        DockHub.Core.Start.StartCategory.Communication => T("Communication", "İletişim"),
        DockHub.Core.Start.StartCategory.Media => T("Music and video", "Müzik ve video"),
        DockHub.Core.Start.StartCategory.Creative => T("Creative", "Tasarım"),
        DockHub.Core.Start.StartCategory.Games => T("Games", "Oyunlar"),
        DockHub.Core.Start.StartCategory.System => T("System", "Sistem"),
        _ => T("Other", "Diğer"),
    };
    public static string AskAssistant => T("Ask the assistant", "Asistana sor");
    public static string AskThis => T("Ask: {0}", "Sor: {0}");
    public static string TypeAfterQuestionMark => T("Type your question after the ?", "Sorunu ? işaretinden sonra yaz");
    public static string AssistantAnswersHere => T("The answer shows here · Enter", "Cevap burada görünür · Enter");
    public static string AskFollowUp => T("Ask a follow-up (Esc goes back to search)", "Devamını sor (Esc aramaya döner)");
    public static string AssistantThinking => T("Thinking...", "Düşünüyor...");
    public static string AssistantWantsTo => T("The assistant wants to:", "Asistan şunu yapmak istiyor:");
    public static string Allow => T("Allow", "İzin ver");
    public static string DontAllow => T("Don't", "Verme");
    public static string Stop => T("Stop", "Durdur");
    public static string Undo => T("Undo", "Geri al");
    public static string ClearChat => T("Clear the chat", "Sohbeti sil");
    public static string AssistantOff => T("The assistant is off. Turn it on in DockHub settings, Assistant.", "Asistan kapalı. DockHub ayarlarında, Asistan sayfasında aç.");
    public static string AssistantNeedsKey => T("Add your API key in DockHub settings, Assistant.", "API anahtarını DockHub ayarlarında, Asistan sayfasında ekle.");
    public static string AssistantUnreachable => T("Couldn't reach {0}. Is it running?", "{0} adresine ulaşılamadı. Çalışıyor mu?");
    public static string AssistantCouldNotConnect => T("Couldn't connect: {0}", "Bağlanılamadı: {0}");
    public static string AssistantNoAnswer => T("No answer in time.", "Zamanında cevap gelmedi.");
    public static string AssistantBadKey => T("The provider didn't accept the API key.", "Sağlayıcı API anahtarını kabul etmedi.");
    public static string AssistantNoModel => T("Model not found: {0}", "Model bulunamadı: {0}");
    public static string AssistantTooMany => T("Too many requests or no credit left. Try again later.", "Çok fazla istek ya da kredi bitti. Sonra yeniden dene.");
    public static string AssistantProviderTrouble => T("The provider is having trouble ({0}). Try again later.", "Sağlayıcıda sorun var ({0}). Sonra yeniden dene.");
    public static string AssistantFailed => T("The request failed ({0}).", "İstek başarısız oldu ({0}).");
    public static string AssistantEmpty => T("The model answered with nothing.", "Model boş cevap verdi.");
    public static string AssistantStopped => T("Stopped.", "Durduruldu.");
    public static string AssistantUndone => T("Undone.", "Geri alındı.");
    public static string PageAssistant => T("Assistant", "Asistan");
    public static string NotificationCenter => T("Notifications", "Bildirimler");
    public static string WindowsNotificationCenter => T("Windows' notification center (clear, Do Not Disturb)", "Windows'un bildirim merkezi (temizle, rahatsız etmeyin)");
    public static string DoNotDisturbOn => T("Do Not Disturb is on: notifications wait here quietly.", "Rahatsız etmeyin açık: bildirimler burada sessizce bekliyor.");
    public static string DoNotDisturbOff => T("Do Not Disturb is off. The button above switches it in Windows.", "Rahatsız etmeyin kapalı. Yukarıdaki düğme Windows'ta açar.");
    public static string NoNotifications => T("No notifications.", "Bildirim yok.");
    public static string NotificationsUnreadable => T("Windows' notification list couldn't be read. DockHub's own notifications still show here.", "Windows'un bildirim listesi okunamadı. DockHub'ın kendi bildirimleri yine burada görünür.");
    public static string Clear => T("Clear", "Temizle");
    public static string ShowLess => T("Show less", "Daha az göster");
    public static string ShowMore(int n) => T($"{n} more", $"{n} tane daha");
    public static string ShowTray => T("Notification area icons", "Bildirim alanı simgeleri");
    public static string ShowTrayHint => T("Other apps' icons at the end of the dock, while the Windows taskbar is hidden.", "Windows görev çubuğu gizliyken diğer uygulamaların simgeleri dock'un sonunda durur.");
    public static string TrayAlways => T("Always on the dock", "Her zaman dock'ta");
    public static string TrayMore => T("More icons", "Diğer simgeler");
    public static string TrayChoose => T("Choose what always shows", "Hep görünecekleri seç");
    public static string Updates => T("Updates", "Güncellemeler");
    public static string UpdatesLook => T("Look for updates", "Güncellemeleri denetle");
    public static string UpdatesLookHint => T("Asks GitHub every few hours. An update is only installed when you say so.", "Birkaç saatte bir GitHub'a sorar. Güncelleme yalnızca siz isteyince kurulur.");
    public static string UpdateCheck => T("Check now", "Şimdi denetle");
    public static string UpdateChecking => T("Checking…", "Denetleniyor…");
    public static string UpdateNone => T("DockHub is up to date.", "DockHub güncel.");
    public static string UpdateFound(string version) => T($"DockHub {version} is out", $"DockHub {version} çıktı");
    public static string UpdateFoundHint => T("Install it from DockHub settings, About.", "DockHub ayarları, Hakkında sayfasından kurabilirsiniz.");
    public static string UpdateInstall => T("Install", "Kur");
    public static string UpdateDownloading(int percent) => T($"Downloading: {percent}%", $"İndiriliyor: %{percent}");
    public static string UpdateInstalling => T("Installing. DockHub closes and comes back.", "Kuruluyor. DockHub kapanıp geri gelecek.");
    public static string UpdateFailed => T("The update didn't work. Check the connection and try again.", "Güncelleme olmadı. Bağlantıyı denetleyip yeniden deneyin.");
    public static string TourShow => T("Show the tour", "Turu göster");
    public static string TourWelcome => T("Welcome to DockHub 2.0", "DockHub 2.0'a hoş geldiniz");
    public static string TourWelcomeNew => T("A dock, a Start menu, widgets and a notification center for Windows 11. A few choices, all of which you can change later in the settings.",
        "Windows 11 için dock, Başlat menüsü, widget'lar ve bildirim merkezi. Birkaç seçim yapalım; hepsini sonra ayarlardan değiştirebilirsiniz.");
    public static string TourWelcomeFrom1x => T("Your 1.x settings came along, and a copy of them was kept first: going back to 1.7 loses nothing. DockHub is redrawn from the ground up, and a few 1.7 features (launcher plugins, web widgets and others) are not in 2.0 yet; the release notes list them.",
        "1.x ayarlarınız olduğu gibi geldi ve önce bir kopyası alındı: 1.7'ye dönerseniz hiçbir şey kaybolmaz. DockHub baştan çizildi; bazı 1.7 özellikleri (başlatıcı eklentileri, web widget'ları ve başkaları) 2.0'da henüz yok, listesi sürüm notlarında.");
    public static string TourDock => T("The dock", "Dock");
    public static string TourDockText => T("Drag an app onto the dock to pin it, drag items to move them, and right-click anything for its menu. The Windows taskbar always comes back when DockHub closes.",
        "Sabitlemek için bir uygulamayı dock'a sürükleyin, yerini değiştirmek için öğeleri sürükleyin, menüsü için sağ tıklayın. DockHub kapanınca Windows görev çubuğu her zaman geri gelir.");
    public static string TourLook => T("The look", "Görünüm");
    public static string TourLookText => T("Change these and watch the dock.", "Bunları değiştirip dock'a bakın.");
    public static string TourStart => T("Start menu and search", "Başlat menüsü ve arama");
    public static string TourStartText => T("Win+Alt+Space opens the menu ready to type: apps, files, settings, sums, units and currency. Click the clock for your notifications.",
        "Win+Alt+Boşluk menüyü yazmaya hazır açar: uygulamalar, dosyalar, ayarlar, hesap, birim ve döviz. Bildirimler için saate tıklayın.");
    public static string TourMore => T("If you want more", "Daha fazlası için");
    public static string TourMoreText => T("The assistant, voice commands and the phone link are off until you turn them on. Workspaces keep a dock for each kind of work, and the designer makes widgets without code.",
        "Asistan, sesli komut ve telefon bağlantısı siz açana kadar kapalı. Çalışma alanları her iş için ayrı bir dock tutar, tasarımcı da kodsuz widget yapar.");
    public static string TourOpen => T("Open", "Aç");
    public static string TourBack => T("Back", "Geri");
    public static string TourNext => T("Next", "İleri");
    public static string TourDone => T("Done", "Bitti");
    public static string VoiceOn => T("Voice commands", "Sesli komut");
    public static string VoiceOnHint => T("Off by default. Listens only after the shortcut or the microphone button, for one sentence, with Windows' speech recognition. Windows' online speech recognition sends what you say to Microsoft; DockHub keeps no sound.",
        "Varsayılan olarak kapalı. Yalnızca kısayola ya da mikrofon düğmesine basınca, tek bir cümle için Windows'un konuşma tanımasıyla dinler. Windows'un çevrimiçi konuşma tanıması söylediklerinizi Microsoft'a gönderir; DockHub hiçbir ses saklamaz.");
    public static string VoiceExamples => T("For example: open Spotify, volume 30, next song, dark mode, take a note, search for invoice. Anything else is searched for.",
        "Örneğin: Spotify'ı aç, sesi 30 yap, sonraki şarkı, koyu tema, not al, fatura ara. Başka her şey aranır.");
    public static string VoiceSpeak => T("Speak", "Konuş");
    public static string VoiceListening => T("Listening…", "Dinliyorum…");
    public static string VoiceNothing => T("Didn't hear anything. Type, or try again.", "Bir şey duyulmadı. Yazın ya da yeniden deneyin.");
    public static string VoicePrivacy => T("Turn on Windows Settings > Privacy > Speech first.", "Önce Windows Ayarlar > Gizlilik > Konuşma'yı açın.");
    public static string VoiceMicrophone => T("The microphone can't be used. See Windows Settings > Privacy > Microphone.", "Mikrofon kullanılamıyor. Windows Ayarlar > Gizlilik > Mikrofon'a bakın.");
    public static string VoiceFailed => T("Speech recognition didn't work. Type instead.", "Konuşma tanıma çalışmadı. Yazabilirsiniz.");
    public static string VoiceOpened(string app) => T($"Opened {app}", $"{app} açıldı");
    public static string VoiceVolume(int percent) => T($"Volume {percent}%", $"Ses %{percent}");
    public static string VoiceMuted => T("Sound off", "Ses kapalı");
    public static string VoiceUnmuted => T("Sound on", "Ses açık");
    public static string VoiceMedia => T("Done", "Tamam");
    public static string VoiceNoPlayer => T("Nothing is playing", "Çalan bir şey yok");
    public static string VoiceDark => T("Dark mode", "Koyu tema");
    public static string VoiceLight => T("Light mode", "Açık tema");
    public static string VoiceHides => T("The dock hides by itself", "Dock kendiliğinden gizleniyor");
    public static string VoiceStays => T("The dock stays", "Dock hep açık");
    public static string VoiceNoted => T("Note added", "Not eklendi");
    public static string PagePhone => T("Phone", "Telefon");
    public static string PhoneIntro => T("Pair your Android phone with DockHub: its notifications come to the notification center and the notch, what it plays shows in the notch, copied text and shared files come to this PC, and the PC can send its clipboard, control the phone's player or make it ring. Everything stays on your local network: DockHub listens only there while this is on, and uses no server or cloud.",
        "Android telefonunuzu DockHub ile eşleştirin: bildirimleri bildirim merkezine ve çentiğe gelir, çaldığı çentikte görünür, kopyaladığınız yazılar ve paylaştığınız dosyalar bu bilgisayara gelir; bilgisayar da panosunu gönderebilir, telefondaki oynatıcıyı yönetebilir ya da telefonu çaldırabilir. Hepsi yerel ağınızda kalır: bu açıkken DockHub yalnızca orada dinler, sunucu ya da bulut kullanmaz.");
    public static string PhoneLinkOn => T("Phone link", "Telefon bağlantısı");
    public static string PhoneLinkHint => T("Off by default. Windows may ask to allow DockHub on private networks the first time.", "Varsayılan olarak kapalı. Windows ilk seferde DockHub'a özel ağlarda izin vermenizi isteyebilir.");
    public static string PhonePortProblem(int port, string problem) => T($"Port {port} couldn't be opened ({problem}).", $"{port} portu açılamadı ({problem}).");
    public static string PhonePair => T("Pair a phone", "Telefon eşleştir");
    public static string PhonePairSteps => T("In the DockHub app on your phone, tap Pair and enter this address and code:", "Telefondaki DockHub uygulamasında Eşleştir'e dokunun ve bu adresi ve kodu girin:");
    public static string PhoneAddress => T("Address", "Adres");
    public static string PhoneNoAddress => T("not on a network", "bir ağa bağlı değil");
    public static string PhonePairTime => T("The code works once, for two minutes and three tries.", "Kod bir kez, iki dakika ve üç deneme için geçerli.");
    public static string PhonePaired => T("Phone paired", "Telefon eşleşti");
    public static string PhonesPaired => T("Paired phones", "Eşleşmiş telefonlar");
    public static string PhoneNone => T("No phone paired yet.", "Henüz eşleşmiş telefon yok.");
    public static string PhoneConnected => T("Connected", "Bağlı");
    public static string PhoneAway => T("Not connected", "Bağlı değil");
    public static string PhoneSendClipboard => T("Send the clipboard", "Panoyu gönder");
    public static string PhoneRing => T("Ring", "Çaldır");
    public static string PhoneForget => T("Forget", "Unut");
    public static string PhoneFiles(string folder) => T($"Files from phones go to {folder}", $"Telefonlardan gelen dosyalar {folder} klasörüne gider");
    public static string PhoneCopied(string phone) => T($"Copied on {phone}", $"{phone} üzerinde kopyalandı");
    public static string PhoneFile(string phone) => T($"File from {phone}", $"{phone} telefonundan dosya");
    public static string PhoneGetApp => T("The Android app is on DockHub's GitHub releases page (DockHub-android.apk).", "Android uygulaması DockHub'ın GitHub sürümler sayfasında (DockHub-android.apk).");
    public static string OpenFolder => T("Open folder", "Klasörü aç");
    public static string Cancel => T("Cancel", "Vazgeç");
    public static string Previous => T("Previous", "Önceki");
    public static string Next => T("Next", "Sonraki");
    public static string PlayPause => T("Play or pause", "Oynat ya da duraklat");
    public static string MainWorkspace => T("Main", "Ana");
    public static string Workspace => T("Workspace", "Çalışma alanı");
    public static string PageWorkspaces => T("Workspaces", "Çalışma alanları");
    public static string WorkspacesIntro => T("Each workspace has its own dock items, Start menu pins and widgets, and wallpaper. Give one a Windows virtual desktop and it comes in by itself when you switch to that desktop (Win+Ctrl+arrows).",
        "Her çalışma alanının kendi dock öğeleri, Başlat menüsü sabitlemeleri ve widget'ları ile duvar kâğıdı var. Birine Windows'un bir sanal masaüstünü verin; o masaüstüne geçince (Win+Ctrl+oklar) kendiliğinden gelir.");
    public static string WorkspaceNew => T("New workspace", "Yeni çalışma alanı");
    public static string WorkspaceDefaultName(int n) => T($"Workspace {n}", $"Çalışma alanı {n}");
    public static string WorkspaceInUse => T("In use", "Kullanımda");
    public static string WorkspaceSwitch => T("Switch", "Geç");
    public static string WorkspaceDesktop => T("Follows desktop", "İzlediği masaüstü");
    public static string WorkspaceNoDesktop => T("No desktop", "Masaüstü yok");
    public static string DesktopNumber(int n) => T($"Desktop {n}", $"Masaüstü {n}");
    public static string WorkspaceWallpaper => T("Wallpaper", "Duvar kâğıdı");
    public static string WorkspaceWallpaperNone => T("Leave as is", "Olduğu gibi bırak");
    public static string WorkspaceWallpaperPick => T("Choose a picture…", "Resim seç…");
    public static string WorkspacesNone => T("No workspaces yet: the dock is one. Make one to keep a second dock beside it.", "Henüz çalışma alanı yok: dock tek. Yanında ikinci bir dock tutmak için bir tane yapın.");
    public static string PageDesigner => T("Widget designer", "Widget tasarımcısı");
    public static string DesignerIntro => T("Make a widget without code: pick a public address that answers in JSON (or none), write lines with its values in braces, and see it as the dock draws it.",
        "Kod yazmadan widget yapın: JSON ile cevap veren açık bir adres seçin (ya da hiç seçmeyin), değerlerini süslü parantez içinde yazarak satırlar ekleyin ve dock'ta nasıl görüneceğini görün.");
    public static string DesignerNewName => T("My widget", "Widget'ım");
    public static string DesignerName => T("Name", "Ad");
    public static string DesignerUrl => T("Address", "Adres");
    public static string DesignerUrlDetail => T("A public https address that answers in JSON, without a key. Addresses on this computer or your home network aren't allowed.",
        "Anahtarsız, JSON ile cevap veren açık bir https adresi. Bu bilgisayardaki ya da ev ağındaki adreslere izin verilmez.");
    public static string DesignerUrlHint => T("https://api.example.com/data.json", "https://api.ornek.com/veri.json");
    public static string DesignerRead => T("Read", "Oku");
    public static string DesignerReading => T("Reading…", "Okunuyor…");
    public static string DesignerReadOk(int fields) => T($"Read: {fields} values. Click one below to put it in a line.", $"Okundu: {fields} değer. Satıra eklemek için aşağıdan birine tıklayın.");
    public static string DesignerProblem(string why) => T("Not yet: ", "Henüz olmadı: ") + why;
    public static string DesignerEvery => T("Read every", "Okuma sıklığı");
    public static string Minutes(int n) => T($"{n} min", $"{n} dk");
    public static string Hours(int n) => T(n == 1 ? "1 hour" : $"{n} hours", $"{n} saat");
    public static string Refresh => T("Refresh", "Yenile");
    public static string DesignerLayout => T("Layout", "Yerleşim");
    public static string DesignerColumn => T("Lines one under another", "Satırlar alt alta");
    public static string DesignerRow => T("Side by side", "Yan yana");
    public static string DesignerLines => T("Lines", "Satırlar");
    public static string DesignerText => T("Text", "Yazı");
    public static string DesignerBar => T("Bar", "Çubuk");
    public static string DesignerSpark => T("Chart", "Grafik");
    public static string DesignerHuge => T("Huge", "Çok büyük");
    public static string DesignerBig => T("Big", "Büyük");
    public static string DesignerNormal => T("Normal", "Normal");
    public static string DesignerSmall => T("Small", "Küçük");
    public static string DesignerMax => T("Full at", "Dolu");
    public static string DesignerToneDefault => T("Plain", "Düz");
    public static string DesignerToneDim => T("Dim", "Soluk");
    public static string DesignerToneAccent => T("Accent", "Vurgu");
    public static string DesignerToneGood => T("Green", "Yeşil");
    public static string DesignerToneWarn => T("Orange", "Turuncu");
    public static string DesignerToneBad => T("Red", "Kırmızı");
    public static string DesignerAddLine => T("Add a line", "Satır ekle");
    public static string DesignerTemplateHelp => T("{main.temp} shows a value; {items.0.name} the first item of a list; {@time}, {@date} and {@weekday} the clock. After a bar: |0.0 for decimals, |#,0 for thousands, |upper, |time, |date.",
        "{main.temp} bir değeri gösterir; {items.0.name} bir listenin ilk öğesini; {@time}, {@date} ve {@weekday} saati. Çubuktan sonra: |0.0 ondalık, |#,0 binlik, |upper, |time, |date.");
    public static string DesignerFields => T("Values in the answer", "Cevaptaki değerler");
    public static string DesignerToDock => T("Add to the dock", "Dock'a ekle");
    public static string DesignerToStart => T("Add to Start", "Başlat'a ekle");
    public static string DesignerCopyCode => T("Copy share code", "Paylaşma kodunu kopyala");
    public static string DesignerPasteCode => T("Paste a code", "Kod yapıştır");
    public static string DesignerStartOver => T("Start over", "Baştan başla");
    public static string DesignerCopied => T("Copied. Anyone with DockHub 2 can paste it here.", "Kopyalandı. DockHub 2'si olan herkes buraya yapıştırabilir.");
    public static string DesignerAddedDock => T("Added to the dock.", "Dock'a eklendi.");
    public static string DesignerAddedStart => T("Added to the Start menu.", "Başlat menüsüne eklendi.");
    public static string StoreTitle => T("Widget store", "Widget mağazası");
    public static string StoreIntro => T("Designs shared by the community on DockHub's GitHub. They are data, never code, and each is checked before it is shown.",
        "Topluluğun DockHub'ın GitHub'ında paylaştığı tasarımlar. Kod değil yalnız veridirler ve gösterilmeden önce her biri denetlenir.");
    public static string StoreLoading => T("Loading the store…", "Mağaza yükleniyor…");
    public static string StoreFailed => T("The store couldn't be read.", "Mağaza okunamadı.");
    public static string StoreEmpty => T("Nothing in the store yet.", "Mağazada henüz bir şey yok.");
    public static string StoreAdd => T("Add", "Ekle");
    public static string StoreEdit => T("Open in designer", "Tasarımcıda aç");
    public static string AssistantOn => T("Turn on the assistant", "Asistanı aç");
    public static string AssistantOnHint => T("Off by default. When on, your questions go to the service you choose below; nothing else does.", "Varsayılan olarak kapalı. Açıkken yalnız soruların aşağıda seçtiğin hizmete gider; başka hiçbir şey gitmez.");
    public static string AssistantProviderLabel => T("Where answers come from", "Cevaplar nereden gelsin");
    public static string AssistantModelLabel => T("Model", "Model");
    public static string AssistantModelHint => T("Empty: the provider's default.", "Boş: sağlayıcının varsayılanı.");
    public static string AssistantAddressLabel => T("Address or program", "Adres ya da program");
    public static string AssistantAddressHint => T("A local server's address, or the command line program's file. Empty: the usual one.", "Yerel sunucunun adresi ya da komut satırı programının dosyası. Boş: alışılmış olan.");
    public static string AssistantKeyLabel => T("API key", "API anahtarı");
    public static string AssistantKeyHint => T("Kept in Windows Credential Manager, never in DockHub's files, backups or sync.", "Windows Kimlik Bilgileri Yöneticisi'nde tutulur; DockHub'ın dosyalarına, yedeklerine ya da eşitlemeye asla girmez.");
    public static string AssistantKeySaved => T("A key is saved.", "Bir anahtar kayıtlı.");
    public static string Save => T("Save", "Kaydet");
    public static string Delete => T("Delete", "Sil");
    public static string Test => T("Test", "Dene");
    public static string Testing => T("Testing...", "Deneniyor...");
    public static string AssistantWorks => T("It works.", "Çalışıyor.");
    public static string AssistantUsage => T("In the Start menu, type ? and your question.", "Başlat menüsünde ? ve sorunu yaz.");
    public static string AssistantProviderName(DockHub.Core.Assistant.AssistantProvider p) => p switch
    {
        DockHub.Core.Assistant.AssistantProvider.Anthropic => T("Claude (Anthropic API key)", "Claude (Anthropic API anahtarı)"),
        DockHub.Core.Assistant.AssistantProvider.OpenAI => T("OpenAI (API key)", "OpenAI (API anahtarı)"),
        DockHub.Core.Assistant.AssistantProvider.OpenAICompatible => T("A local OpenAI-compatible server", "Yerel, OpenAI uyumlu bir sunucu"),
        DockHub.Core.Assistant.AssistantProvider.Ollama => "Ollama",
        DockHub.Core.Assistant.AssistantProvider.ClaudeCode => T("Claude Code (your Claude subscription)", "Claude Code (Claude aboneliğin)"),
        DockHub.Core.Assistant.AssistantProvider.Codex => T("Codex (your ChatGPT subscription)", "Codex (ChatGPT aboneliğin)"),
        DockHub.Core.Assistant.AssistantProvider.Antigravity => "Antigravity",
        _ => "Gemini CLI",
    };

    /// <summary>The assistant's own sentences (the confirmation card, the command line's errors), in Turkish.</summary>
    public static string AssistantSentence(string english) => !_turkish ? english : english switch
    {
        "left" => "sola", "right" => "sağa", "top" => "üste", "bottom" => "alta",
        "Move the dock to the {0}" => "Dock'u {0} taşı",
        "Move the dock" => "Dock'u taşı",
        "Turn auto-hide off" => "Otomatik gizlemeyi kapat",
        "Turn auto-hide on" => "Otomatik gizlemeyi aç",
        "Switch to light mode" => "Açık moda geç",
        "Switch to dark mode" => "Karanlık moda geç",
        "Set the volume to {0}%" => "Sesi %{0} yap",
        "Unmute the sound" => "Sesi aç",
        "Mute the sound" => "Sesi kapat",
        "Open {0}" => "{0} uygulamasını aç",
        "Pin {0} to the dock" => "{0} uygulamasını dock'a sabitle",
        "Remove {0} from the dock" => "{0} uygulamasını dock'tan kaldır",
        "Couldn't find {0}. Install it, or choose its program in Settings › Assistant." => "{0} bulunamadı. Kur ya da programını Ayarlar, Asistan sayfasında seç.",
        "{0} gave no answer in time." => "{0} zamanında cevap vermedi.",
        "Couldn't start {0}: {1}" => "{0} başlatılamadı: {1}",
        "{0} isn't signed in. Open a terminal, run {1} once and sign in." => "{0} oturum açmamış. Bir terminal aç, {1} komutunu bir kez çalıştırıp oturum aç.",
        "You've reached your plan's limit in {0} for now. Try again later." => "{0} içinde planının sınırına ulaştın. Sonra yeniden dene.",
        "{0} stopped with an error: {1}" => "{0} bir hatayla durdu: {1}",
        "{0} answered with nothing." => "{0} boş cevap verdi.",
        _ => english,
    };
}
