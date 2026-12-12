using System.Text;
using System.Text.RegularExpressions;

namespace CustomDock.Core;

public enum QuickEntryKind
{
    Todo,
    Note,
}

/// <summary>
/// What "todo ..." or "not ..." typed in the launcher becomes: the text, and for a task the due date and time read
/// from it. <see cref="HasTime"/> means a reminder is set at <see cref="Due"/>.
/// </summary>
public sealed record QuickEntry(QuickEntryKind Kind, string Text, DateTime? Due, bool HasTime);

/// <summary>
/// Reads quick tasks and notes, with dates in Turkish and English: today, tomorrow, the day after, weekdays, "in 2
/// hours", "2 saat sonra", parts of the day (morning, evening, akşam), times (18:00, 6pm, saat 6) and dates (24.12,
/// 24 Aralık, Dec 24). Turkish letters may be typed without their marks (yarin, aksam, carsamba).
/// </summary>
public static class QuickEntryParser
{
    private static readonly string[] TodoWords = { "todo", "task", "görev", "gorev", "yapılacak", "yapilacak", "aufgabe", "tarea" };
    private static readonly string[] NoteWords = { "not", "note", "notiz", "nota" };

    /// <summary>A quick entry, or null when the text doesn't start with one of the words (and something after it).</summary>
    public static QuickEntry? Parse(string input, DateTime now)
    {
        input = input.Trim();
        int space = input.IndexOf(' ');
        if (space <= 0) return null;
        string word = Fold(input[..space]);
        string rest = input[(space + 1)..].Trim();
        if (rest.Length == 0) return null;
        if (NoteWords.Any(w => Fold(w) == word)) return new QuickEntry(QuickEntryKind.Note, rest, null, false);
        if (!TodoWords.Any(w => Fold(w) == word)) return null;
        var (text, due, hasTime) = ExtractDate(rest, now);
        return new QuickEntry(QuickEntryKind.Todo, text.Length > 0 ? text : rest, due, hasTime);
    }

    // ------------------------------------------------------------------ Dates

    private static readonly (string Pattern, int Month)[] Months =
    {
        ("ocak|january|jan|januar|enero", 1), ("şubat|february|feb|februar|febrero", 2), ("mart|march|mar|märz|marzo", 3),
        ("nisan|april|apr|abril", 4), ("mayıs|may|mai|mayo", 5), ("haziran|june|jun|juni|junio", 6),
        ("temmuz|july|jul|juli|julio", 7), ("ağustos|august|aug|agosto", 8), ("eylül|september|sept|sep|septiembre", 9),
        ("ekim|october|oct|oktober|octubre", 10), ("kasım|november|nov|noviembre", 11), ("aralık|december|dec|dezember|diciembre", 12),
    };

    private static readonly (string Pattern, DayOfWeek Day)[] Weekdays =
    {
        ("pazartesi|monday|mon", DayOfWeek.Monday), ("salı|tuesday|tue|tues", DayOfWeek.Tuesday),
        ("çarşamba|wednesday|wed", DayOfWeek.Wednesday), ("perşembe|thursday|thu|thurs", DayOfWeek.Thursday),
        ("cumartesi|saturday|sat", DayOfWeek.Saturday), ("cuma|friday|fri", DayOfWeek.Friday), ("pazar|sunday|sun", DayOfWeek.Sunday),
    };

    /// <summary>Parts of the day and the hour they stand for; the evening ones turn "8" into 20:00.</summary>
    private static readonly (string Pattern, int Hour, bool Afternoon)[] DayParts =
    {
        ("öğleden sonra|afternoon", 15, true), ("sabah|morning", 9, false), ("öğlen|öğle|noon|midday", 12, true),
        ("akşam|evening|tonight", 19, true), ("gece|night", 22, true),
    };

    private const string Suffix = @"(?:'?(?:de|da|te|ta|den|dan|ten|tan))?";

    /// <summary>The text with the date taken out, the due date (time of day only when one was given) and whether it has a time.</summary>
    public static (string Text, DateTime? Due, bool HasTime) ExtractDate(string text, DateTime now)
    {
        string folded = Fold(text);
        var taken = new bool[text.Length];
        DateTime? date = null;
        int? hour = null, minute = null;
        bool afternoon = false;
        DateTime? relative = null;

        // Finds a whole-word match not overlapping an earlier one (and accepted by the check), and marks it taken.
        Match Take(string pattern, Func<Match, bool>? accept = null)
        {
            var regex = new Regex(@"(?<![\p{L}\d])(?:" + Fold(pattern) + @")(?![\p{L}\d])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            for (var m = regex.Match(folded); m.Success; m = m.NextMatch())
            {
                bool free = true;
                for (int i = m.Index; i < m.Index + m.Length && free; i++) free = !taken[i];
                if (!free || accept?.Invoke(m) == false) continue;
                for (int i = m.Index; i < m.Index + m.Length; i++) taken[i] = true;
                return m;
            }
            return Match.Empty;
        }

        // "in 2 hours", "2 saat sonra", "in 3 days" (a bare "2 saat" is not a time).
        var rel = Take(@"(?:in\s+)?(\d{1,3})\s*(saat|sa|hours?|hrs?|h|dakika|dk|minutes?|mins?|gün|days?|hafta|weeks?)(?:\s+sonra|\s+later)?",
            m => m.Value.StartsWith("in", StringComparison.Ordinal) || Regex.IsMatch(m.Value, @"sonra|later"));
        if (rel.Success)
        {
            int n = int.Parse(rel.Groups[1].Value);
            string unit = rel.Groups[2].Value;
            if (unit.StartsWith("dk", StringComparison.Ordinal) || unit.StartsWith("dakika", StringComparison.Ordinal) || unit.StartsWith('m')) relative = now.AddMinutes(n);
            else if (unit.StartsWith("haf", StringComparison.Ordinal) || unit.StartsWith('w')) date = now.Date.AddDays(7 * n);
            else if (unit.StartsWith('s') || unit.StartsWith('h')) relative = now.AddHours(n);
            else date = now.Date.AddDays(n);
        }

        // Days by name.
        if (Take(@"öbür\s*gün|ertesi\s*gün|yarından\s+sonra|day\s+after\s+tomorrow" + Suffix).Success) date = now.Date.AddDays(2);
        else if (Take(@"yarın" + Suffix + @"|tomorrow").Success) date = now.Date.AddDays(1);
        else if (Take(@"bugün|today").Success) date = now.Date;
        foreach (var (pattern, day) in Weekdays)
        {
            if (date is not null) break;
            var m = Take(@"(?:next\s+|on\s+|gelecek\s+|haftaya\s+)?(?:" + pattern + @")(?:\s+günü)?" + Suffix);
            if (!m.Success) continue;
            // The coming one: said on the day itself, next week's.
            int ahead = ((int)day - (int)now.DayOfWeek + 7) % 7;
            date = now.Date.AddDays(ahead == 0 ? 7 : ahead);
        }

        // Dates: 24.12(.2026), 24/12, 24 aralık (2026), dec 24.
        if (date is null && Take(@"(\d{1,2})[./](\d{1,2})(?:[./](\d{2,4}))?" + Suffix,
                m => Day(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, now) is not null) is { Success: true } numeric)
            date = Day(numeric.Groups[1].Value, numeric.Groups[2].Value, numeric.Groups[3].Value, now);
        foreach (var (pattern, month) in Months)
        {
            if (date is not null) break;
            bool Valid(Match m) => Day(m.Groups[1].Value, month.ToString(), m.Groups[2].Value, now) is not null;
            var m = Take(@"(\d{1,2})\s*(?:" + pattern + @")(?:\s+(\d{4}))?" + Suffix, Valid);
            if (!m.Success) m = Take(@"(?:" + pattern + @")\s+(\d{1,2})(?:st|nd|rd|th)?(?:,?\s+(\d{4}))?", Valid);
            if (m.Success) date = Day(m.Groups[1].Value, month.ToString(), m.Groups[2].Value, now);
        }

        // Times: 18:30, 6pm, 6:30 pm, saat 6, at 6, 18'de.
        var clock = Take(@"(?:saat\s+|at\s+)?(\d{1,2})[:.](\d{2})\s*(am|pm)?" + Suffix,
            m => int.Parse(m.Groups[1].Value) <= 23 && int.Parse(m.Groups[2].Value) <= 59);
        if (clock.Success)
        {
            hour = int.Parse(clock.Groups[1].Value);
            minute = int.Parse(clock.Groups[2].Value);
            if (clock.Groups[3].Value == "pm" && hour < 12) hour += 12;
            if (clock.Groups[3].Value == "am" && hour == 12) hour = 0;
        }
        else
        {
            var ampm = Take(@"(?:at\s+)?(\d{1,2})\s*(am|pm)", m => int.Parse(m.Groups[1].Value) is >= 1 and <= 12);
            var bare = ampm.Success ? ampm : Take(@"(?:saat|at)\s+(\d{1,2})" + Suffix, m => int.Parse(m.Groups[1].Value) <= 23);
            if (bare.Success)
            {
                hour = int.Parse(bare.Groups[1].Value);
                minute = 0;
                if (bare.Groups.Count > 2 && bare.Groups[2].Value == "pm" && hour < 12) hour += 12;
                if (bare.Groups.Count > 2 && bare.Groups[2].Value == "am" && hour == 12) hour = 0;
            }
        }
        bool night = false;
        foreach (var (pattern, partHour, late) in DayParts)
        {
            var m = Take(@"(?:" + pattern + @")(?:\s+(\d{1,2}))?" + Suffix, m => !m.Groups[1].Success || int.Parse(m.Groups[1].Value) <= 23);
            if (!m.Success) continue;
            afternoon = late;
            night = partHour == 22;
            if (m.Groups[1].Success && hour is null)
            {
                hour = int.Parse(m.Groups[1].Value);
                minute = 0;
            }
            hour ??= partHour;
            minute ??= 0;
            break;
        }
        // "akşam 8" is 20:00; "gece 2" stays 02:00.
        if (afternoon && hour is < 12 and >= 1 && !(night && hour < 5)) hour += 12;

        string rest = Remaining(text, taken);
        if (relative is { } r) return (rest, r.AddSeconds(-r.Second).AddMilliseconds(-r.Millisecond), true);
        if (hour is { } h)
        {
            var due = (date ?? now.Date).AddHours(h).AddMinutes(minute ?? 0);
            // A time already past today means the same time tomorrow.
            if (date is null && due <= now) due = due.AddDays(1);
            return (rest, due, true);
        }
        return (rest, date, false);
    }

    private static DateTime? Day(string day, string month, string year, DateTime now)
    {
        int d = int.Parse(day), m = int.Parse(month);
        int y = year.Length == 0 ? now.Year : year.Length == 2 ? 2000 + int.Parse(year) : int.Parse(year);
        if (m is < 1 or > 12 || d < 1 || d > DateTime.DaysInMonth(y, m)) return null;
        var date = new DateTime(y, m, d);
        // A day already past this year, given without a year, is next year's.
        if (year.Length == 0 && date < now.Date) date = date.AddYears(1);
        return date;
    }

    /// <summary>What is left of the text: words not taken by the date, without dangling "at", "on" or "saat".</summary>
    private static string Remaining(string text, bool[] taken)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < text.Length; i++) sb.Append(taken[i] ? ' ' : text[i]);
        string rest = Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
        rest = Regex.Replace(rest, @"(?:^|\s)(?:at|on|by|saat|günü|da|de|için|for)$", "", RegexOptions.IgnoreCase).Trim();
        return rest.Trim(' ', ',', '.', '-', ';', ':');
    }

    /// <summary>
    /// Lower case with Turkish letters folded to plain ones (ı, ş, ç, ğ, ü, ö and İ), keeping the length so matches
    /// line up with the original text.
    /// </summary>
    public static string Fold(string text)
    {
        var chars = new char[text.Length];
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i] == 'İ' ? 'i' : char.ToLowerInvariant(text[i]);
            chars[i] = c switch { 'ı' => 'i', 'ş' => 's', 'ç' => 'c', 'ğ' => 'g', 'ü' => 'u', 'ö' => 'o', 'ä' => 'a', _ => c };
        }
        return new string(chars);
    }
}
