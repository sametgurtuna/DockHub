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
/// Turns spoken words into something DockHub does. Turkish, English, German and Spanish sentences all work whatever the
/// language is set to. Only things that are easily taken back are done at once: words such as "shut down" are not commands and end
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
        "mute" or "mute the sound" or "sesi kapat" or "sessize al" or "sesi kis tamamen"
            or "stumm" or "ton aus" or "stummschalten" or "silencio" or "silenciar" or "quita el sonido" => new(VoiceKind.Mute, On: true),
        "unmute" or "sound on" or "sesi ac" or "sessizden cik" or "ton an" or "stummschaltung aus" or "activa el sonido" or "activar el sonido" => new(VoiceKind.Mute, On: false),
        "play" or "pause" or "stop the music" or "pause the music" or "play music" or "resume" or "oynat" or "duraklat" or "durdur"
            or "muzigi durdur" or "muzigi baslat" or "muzigi duraklat" or "muzik cal" or "sarkiyi durdur" or "devam et"
            or "wiedergabe" or "musik an" or "musik aus" or "musik abspielen" or "musik anhalten" or "reproducir" or "pausa" or "pon musica" or "para la musica" or "pausar la musica" => new(VoiceKind.PlayPause),
        "next" or "next song" or "next track" or "skip" or "sonraki" or "sonraki sarki" or "siradaki sarki" or "sarkiyi gec" or "sarkiyi degistir"
            or "weiter" or "nachstes lied" or "nachster titel" or "siguiente" or "siguiente cancion" or "cancion siguiente" => new(VoiceKind.Next),
        "previous" or "previous song" or "previous track" or "onceki" or "onceki sarki"
            or "zuruck" or "voriges lied" or "vorheriges lied" or "vorheriger titel" or "anterior" or "cancion anterior" => new(VoiceKind.Previous),
        "dark mode" or "dark mode on" or "turn on dark mode" or "karanlik mod" or "koyu tema" or "koyu mod" or "karanlik modu ac" or "koyu temayi ac"
            or "koyu temaya gec" or "karanlik moda gec"
            or "dunkler modus" or "dunkelmodus" or "dunkelmodus an" or "dunkles design" or "modo oscuro" or "activa el modo oscuro" or "activar el modo oscuro" => new(VoiceKind.Dark, On: true),
        "light mode" or "dark mode off" or "turn off dark mode" or "turn on light mode" or "acik tema" or "aydinlik mod" or "acik temaya gec"
            or "karanlik modu kapat" or "koyu temayi kapat"
            or "heller modus" or "hellmodus" or "dunkelmodus aus" or "helles design" or "modo claro" or "desactiva el modo oscuro" or "activa el modo claro" => new(VoiceKind.Dark, On: false),
        "hide the dock" or "auto hide on" or "turn on auto hide" or "dock'u gizle" or "docku gizle" or "otomatik gizlemeyi ac"
            or "dock ausblenden" or "oculta el dock" or "ocultar el dock" => new(VoiceKind.AutoHide, On: true),
        "keep the dock" or "show the dock" or "auto hide off" or "turn off auto hide" or "dock'u goster" or "docku goster" or "otomatik gizlemeyi kapat"
            or "dock einblenden" or "dock anzeigen" or "muestra el dock" or "mostrar el dock" => new(VoiceKind.AutoHide, On: false),
        "settings" or "open settings" or "dockhub settings" or "open dockhub settings" or "ayarlar" or "ayarlari ac" or "dockhub ayarlari" or "dockhub ayarlarini ac"
            or "einstellungen" or "einstellungen offnen" or "offne einstellungen" or "offne die einstellungen" or "ajustes" or "abre los ajustes" or "abrir ajustes" => new(VoiceKind.Settings),
        "control center" or "open control center" or "open the control center" or "kontrol merkezi" or "kontrol merkezini ac"
            or "kontrollzentrum" or "kontrollzentrum offnen" or "offne das kontrollzentrum" or "centro de control" or "abre el centro de control" => new(VoiceKind.ControlCenter),
        "notifications" or "show notifications" or "open notifications" or "bildirimler" or "bildirimleri ac" or "bildirimleri goster"
            or "benachrichtigungen" or "benachrichtigungen anzeigen" or "zeige benachrichtigungen" or "notificaciones" or "muestra las notificaciones" or "abre las notificaciones" => new(VoiceKind.Notifications),
        _ => null,
    };

    private static VoiceCommand? Volume(string t)
    {
        if (t is "volume up" or "louder" or "turn it up" or "turn up the volume" or "sesi yukselt" or "sesi artir" or "sesi biraz ac"
            or "lauter" or "mach lauter" or "sube el volumen" or "mas alto" or "subir el volumen") return new(VoiceKind.ChangeVolume, Number: VolumeStep);
        if (t is "volume down" or "quieter" or "turn it down" or "turn down the volume" or "sesi kis" or "sesi azalt" or "sesi dusur" or "sesi biraz kis"
            or "leiser" or "mach leiser" or "baja el volumen" or "mas bajo" or "bajar el volumen") return new(VoiceKind.ChangeVolume, Number: -VolumeStep);
        var words = t.Replace("%", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // Only a sentence made of these words and one number: "volume of a sphere 30" is a search.
        if (!words.Any(w => w is "volume" or "ses" or "sesi" or "lautstarke" or "volumen")) return null;
        int? number = null;
        foreach (string word in words)
        {
            if (word is "volume" or "ses" or "sesi" or "set" or "the" or "to" or "at" or "percent" or "yuzde" or "yap" or "ayarla" or "getir" or "seviyesi" or "seviyesini"
                or "lautstarke" or "auf" or "prozent" or "stelle" or "die" or "volumen" or "al" or "el" or "pon" or "por" or "ciento" or "a") continue;
            if (Number(word) is not { } n) return null;
            // "otuz bes", "thirty five": tens, then ones.
            if (number is { } before && (before % 10 != 0 || before == 0 || n is < 1 or > 9)) return null;
            number = (number ?? 0) + n;
        }
        return number is >= 0 and <= 100 ? new VoiceCommand(VoiceKind.SetVolume, Number: number.Value) : null;
    }

    private static readonly string[] Numbers =
    [
        "0:sifir,zero,null,cero", "1:bir,one,eins,uno", "2:iki,two,zwei,dos", "3:uc,three,drei,tres", "4:dort,four,vier,cuatro", "5:bes,five,funf,cinco", "6:alti,six,sechs,seis", "7:yedi,seven,sieben,siete", "8:sekiz,eight,acht,ocho", "9:dokuz,nine,neun,nueve",
        "10:on,ten,zehn,diez", "20:yirmi,twenty,zwanzig,veinte", "30:otuz,thirty,dreisig,treinta", "40:kirk,forty,vierzig,cuarenta", "50:elli,fifty,funfzig,cincuenta", "60:altmis,sixty,sechzig,sesenta", "70:yetmis,seventy,siebzig,setenta", "80:seksen,eighty,achtzig,ochenta",
        "90:doksan,ninety,neunzig,noventa", "100:yuz,hundred,hundert,cien",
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
        ("wechsle zum arbeitsbereich ", VoiceKind.Workspace), ("arbeitsbereich ", VoiceKind.Workspace),
        ("cambia al espacio de trabajo ", VoiceKind.Workspace), ("espacio de trabajo ", VoiceKind.Workspace),
        ("notiere ", VoiceKind.Note), ("notiz ", VoiceKind.Note), ("toma nota de ", VoiceKind.Note), ("anota ", VoiceKind.Note), ("nota ", VoiceKind.Note),
        ("frag den assistenten ", VoiceKind.Ask), ("pregunta al asistente ", VoiceKind.Ask),
        ("suche nach ", VoiceKind.Search), ("suche ", VoiceKind.Search), ("finde ", VoiceKind.Search), ("busca ", VoiceKind.Search), ("buscar ", VoiceKind.Search),
        ("offne ", VoiceKind.OpenApp), ("starte ", VoiceKind.OpenApp), ("abre ", VoiceKind.OpenApp), ("abrir ", VoiceKind.OpenApp), ("inicia ", VoiceKind.OpenApp),
        ("open ", VoiceKind.OpenApp), ("launch ", VoiceKind.OpenApp), ("start ", VoiceKind.OpenApp),
    ];

    private static readonly (string End, VoiceKind Kind)[] Ends =
    [
        (" calisma alanina gec", VoiceKind.Workspace), (" calisma alanini ac", VoiceKind.Workspace),
        (" uygulamasini ac", VoiceKind.OpenApp), (" programini ac", VoiceKind.OpenApp),
        (" ac", VoiceKind.OpenApp), (" baslat", VoiceKind.OpenApp), (" calistir", VoiceKind.OpenApp),
        (" offnen", VoiceKind.OpenApp), (" starten", VoiceKind.OpenApp),
        (" ara", VoiceKind.Search), (" bul", VoiceKind.Search), (" suchen", VoiceKind.Search),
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

    /// <summary>Lower case with Turkish, German and Spanish letters as their plain ones, one character for one.</summary>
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
                'ß' => 's',
                'Ä' or 'ä' or 'Á' or 'á' => 'a',
                'É' or 'é' => 'e',
                'Í' or 'í' => 'i',
                'Ó' or 'ó' => 'o',
                'Ú' or 'ú' => 'u',
                'Ñ' or 'ñ' => 'n',
                '-' => ' ',
                var c => char.ToLowerInvariant(c),
            };
    });
}
