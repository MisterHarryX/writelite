using System.Text.RegularExpressions;

namespace WriteLite.Services.Ai;

/// <summary>
/// Decides whether a rewrite the local model proposed still says what the author said, and
/// how well it did the job it was asked to do.
/// </summary>
/// <remarks>
/// <para>The shipped WriteAI is a half-billion-parameter model. Measured on chat messages in
/// December 2026, about a third of its rewrites changed the meaning: «вчера» became
/// «сегодня», «скинь» became «скачай», «без тебя» became «без меня», a question was answered
/// instead of rewritten («Уважаемый читатель, я не могу предоставить…»), a stray Chinese
/// word appeared mid-sentence. A person pasting that into a chat is worse off than with no
/// feature at all.</para>
///
/// <para>So every answer is judged before it is shown. The checks are deliberately about
/// facts, not taste: dates, numbers and names kept; no new negation; no person the author
/// did not mention; a question stays a question; most of the author's words survive and few
/// words are invented. An answer that fails is never shown — the action says it could not
/// do the job without changing the meaning instead.</para>
/// </remarks>
public static partial class RewriteJudge
{
    /// <summary>Minimum share of the author's words kept, and maximum share of invented words.</summary>
    private static (double Coverage, double Novelty) Limits(RewriteOperation operation) => operation switch
    {
        RewriteOperation.Shorten => (0.35, 0.30),
        RewriteOperation.Simplify => (0.45, 0.45),
        RewriteOperation.Formal or RewriteOperation.Casual => (0.50, 0.38),
        RewriteOperation.Rewrite => (0.35, 0.65),
        _ => (0.60, 0.35)
    };

    private static readonly HashSet<string> Stop = new(
        ("и в во не на я ты он она мы вы они а но что как это то с со к ко у о об от до по за из же ли бы так " +
         "все всё его её их мне меня тебе тебя нам нас вам вас для при если или да нет уже ещё еще там тут вот " +
         "был была были быть есть").Split(' '),
        StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> Pronouns = BuildPronouns();

    private static readonly string[] SecondPersonPlural = ["вы", "вас", "вам", "вами"];

    /// <summary>Courtesy words a formal rewrite may legitimately bring in.</summary>
    private static readonly HashSet<string> Courtesy = new(
        "пожалуйста прошу просим могли можете сможете коллеги".Split(' ').Select(Stem),
        StringComparer.Ordinal);

    /// <summary>How an answer a small model gives instead of doing the task begins.</summary>
    private static readonly string[] Openers =
    [
        "вот ", "вот:", "уважаем", "конечно", "ответ", "результат", "текст:", "вариант", "упрощ", "официальн",
        "сокращ", "улучш", "я не могу", "к сожалению, я не могу", "извините, но", "переписанн", "исправленн"
    ];

    /// <summary>
    /// A score for an acceptable answer — higher is better — or null when the answer must not
    /// be shown. <paramref name="reason"/> says why, for the log.
    /// </summary>
    public static double? Score(RewriteOperation operation, string original, string answer, out string reason)
    {
        reason = "ok";
        original = original.Trim();
        answer = answer.Trim();

        if (answer.Length == 0)
        {
            reason = "empty";
            return null;
        }

        var lowerAnswer = answer.ToLowerInvariant();
        var lowerOriginal = original.ToLowerInvariant();
        if (Openers.Any(opener => lowerAnswer.StartsWith(opener, StringComparison.Ordinal)
                                  && !lowerOriginal.StartsWith(opener, StringComparison.Ordinal)))
        {
            reason = "opener";
            return null;
        }

        if (answer.Any(ch => char.IsLetter(ch) && !IsCyrillicOrLatin(ch)))
        {
            reason = "script";
            return null;
        }

        if (answer.Contains('\n') && !original.Contains('\n'))
        {
            reason = "newline";
            return null;
        }

        var invented = PronounsOf(answer, extraAllowed: null)
            .Except(PronounsOf(original, operation is RewriteOperation.Formal ? SecondPersonPlural : null))
            .ToList();
        if (invented.Count > 0)
        {
            reason = "pronoun " + string.Join(",", invented);
            return null;
        }

        if (Thanks().IsMatch(answer) && !Thanks().IsMatch(original))
        {
            // «Спасибо за поддержку!» the author never said.
            reason = "thanks";
            return null;
        }

        if (SwappedAddressee(original, answer))
        {
            reason = "addressee";
            return null;
        }

        if (Negations().Count(answer) > Negations().Count(original)
            || (Negations().IsMatch(original) && !Negations().IsMatch(answer)))
        {
            reason = "negation";
            return null;
        }

        if (original.Contains('?') && !answer.Contains('?'))
        {
            reason = "question";
            return null;
        }

        var answerStems = Words().Matches(answer).Select(match => Stem(match.Value)).ToHashSet(StringComparer.Ordinal);

        if (SwappedOpposite(original, answer) is { } swap)
        {
            reason = "opposite " + swap;
            return null;
        }

        if (LostRequest(original, answer) is { } request)
        {
            reason = "request " + request;
            return null;
        }
        var lost = KeyStems(original).Where(key => !answerStems.Contains(key)).ToList();
        if (lost.Count > 0)
        {
            reason = "lost " + string.Join(",", lost);
            return null;
        }

        var before = ContentStems(original);
        var after = ContentStems(answer);
        if (before.Count == 0)
        {
            reason = "no-content";
            return null;
        }

        var coverage = (double)before.Count(after.Contains) / before.Count;
        var novelty = after.Count == 0
            ? 0
            : (double)after.Count(stem => !before.Contains(stem) && !Courtesy.Contains(stem)) / after.Count;

        var (minCoverage, maxNovelty) = Limits(operation);
        if (coverage < minCoverage)
        {
            reason = $"coverage {coverage:0.00}";
            return null;
        }

        if (novelty > maxNovelty)
        {
            reason = $"novelty {novelty:0.00}";
            return null;
        }

        var same = string.Equals(Squash(original), Squash(answer), StringComparison.Ordinal);
        double bonus;
        switch (operation)
        {
            case RewriteOperation.Shorten:
                if (answer.Length > original.Length * 0.9)
                {
                    reason = "not-shorter";
                    return null;
                }

                bonus = 1 - (double)answer.Length / original.Length;
                break;
            case RewriteOperation.Simplify:
                if (answer.Length > original.Length * 1.1)
                {
                    reason = "longer";
                    return null;
                }

                bonus = 0.3 * (1 - (double)answer.Length / original.Length);
                break;
            case RewriteOperation.Formal:
            case RewriteOperation.Casual:
            case RewriteOperation.Rewrite:
                if (same)
                {
                    reason = "same";
                    return null;
                }

                bonus = 0.2 * after.Count(Courtesy.Contains);
                break;
            default:
                bonus = same ? -0.2 : 0;
                break;
        }

        reason = $"ok coverage={coverage:0.00} novelty={novelty:0.00}";
        return coverage - novelty + bonus;
    }

    private static readonly string[] FirstPersonObjects = ["меня", "мне", "мной"];

    /// <summary>
    /// «без тебя я бы не справился» → «без меня не справлюсь»: the person thanked became the
    /// speaker. Caught narrowly — the reader disappears and a «меня/мне» appears in their place.
    /// </summary>
    private static bool SwappedAddressee(string original, string answer)
    {
        static bool Addresses(string text) => Words().Matches(text)
            .Any(match => Pronouns.TryGetValue(match.Value.ToLowerInvariant(), out var group) && group is "2s" or "2p");
        static int Objects(string text) => Words().Matches(text)
            .Count(match => FirstPersonObjects.Contains(match.Value.ToLowerInvariant()));

        return Addresses(original) && !Addresses(answer) && Objects(answer) > Objects(original);
    }

    /// <summary>Words whose swap turns a sentence into its opposite: «до четверга» → «после четверга».</summary>
    private static readonly (string A, string B)[] Opposites =
    [
        ("до", "после"), ("раньше", "позже"), ("больше", "меньше"), ("можно", "нельзя"), ("всегда", "никогда"),
        ("согласен", "против")
    ];

    private static string? SwappedOpposite(string original, string answer)
    {
        var before = WordSet(original);
        var after = WordSet(answer);
        foreach (var (a, b) in Opposites)
        {
            if ((before.Contains(a) && !before.Contains(b) && after.Contains(b) && !after.Contains(a))
                || (before.Contains(b) && !before.Contains(a) && after.Contains(a) && !after.Contains(b)))
            {
                return a + "/" + b;
            }
        }

        return null;
    }

    /// <summary>
    /// What the author asks the reader to do. «Скинь файлы» shortened to «обсудили файлы» keeps
    /// most of the words and loses the whole point, so a request must survive — as itself or
    /// as a verb that asks for the same thing («скинь» → «пришлите»).
    /// </summary>
    private static readonly string[][] RequestGroups =
    [
        ["скин", "кин", "присл", "пришл", "отпра", "отправ", "перес", "переш", "дай", "дайт", "предо"],
        ["посмо", "глян", "прове", "взгля", "почит", "прочи", "озна"],
        ["напиш", "ответ", "сообщ", "отпиш", "черкн"],
        ["позво", "набер", "созво", "звякн"],
        ["скажи", "скажит", "сообщ", "расск", "подск"],
        ["приди", "прийд", "приход", "подой", "загля"],
        ["сдела", "выпол", "подго", "сдел"]
    ];

    private static string? LostRequest(string original, string answer)
    {
        var answerWords = WordSet(answer);
        foreach (var word in WordSet(original))
        {
            if (!Imperative().IsMatch(word))
            {
                continue;
            }

            var group = RequestGroups.FirstOrDefault(prefixes => prefixes.Any(prefix => word.StartsWith(prefix, StringComparison.Ordinal)));
            if (group is null)
            {
                continue;
            }

            if (!answerWords.Any(candidate => group.Any(prefix => candidate.StartsWith(prefix, StringComparison.Ordinal))))
            {
                return word;
            }
        }

        return null;
    }

    private static HashSet<string> WordSet(string text) =>
        Words().Matches(text).Select(match => match.Value.ToLowerInvariant().Replace('ё', 'е')).ToHashSet(StringComparer.Ordinal);

    /// <summary>A crude stem: five letters are enough to tell «вчера» from «сегодня» and to match most inflections.</summary>
    internal static string Stem(string word)
    {
        var lower = word.ToLowerInvariant().Replace('ё', 'е');
        return lower.Length > 5 ? lower[..5] : lower;
    }

    private static HashSet<string> ContentStems(string text) =>
        Words().Matches(text)
            .Select(match => match.Value)
            .Where(word => word.Length > 2 && !Stop.Contains(word))
            .Select(Stem)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>The words a rewrite may never lose: dates and times, numbers, names.</summary>
    internal static HashSet<string> KeyStems(string text)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in Words().Matches(text))
        {
            var word = match.Value;
            if (word.All(char.IsDigit) || TimeWord().IsMatch(word))
            {
                keys.Add(Stem(word));
                continue;
            }

            // A capitalised word that does not open a sentence is a name.
            if (char.IsUpper(word[0]) && match.Index > 0 && !OpensSentence(text, match.Index))
            {
                keys.Add(Stem(word));
            }
        }

        return keys;
    }

    private static bool OpensSentence(string text, int index)
    {
        for (var at = index - 1; at >= 0; at--)
        {
            var ch = text[at];
            if (char.IsWhiteSpace(ch) || ch is '«' or '"' or '(' or '—' or '-')
            {
                continue;
            }

            return ch is '.' or '!' or '?' or '…' or ':' or '\n';
        }

        return true;
    }

    /// <summary>
    /// The grammatical persons a text mentions — «тебе» and «тебя» are the same person, so a
    /// rewrite may change the case but not who is spoken about.
    /// </summary>
    private static IEnumerable<string> PronounsOf(string text, IEnumerable<string>? extraAllowed)
    {
        var found = Words().Matches(text)
            .Select(match => match.Value.ToLowerInvariant().Replace('ё', 'е'))
            .Where(Pronouns.ContainsKey)
            .Select(form => Pronouns[form])
            .ToHashSet(StringComparer.Ordinal);
        if (extraAllowed is not null)
        {
            found.UnionWith(extraAllowed.Select(form => Pronouns[form]));
        }

        return found;
    }

    private static Dictionary<string, string> BuildPronouns()
    {
        var groups = new Dictionary<string, string>
        {
            ["1s"] = "я меня мне мной",
            ["1p"] = "мы нас нам нами",
            ["2s"] = "ты тебя тебе тобой",
            ["2p"] = "вы вас вам вами",
            ["3"] = "он его ему им нем она ее ей ней они их ими них"
        };

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (group, forms) in groups)
        {
            foreach (var form in forms.Split(' '))
            {
                result[form] = group;
            }
        }

        return result;
    }

    private static bool IsCyrillicOrLatin(char ch) =>
        ch is >= 'а' and <= 'я' or >= 'А' and <= 'Я' or 'ё' or 'Ё' or >= 'a' and <= 'z' or >= 'A' and <= 'Z';

    private static string Squash(string text) =>
        Regex.Replace(text.ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ").Trim();

    [GeneratedRegex(@"(?<![\p{L}])(спасиб|благодар)", RegexOptions.IgnoreCase)]
    private static partial Regex Thanks();

    [GeneratedRegex(@"(ь|ьте|и|ите|й|йте)$")]
    private static partial Regex Imperative();

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Words();

    [GeneratedRegex(@"(?<![\p{L}])(не|нет|ни|нельзя|никогда|ничего|никто)(?![\p{L}])", RegexOptions.IgnoreCase)]
    private static partial Regex Negations();

    [GeneratedRegex(
        @"^(вчера|сегодня|завтра|послезавтра|позавчера|утр|вечер|ноч|понедельн|вторн|сред[уаые]?$|четверг|пятниц|суббот|воскресен|январ|феврал|марта?$|апрел|ма[яйе]$|июн|июл|август|сентябр|октябр|ноябр|декабр)",
        RegexOptions.IgnoreCase)]
    private static partial Regex TimeWord();
}
