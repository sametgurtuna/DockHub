using System.Globalization;

namespace DockHub.Core.Voice;

public enum VoiceKind
{
    /// <summary>Nothing DockHub does by itself: the words go to the Start menu's search.</summary>
    Search,
    OpenApp, SetVolume, ChangeVolume, Mute, PlayPause, Next, Previous, Dark, AutoHide,
    Settings, ControlCenter, Notifications, Workspace, Note, Ask,
}

/// <summary>What was asked: the words it is about (an app, a note), a number (the volume), or on and off.</summary>
public sealed record VoiceCommand(VoiceKind Kind, string Text = "", int Number = 0, bool On = false);

/// <summary>
/// Turns spoken words into something DockHub does. Turkish and English sentences both work whatever the language is
/// set to. Only things that are easily taken back are done at once: words such as "shut down" are not commands and end
/// up in the search, where the user still has to press Enter.
/// </summary>
public static class VoiceCommands
{
    private const int VolumeStep = 10;

    public static VoiceCommand Parse(string? spoken)
    {
        string text = Clean(spoken);
        string t = Fold(text);
        if (t.Length == 0) return new VoiceCommand(VoiceKind.Search);
        return Fixed(t) ?? Volume(t) ?? WithWords(text, t) ?? new VoiceCommand(VoiceKind.Search, text);
    }

    private static VoiceCommand? Fixed(string t) => t switch
    {
        "mute" or "mute the sound" or "sesi kapat" or "sessize al" or "sesi kis tamamen" => new(VoiceKind.Mute, On: true),
        "unmute" or "sound on" or "sesi ac" or "sessizden cik" => new(VoiceKind.Mute, On: false),
        "play" or "pause" or "stop the music" or "pause the music" or "play music" or "resume" or "oynat" or "duraklat" or "durdur"
            or "muzigi durdur" or "muzigi baslat" or "muzigi duraklat" or "muzik cal" or "sarkiyi durdur" or "devam et" => new(VoiceKind.PlayPause),
        "next" or "next song" or "next track" or "skip" or "sonraki" or "sonraki sarki" or "siradaki sarki" or "sarkiyi gec" or "sarkiyi degistir" => new(VoiceKind.Next),
        "previous" or "previous song" or "previous track" or "onceki" or "onceki sarki" => new(VoiceKind.Previous),
        "dark mode" or "dark mode on" or "turn on dark mode" or "karanlik mod" or "koyu tema" or "koyu mod" or "karanlik modu ac" or "koyu temayi ac"
            or "koyu temaya gec" or "karanlik moda gec" => new(VoiceKind.Dark, On: true),
        "light mode" or "dark mode off" or "turn off dark mode" or "turn on light mode" or "acik tema" or "aydinlik mod" or "acik temaya gec"
            or "karanlik modu kapat" or "koyu temayi kapat" => new(VoiceKind.Dark, On: false),
        "hide the dock" or "auto hide on" or "turn on auto hide" or "dock'u gizle" or "docku gizle" or "otomatik gizlemeyi ac" => new(VoiceKind.AutoHide, On: true),
        "keep the dock" or "show the dock" or "auto hide off" or "turn off auto hide" or "dock'u goster" or "docku goster" or "otomatik gizlemeyi kapat" => new(VoiceKind.AutoHide, On: false),
        "settings" or "open settings" or "dockhub settings" or "open dockhub settings" or "ayarlar" or "ayarlari ac" or "dockhub ayarlari" or "dockhub ayarlarini ac" => new(VoiceKind.Settings),
        "control center" or "open control center" or "open the control center" or "kontrol merkezi" or "kontrol merkezini ac" => new(VoiceKind.ControlCenter),
        "notifications" or "show notifications" or "open notifications" or "bildirimler" or "bildirimleri ac" or "bildirimleri goster" => new(VoiceKind.Notifications),
        _ => null,
    };

    private static VoiceCommand? Volume(string t)
    {
        if (t is "volume up" or "louder" or "turn it up" or "turn up the volume" or "sesi yukselt" or "sesi artir" or "sesi biraz ac") return new(VoiceKind.ChangeVolume, Number: VolumeStep);
        if (t is "volume down" or "quieter" or "turn it down" or "turn down the volume" or "sesi kis" or "sesi azalt" or "sesi dusur" or "sesi biraz kis") return new(VoiceKind.ChangeVolume, Number: -VolumeStep);
        var words = t.Replace("%", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // Only a sentence made of these words and one number: "volume of a sphere 30" is a search.
        if (!words.Any(w => w is "volume" or "ses" or "sesi")) return null;
        int? number = null;
        foreach (string word in words)
        {
            if (word is "volume" or "ses" or "sesi" or "set" or "the" or "to" or "at" or "percent" or "yuzde" or "yap" or "ayarla" or "getir" or "seviyesi" or "seviyesini") continue;
            if (Number(word) is not { } n) return null;
            // "otuz bes", "thirty five": tens, then ones.
            if (number is { } before && (before % 10 != 0 || before == 0 || n is < 1 or > 9)) return null;
            number = (number ?? 0) + n;
        }
        return number is >= 0 and <= 100 ? new VoiceCommand(VoiceKind.SetVolume, Number: number.Value) : null;
    }

    private static readonly string[] Numbers =
    [
        "0:sifir,zero", "1:bir,one", "2:iki,two", "3:uc,three", "4:dort,four", "5:bes,five", "6:alti,six", "7:yedi,seven", "8:sekiz,eight", "9:dokuz,nine",
        "10:on,ten", "20:yirmi,twenty", "30:otuz,thirty", "40:kirk,forty", "50:elli,fifty", "60:altmis,sixty", "70:yetmis,seventy", "80:seksen,eighty",
        "90:doksan,ninety", "100:yuz,hundred",
    ];

    private static readonly Dictionary<string, int> NumberWords = Numbers
        .Select(line => line.Split(':'))
        .SelectMany(p => p[1].Split(',').Select(word => (word, int.Parse(p[0], CultureInfo.InvariantCulture))))
        .ToDictionary(p => p.word, p => p.Item2);

    private static int? Number(string word)
    {
        // "30'a", "50ye": the suffix after a number.
        int digits = word.TakeWhile(char.IsAsciiDigit).Count();
        if (digits is > 0 and <= 3 && word.Length - digits <= 4) return int.Parse(word.AsSpan(0, digits), CultureInfo.InvariantCulture);
        return NumberWords.TryGetValue(word.Split('\'')[0], out int n) ? n : null;
    }

    private static readonly (string Start, VoiceKind Kind)[] Starts =
    [
        ("switch to workspace ", VoiceKind.Workspace), ("workspace ", VoiceKind.Workspace),
        ("take a note ", VoiceKind.Note), ("note that ", VoiceKind.Note), ("note ", VoiceKind.Note), ("not al ", VoiceKind.Note),
        ("ask the assistant ", VoiceKind.Ask), ("ask ", VoiceKind.Ask), ("asistana sor ", VoiceKind.Ask), ("asistan ", VoiceKind.Ask),
        ("search for ", VoiceKind.Search), ("search ", VoiceKind.Search), ("find ", VoiceKind.Search), ("ara ", VoiceKind.Search),
        ("open ", VoiceKind.OpenApp), ("launch ", VoiceKind.OpenApp), ("start ", VoiceKind.OpenApp),
    ];

    private static readonly (string End, VoiceKind Kind)[] Ends =
    [
        (" calisma alanina gec", VoiceKind.Workspace), (" calisma alanini ac", VoiceKind.Workspace),
        (" uygulamasini ac", VoiceKind.OpenApp), (" programini ac", VoiceKind.OpenApp),
        (" ac", VoiceKind.OpenApp), (" baslat", VoiceKind.OpenApp), (" calistir", VoiceKind.OpenApp),
        (" ara", VoiceKind.Search), (" bul", VoiceKind.Search),
    ];

    private static VoiceCommand? WithWords(string text, string t)
    {
        // Folding keeps every character's place, so a match in the folded words cuts the spoken ones.
        foreach (var (start, kind) in Starts)
            if (t.StartsWith(start, StringComparison.Ordinal) && text[start.Length..].Trim() is { Length: > 0 } rest)
                return new VoiceCommand(kind, kind is VoiceKind.OpenApp or VoiceKind.Workspace ? NameOf(rest) : rest);
        foreach (var (end, kind) in Ends)
            if (t.EndsWith(end, StringComparison.Ordinal) && text[..^end.Length].Trim() is { Length: > 0 } rest)
                return new VoiceCommand(kind, kind is VoiceKind.OpenApp or VoiceKind.Workspace ? NameOf(rest) : rest);
        return null;
    }

    /// <summary>A name without its Turkish suffix ("Spotify'ı" is "Spotify").</summary>
    private static string NameOf(string name)
    {
        int mark = name.LastIndexOf('\'');
        return mark > 0 && name.Length - mark <= 5 && !name.EndsWith("'s", StringComparison.OrdinalIgnoreCase) ? name[..mark] : name;
    }

    private static string Clean(string? spoken) =>
        string.Join(' ', (spoken ?? "").Replace('’', '\'').Split(new[] { ' ', '\t', '\r', '\n', '\u00A0' }, StringSplitOptions.RemoveEmptyEntries)).Trim('.', ',', '!', '?', ' ');

    /// <summary>Lower case with Turkish letters as their plain ones, one character for one.</summary>
    internal static string Fold(string text) => string.Create(text.Length, text, (span, from) =>
    {
        for (int i = 0; i < from.Length; i++)
            span[i] = from[i] switch
            {
                'İ' or 'I' or 'ı' => 'i',
                'Ş' or 'ş' => 's',
                'Ğ' or 'ğ' => 'g',
                'Ü' or 'ü' => 'u',
                'Ö' or 'ö' => 'o',
                'Ç' or 'ç' => 'c',
                '-' => ' ',
                var c => char.ToLowerInvariant(c),
            };
    });
}
