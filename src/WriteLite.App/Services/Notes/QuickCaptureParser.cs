using System.Globalization;
using System.Text.RegularExpressions;

namespace WriteLite.Services.Notes;

/// <summary>What one line typed into «Быстрая запись» turns into.</summary>
public sealed record QuickCapture(
    NoteKind Kind,
    string Title,
    DateTimeOffset? Due,
    bool HasTime,
    string? Category,
    bool Pinned,
    IReadOnlyList<string> Items)
{
    /// <summary>A short human summary of what was recognised, for the preview under the field.</summary>
    public IReadOnlyList<string> Describe(DateTimeOffset now)
    {
        var parts = new List<string>
        {
            Kind switch
            {
                NoteKind.Task => "Задача",
                NoteKind.Checklist => Items.Count > 0 ? $"Список · {Items.Count} {RussianPlural.Form(Items.Count, "пункт", "пункта", "пунктов")}" : "Список",
                NoteKind.Event => "Событие",
                _ => "Заметка"
            }
        };

        if (Due is { } due)
        {
            parts.Add("⏰ " + QuickCaptureParser.FormatDue(due, HasTime, now));
        }

        if (!string.IsNullOrWhiteSpace(Category))
        {
            parts.Add("#" + Category);
        }

        if (Pinned)
        {
            parts.Add("📌 закреплено");
        }

        return parts;
    }
}

/// <summary>
/// Reads a note out of one line of ordinary Russian: dates, times, a tag, a list.
/// </summary>
/// <remarks>
/// <para>The point is to write a thing down in the time it takes to think it. «Позвонить маме
/// завтра в 18 #семья» becomes a task due tomorrow at six, tagged «семья»; «купить: молоко,
/// хлеб, яйца» becomes a checklist of three; a «!» pins it. Everything recognised is taken out
/// of the title, and anything not recognised stays in it — the parser never drops words it does
/// not understand.</para>
///
/// <para>Deliberately small and predictable rather than clever: relative days, weekdays, «через
/// N дней», numeric and spelled-out dates, a time after «в». Each rule is anchored on a word
/// boundary so «завтрак» is not «завтра».</para>
/// </remarks>
public static class QuickCaptureParser
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

    private static readonly string[] MonthsGenitive =
        ["января", "февраля", "марта", "апреля", "мая", "июня", "июля", "августа", "сентября", "октября", "ноября", "декабря"];

    private static readonly (string Pattern, DayOfWeek Day)[] Weekdays =
    [
        ("понедельник|пн", DayOfWeek.Monday),
        ("вторник|вт", DayOfWeek.Tuesday),
        ("сред[ау]|ср", DayOfWeek.Wednesday),
        ("четверг|чт", DayOfWeek.Thursday),
        ("пятниц[ау]|пт", DayOfWeek.Friday),
        ("суббот[ау]|сб", DayOfWeek.Saturday),
        ("воскресенье|вс", DayOfWeek.Sunday)
    ];

    private const string B = @"(?<![\p{L}\d])";   // word start
    private const string E = @"(?![\p{L}\d])";    // word end

    private static readonly Regex Tag = new(B + @"#([\p{L}\d_\-]{1,40})", RegexOptions.CultureInvariant);
    private static readonly Regex Time = new(B + @"в\s+(\d{1,2})(?:[:.](\d{2}))?(?:\s*(?:ч|час(?:а|ов)?)\.?)?" + E, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex BareTime = new(B + @"(\d{1,2}):(\d{2})" + E, RegexOptions.CultureInvariant);
    private static readonly Regex RelativeDay = new(B + @"(сегодня|завтра|послезавтра)" + E, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex InDays = new(B + @"через\s+(\d{1,3}|одну|один|два|две|три|неделю|месяц)\s*(дн(?:я|ей|ь)|недел[июь]|месяц(?:а|ев)?)?" + E, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex NumericDate = new(B + @"(\d{1,2})\.(\d{1,2})(?:\.(\d{2,4}))?" + E, RegexOptions.CultureInvariant);
    private static readonly Regex SpelledDate = new(B + @"(\d{1,2})\s+(" + string.Join("|", MonthsGenitive) + @")(?:\s+(\d{4}))?" + E, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Weekday = new(B + @"(?:во?\s+)?(" + string.Join("|", Weekdays.Select(day => day.Pattern)) + ")" + E, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ListHead = new(@"^\s*\[\s?\]\s*", RegexOptions.CultureInvariant);

    public static QuickCapture Parse(string? input, DateTimeOffset now)
    {
        var text = (input ?? string.Empty).Trim();
        var kind = NoteKind.Note;
        var pinned = false;
        string? category = null;
        DateTimeOffset? date = null;
        int? hour = null;
        var minute = 0;
        var items = new List<string>();

        // «!» at either end pins it.
        if (text.StartsWith('!') || text.EndsWith('!'))
        {
            pinned = true;
            text = text.Trim('!', ' ');
        }

        // «[] купить хлеб» or «купить: молоко, хлеб, яйца» — a list.
        if (ListHead.IsMatch(text))
        {
            kind = NoteKind.Checklist;
            text = ListHead.Replace(text, string.Empty);
        }

        var tag = Tag.Match(text);
        if (tag.Success)
        {
            category = tag.Groups[1].Value.ToLower(Russian);
            text = Remove(text, tag);
        }

        var time = Time.Match(text);
        if (time.Success && int.Parse(time.Groups[1].Value) is var h and <= 23)
        {
            hour = h;
            minute = time.Groups[2].Success ? Math.Min(59, int.Parse(time.Groups[2].Value)) : 0;
            text = Remove(text, time);
        }
        else if (BareTime.Match(text) is { Success: true } bare && int.Parse(bare.Groups[1].Value) <= 23)
        {
            hour = int.Parse(bare.Groups[1].Value);
            minute = Math.Min(59, int.Parse(bare.Groups[2].Value));
            text = Remove(text, bare);
        }

        var today = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, now.Offset);

        if (RelativeDay.Match(text) is { Success: true } relative)
        {
            date = relative.Groups[1].Value.ToLower(Russian) switch
            {
                "завтра" => today.AddDays(1),
                "послезавтра" => today.AddDays(2),
                _ => today
            };
            text = Remove(text, relative);
        }
        else if (InDays.Match(text) is { Success: true } inDays)
        {
            var amount = inDays.Groups[1].Value.ToLower(Russian) switch
            {
                "одну" or "один" => 1,
                "два" or "две" => 2,
                "три" => 3,
                "неделю" => 7,
                "месяц" => 30,
                var digits => int.TryParse(digits, out var n) ? n : 1
            };

            var unit = inDays.Groups[2].Value.ToLower(Russian);
            if (unit.StartsWith("недел", StringComparison.Ordinal)) amount *= 7;
            if (unit.StartsWith("месяц", StringComparison.Ordinal)) amount *= 30;
            date = today.AddDays(amount);
            text = Remove(text, inDays);
        }
        else if (SpelledDate.Match(text) is { Success: true } spelled)
        {
            var month = Array.IndexOf(MonthsGenitive, spelled.Groups[2].Value.ToLower(Russian)) + 1;
            var year = spelled.Groups[3].Success ? int.Parse(spelled.Groups[3].Value) : now.Year;
            date = SafeDate(year, month, int.Parse(spelled.Groups[1].Value), now, rollForward: !spelled.Groups[3].Success);
            if (date is not null) text = Remove(text, spelled);
        }
        else if (NumericDate.Match(text) is { Success: true } numeric)
        {
            var year = numeric.Groups[3].Success ? int.Parse(numeric.Groups[3].Value) : now.Year;
            if (year < 100) year += 2000;
            date = SafeDate(year, int.Parse(numeric.Groups[2].Value), int.Parse(numeric.Groups[1].Value), now, rollForward: !numeric.Groups[3].Success);
            if (date is not null) text = Remove(text, numeric);
        }
        else if (Weekday.Match(text) is { Success: true } weekday)
        {
            var word = weekday.Groups[1].Value.ToLower(Russian);
            var target = Weekdays.First(day => Regex.IsMatch(word, "^(" + day.Pattern + ")$")).Day;
            var ahead = ((int)target - (int)today.DayOfWeek + 7) % 7;
            date = today.AddDays(ahead == 0 ? 7 : ahead);
            text = Remove(text, weekday);
        }

        // A time with no day means today, or tomorrow if that time has already passed.
        if (hour is not null && date is null)
        {
            date = today;
            if (today.AddHours(hour.Value).AddMinutes(minute) <= now)
            {
                date = today.AddDays(1);
            }
        }

        DateTimeOffset? due = date is { } day && hour is { } at ? day.AddHours(at).AddMinutes(minute) : date;

        // «Купить: молоко, хлеб, яйца» — a title and the items after the colon.
        var colon = text.IndexOf(':');
        if (colon > 0 && colon < text.Length - 1)
        {
            var tail = text[(colon + 1)..];
            var pieces = tail.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (pieces.Length >= 2)
            {
                kind = NoteKind.Checklist;
                items.AddRange(pieces.Where(piece => piece.Length > 0));
                text = text[..colon];
            }
        }

        if (kind == NoteKind.Note && due is not null)
        {
            kind = NoteKind.Task;
        }

        var title = Regex.Replace(text, @"\s{2,}", " ").Trim(' ', ',', ';', '—', '-', '.');
        title = Regex.Replace(title, @"\s+([,.;:!?])", "$1");
        if (title.Length > 0)
        {
            title = char.ToUpper(title[0], Russian) + title[1..];
        }

        return new QuickCapture(kind, title, due, hour is not null, category, pinned, items);
    }

    public static string FormatDue(DateTimeOffset due, bool hasTime, DateTimeOffset now)
    {
        var days = (due.Date - now.Date).Days;
        var day = days switch
        {
            0 => "сегодня",
            1 => "завтра",
            2 => "послезавтра",
            > 2 and < 7 => due.ToString("dddd", Russian),
            _ => due.ToString(due.Year == now.Year ? "d MMMM" : "d MMMM yyyy", Russian)
        };

        return hasTime ? $"{day}, {due:HH:mm}" : day;
    }

    private static DateTimeOffset? SafeDate(int year, int month, int day, DateTimeOffset now, bool rollForward)
    {
        if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(Math.Clamp(year, 1, 9999), month))
        {
            return null;
        }

        var date = new DateTimeOffset(year, month, day, 0, 0, 0, now.Offset);

        // «12 марта» typed in December means next March.
        if (rollForward && date.Date < now.Date)
        {
            date = date.AddYears(1);
        }

        return date;
    }

    private static string Remove(string text, Match match) =>
        text.Remove(match.Index, match.Length).Insert(match.Index, " ");
}
