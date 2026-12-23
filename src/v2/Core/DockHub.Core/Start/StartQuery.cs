using DockHub.Core.Language;
namespace DockHub.Core.Start;

/// <summary>What a row of the Start menu's search is.</summary>
public enum StartHitKind { Assistant, Calculation, Conversion, App, WindowsSetting, DockHubPage, Command, File, Web, Emoji, Note }

/// <summary>
/// One row of the Start menu's search: what it shows, what it opens or copies, and how well it matched. A file row's
/// <see cref="Target"/> is its path; a setting's, its ms-settings: link; a DockHub page's, the page's id; a command's,
/// the command's id; a calculation's, the value to copy.
/// </summary>
public sealed record StartHit(StartHitKind Kind, string Title, string? Detail, string Target, int Score)
{
    public StartApp? App { get; init; }

    public bool IsFolder { get; init; }
}

/// <summary>A page of DockHub's settings, or a DockHub command, as the search lists it.</summary>
public sealed record StartEntry(string Id, string Title, string Keywords);

/// <summary>
/// The Start menu's search, what 1.x's launcher was (Faz 4: "the launcher grows inside the universal search"): a
/// calculation or a unit conversion first, then apps, Windows' settings pages, DockHub's own pages and commands, the
/// best matches first; the web search is always the last row. Files come later, from the Windows Search index, and are
/// merged in by <see cref="Merge"/>.
/// </summary>
public static class StartQuery
{
    public const int MaxHits = 14;

    /// <summary>What can be found at once, as the user types.</summary>
    public static IReadOnlyList<StartHit> Instant(string query, IEnumerable<StartApp> apps, IReadOnlyDictionary<string, double> usage,
        IEnumerable<StartEntry> pages, IEnumerable<StartEntry> commands, string code)
    {
        string q = query.Trim();
        var hits = new List<StartHit>();
        if (q.Length == 0) return hits;
        // ":heart" lists emoji, "note: …" adds a note: each is the whole answer.
        if (q[0] == Emojis.Prefix)
        {
            var found = Emojis.Find(q[1..]);
            for (int i = 0; i < found.Count; i++) hits.Add(new StartHit(StartHitKind.Emoji, $"{found[i].Emoji}  {found[i].Name}", null, found[i].Emoji, 1000 - i));
            return hits;
        }
        if (QuickNote.From(q) is { } note)
        {
            hits.Add(new StartHit(StartHitKind.Note, Phrases.Pick(code, "Add to notes: ", "Notlara ekle: ") + note, null, note, 1000));
            return hits;
        }
        if (LauncherMath.TryEvaluate(q, out double value))
        {
            string formatted = LauncherMath.Format(value);
            hits.Add(new StartHit(StartHitKind.Calculation, "= " + formatted, null, formatted, 1000));
        }
        else if (LauncherUnits.TryConvert(q) is { } conversion)
        {
            string converted = LauncherUnits.Format(conversion.Value);
            string amount = LauncherUnits.Format(LauncherUnits.Parse(q)!.Amount);
            hits.Add(new StartHit(StartHitKind.Conversion, $"{amount} {conversion.From.Symbol} = {converted} {conversion.To.Symbol}", null, converted, 1000));
        }

        foreach (var app in StartSearch.Apps(q, apps, usage, MaxHits))
            hits.Add(new StartHit(StartHitKind.App, app.Name, null, app.Launch, StartMatch.Score(app.Name, app.Category.ToString(), q) + 10) { App = app });
        foreach (var page in WindowsSettingsPages.All)
        {
            string title = Phrases.Pick(code, page.English, page.Turkish);
            int score = StartMatch.Score(title, page.English + " " + page.Turkish + " " + page.Keywords, q);
            if (score > 0) hits.Add(new StartHit(StartHitKind.WindowsSetting, title, null, page.Uri, score));
        }
        foreach (var page in pages)
        {
            int score = StartMatch.Score(page.Title, page.Keywords, q);
            if (score > 0) hits.Add(new StartHit(StartHitKind.DockHubPage, page.Title, null, page.Id, score - 2));
        }
        foreach (var command in commands)
        {
            int score = StartMatch.Score(command.Title, command.Keywords, q);
            if (score > 0) hits.Add(new StartHit(StartHitKind.Command, command.Title, null, command.Id, score - 4));
        }
        return Trim(hits);
    }

    /// <summary>Files found later, put among the rest by their score (a file never comes before a perfect app match).</summary>
    public static IReadOnlyList<StartHit> Merge(IReadOnlyList<StartHit> instant, IEnumerable<StartHit> files) =>
        Trim(instant.Concat(files).ToList());

    /// <summary>
    /// The best first, at most <see cref="MaxHits"/>. Once something matches well (the start of a word, or inside the
    /// name), the loose matches (letters in order only) are left out: "note" shows Notepad, not "Inno Setup".
    /// </summary>
    private static IReadOnlyList<StartHit> Trim(List<StartHit> hits)
    {
        bool strong = hits.Any(h => h.Score >= 60);
        return hits.Where(h => !strong || h.Score >= 43)
            .OrderByDescending(h => h.Score)
            .ThenBy(h => h.Kind)
            .ThenBy(h => h.Title.Length)
            .Take(MaxHits)
            .ToList();
    }

    /// <summary>The web search row's link (the user's browser opens it).</summary>
    public static string WebSearch(string query) => "https://www.google.com/search?q=" + Uri.EscapeDataString(query.Trim());
}

/// <summary>Windows' settings pages the search finds, with their names in both languages and words people type for them.</summary>
public static class WindowsSettingsPages
{
    public sealed record Page(string Uri, string English, string Turkish, string Keywords);

    public static readonly Page[] All =
    [
        new("ms-settings:display", "Display", "Ekran", "screen resolution scale brightness monitor çözünürlük ölçek parlaklık monitör"),
        new("ms-settings:nightlight", "Night light", "Gece ışığı", "blue light mavi ışık"),
        new("ms-settings:sound", "Sound", "Ses", "audio volume speaker microphone output hoparlör mikrofon çıkış"),
        new("ms-settings:notifications", "Notifications", "Bildirimler", "do not disturb focus rahatsız etme odak"),
        new("ms-settings:bluetooth", "Bluetooth and devices", "Bluetooth ve cihazlar", "bluetooth devices pair cihaz eşleştir"),
        new("ms-settings:printers", "Printers and scanners", "Yazıcılar ve tarayıcılar", "printer scanner yazıcı tarayıcı"),
        new("ms-settings:network-wifi", "Wi-Fi", "Wi-Fi", "wireless network internet kablosuz ağ"),
        new("ms-settings:network", "Network and internet", "Ağ ve internet", "ethernet vpn proxy ağ internet"),
        new("ms-settings:network-vpn", "VPN", "VPN", "vpn"),
        new("ms-settings:personalization", "Personalization", "Kişiselleştirme", "wallpaper colors theme duvar kağıdı renk tema"),
        new("ms-settings:personalization-background", "Background", "Arka plan", "wallpaper duvar kağıdı"),
        new("ms-settings:colors", "Colors", "Renkler", "dark mode light mode accent karanlık mod açık mod vurgu"),
        new("ms-settings:themes", "Themes", "Temalar", "theme tema"),
        new("ms-settings:lockscreen", "Lock screen", "Kilit ekranı", "lock screen kilit"),
        new("ms-settings:taskbar", "Taskbar", "Görev çubuğu", "taskbar görev çubuğu"),
        new("ms-settings:appsfeatures", "Installed apps", "Yüklü uygulamalar", "uninstall programs apps kaldır program uygulama"),
        new("ms-settings:defaultapps", "Default apps", "Varsayılan uygulamalar", "browser default varsayılan tarayıcı"),
        new("ms-settings:startupapps", "Startup apps", "Başlangıç uygulamaları", "autostart startup başlangıç otomatik"),
        new("ms-settings:yourinfo", "Your info", "Bilgileriniz", "account microsoft account hesap"),
        new("ms-settings:signinoptions", "Sign-in options", "Oturum açma seçenekleri", "password pin windows hello şifre parola"),
        new("ms-settings:windowsupdate", "Windows Update", "Windows Update", "update güncelleştirme güncelleme"),
        new("ms-settings:powersleep", "Power and battery", "Güç ve pil", "sleep battery power mode uyku pil güç modu"),
        new("ms-settings:batterysaver", "Battery saver", "Pil tasarrufu", "battery saver pil tasarruf"),
        new("ms-settings:storagesense", "Storage", "Depolama", "disk space clean up disk alan temizle"),
        new("ms-settings:mousetouchpad", "Mouse", "Fare", "pointer cursor touchpad işaretçi imleç dokunmatik"),
        new("ms-settings:devices-touchpad", "Touchpad", "Dokunmatik yüzey", "touchpad gestures hareketler"),
        new("ms-settings:typing", "Typing", "Yazma", "keyboard autocorrect klavye otomatik düzeltme"),
        new("ms-settings:regionlanguage", "Language and region", "Dil ve bölge", "keyboard layout language dil bölge klavye düzeni"),
        new("ms-settings:dateandtime", "Date and time", "Tarih ve saat", "clock time zone saat dilimi"),
        new("ms-settings:privacy", "Privacy and security", "Gizlilik ve güvenlik", "permissions izin gizlilik güvenlik"),
        new("ms-settings:privacy-location", "Location", "Konum", "location gps konum"),
        new("ms-settings:privacy-microphone", "Microphone privacy", "Mikrofon gizliliği", "mic permissions mikrofon izin"),
        new("ms-settings:privacy-webcam", "Camera privacy", "Kamera gizliliği", "camera webcam kamera"),
        new("ms-settings:windowsdefender", "Windows Security", "Windows Güvenliği", "antivirus defender virus firewall virüs güvenlik duvarı"),
        new("ms-settings:multitasking", "Multitasking", "Çoklu görev", "snap virtual desktops alt tab sanal masaüstü"),
        new("ms-settings:gaming-gamebar", "Game Bar", "Oyun Çubuğu", "xbox game bar record oyun kayıt"),
        new("ms-settings:easeofaccess", "Accessibility", "Erişilebilirlik", "narrator magnifier contrast text size anlatıcı büyüteç kontrast yazı boyutu"),
        new("ms-settings:backup", "Windows Backup", "Windows Yedekleme", "backup onedrive yedek"),
        new("ms-settings:recovery", "Recovery", "Kurtarma", "reset reinstall sıfırla kurtarma"),
        new("ms-settings:about", "About this PC", "Bu bilgisayar hakkında", "system info specs rename pc sistem bilgisi özellikler ad"),
    ];
}
