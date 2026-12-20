namespace DockHub.Core.Start;

/// <summary>
/// Emoji by name in the Start menu: ":" then a word ("" lists the common ones), in English or Turkish. Enter copies it.
/// </summary>
public static class Emojis
{
    public const char Prefix = ':';

    private static readonly (string Emoji, string Words)[] All =
    [
        ("😀", "grin smile happy gülen mutlu"), ("😂", "joy laugh tears lol gülmek kahkaha"), ("🙂", "smile slight gülümseme"),
        ("😉", "wink göz kırpma"), ("😍", "love heart eyes aşık kalp göz"), ("😘", "kiss öpücük"), ("😎", "cool sunglasses havalı gözlük"),
        ("🤔", "thinking hmm düşünen"), ("😅", "sweat smile phew terleyen"), ("😭", "cry sob ağlamak"), ("😢", "sad tear üzgün"),
        ("😡", "angry mad kızgın sinirli"), ("😱", "scream shock korku şok"), ("😴", "sleep tired uyku yorgun"), ("🤯", "mind blown şaşkın"),
        ("🥳", "party celebrate parti kutlama"), ("😇", "angel innocent melek"), ("🙃", "upside down ters"), ("😬", "grimace awkward gergin"),
        ("🤗", "hug sarılma"), ("🤩", "star struck yıldız hayran"), ("😏", "smirk sırıtma"), ("🙄", "eye roll göz devirme"),
        ("👍", "thumbs up like ok yes beğen tamam evet"), ("👎", "thumbs down dislike no beğenme hayır"), ("👏", "clap alkış"),
        ("🙏", "pray please thanks dua lütfen teşekkür"), ("👋", "wave hello bye merhaba selam el sallama"), ("💪", "strong muscle güçlü kas"),
        ("👌", "ok perfect mükemmel"), ("✌️", "victory peace zafer barış"), ("🤝", "handshake deal anlaşma tokalaşma"), ("👀", "eyes look gözler bakmak"),
        ("❤️", "heart love red kalp aşk kırmızı"), ("💔", "broken heart kırık kalp"), ("💯", "hundred perfect yüz"), ("🔥", "fire hot lit ateş sıcak"),
        ("✨", "sparkles shine parıltı"), ("⭐", "star yıldız"), ("🎉", "tada party celebrate konfeti kutlama"), ("🎂", "cake birthday pasta doğum günü"),
        ("🎁", "gift present hediye"), ("✅", "check done yes tamam onay"), ("❌", "cross no wrong yanlış hayır"), ("⚠️", "warning uyarı"),
        ("❓", "question soru"), ("❗", "exclamation ünlem"), ("💡", "idea bulb fikir ampul"), ("📌", "pin iğne"), ("📎", "paperclip ataç"),
        ("📅", "calendar date takvim tarih"), ("⏰", "alarm clock saat"), ("☕", "coffee kahve"), ("🍕", "pizza"), ("🍔", "burger hamburger"),
        ("🍺", "beer bira"), ("🍰", "cake pasta tatlı"), ("🍎", "apple elma"), ("🚀", "rocket launch roket"), ("✈️", "plane travel uçak seyahat"),
        ("🚗", "car araba"), ("🏠", "home house ev"), ("💻", "laptop computer bilgisayar"), ("📱", "phone mobile telefon"),
        ("🎵", "music note müzik"), ("🎮", "game controller oyun"), ("⚽", "football soccer futbol top"), ("🏆", "trophy win kupa kazanmak"),
        ("📷", "camera photo kamera fotoğraf"), ("📚", "books study kitap ders"), ("✏️", "pencil write kalem yazmak"), ("💰", "money bag para"),
        ("💸", "money spend para harcamak"), ("📈", "chart up growth grafik artış"), ("📉", "chart down düşüş"), ("🐛", "bug böcek hata"),
        ("🐶", "dog köpek"), ("🐱", "cat kedi"), ("🌙", "moon night ay gece"), ("☀️", "sun sunny güneş"), ("🌧️", "rain yağmur"),
        ("❄️", "snow cold kar soğuk"), ("🌈", "rainbow gökkuşağı"), ("🌹", "rose flower gül çiçek"), ("🍀", "luck clover şans yonca"),
        ("🇹🇷", "turkey türkiye bayrak flag"), ("🤖", "robot bot"), ("👻", "ghost hayalet"), ("💀", "skull dead kafatası"), ("🤡", "clown palyaço"),
        ("🙈", "see no evil monkey maymun utanmak"), ("💤", "zzz sleep uyku"), ("🧠", "brain beyin"), ("👑", "crown king taç kral"),
    ];

    /// <summary>The emoji whose words start with every word typed, the best first; the first ones when nothing is typed.</summary>
    public static IReadOnlyList<(string Emoji, string Name)> Find(string query, int count = 8)
    {
        var words = query.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return All.Where(e => words.All(w => e.Words.Split(' ').Any(x => x.StartsWith(w, StringComparison.Ordinal))))
            .OrderBy(e => words.Length == 0 ? 0 : e.Words.Split(' ').TakeWhile(x => !x.StartsWith(words[0], StringComparison.Ordinal)).Count())
            .Take(count)
            .Select(e => (e.Emoji, e.Words.Split(' ')[0]))
            .ToList();
    }
}

/// <summary>Quick notes: "note: text" (or "not: …") in the Start menu adds a line to DockHub's notes file.</summary>
public static class QuickNote
{
    private static readonly string[] Prefixes = ["note:", "not:"];

    /// <summary>The note in a typed line; null when the line isn't one (or is empty).</summary>
    public static string? From(string query)
    {
        string q = query.TrimStart();
        foreach (string prefix in Prefixes)
            if (q.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && q[prefix.Length..].Trim() is { Length: > 0 } text)
                return text;
        return null;
    }

    /// <summary>The line written to the notes file: the time and the text.</summary>
    public static string Line(string text, DateTime at) => $"- {at:yyyy-MM-dd HH:mm} {text.ReplaceLineEndings(" ")}";
}
