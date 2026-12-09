using WriteLite.Language.Russian;
using WriteLite.Models;

namespace WriteLite.Services.Grammar;

/// <summary>
/// The particles «не» and «ни»: «куда бы мы не поехали» → «ни», «никто ни знал» → «не»,
/// «не разу» → «ни разу».
/// </summary>
/// <remarks>
/// <para>Three rules from the school course, each with the condition that makes it safe:</para>
///
/// <para><b>Concessive «ни».</b> In a subordinate clause «кто / что / где / куда / когда / как /
/// сколько / какой / чей + бы … ни + verb» the particle is «ни»: it strengthens the
/// concession, it does not negate. The clause has to be followed by a comma — that is what
/// makes it subordinate. A rhetorical question with the same words, «Кто бы не хотел
/// отдохнуть?», negates on purpose and is left alone.</para>
///
/// <para><b>«ни» directly before a verb.</b> A verb is negated with «не»: «никто не знал», «она
/// не хотела». «ни» before a verb is right only in two shapes — repeated («ни ест, ни пьёт») and
/// concessive after a question word («сколько ни старайся», «куда ни глянь») — and the rule
/// stands down in both.</para>
///
/// <para><b>«ни разу».</b> A fixed expression; «не разу» is never correct.</para>
/// </remarks>
public sealed class RussianNeNiAnalyzer : GrammarAnalyzerBase
{
    private readonly RussianMorphology _morphology;

    public RussianNeNiAnalyzer(RussianMorphology morphology)
        => _morphology = morphology ?? throw new ArgumentNullException(nameof(morphology));

    public static RussianNeNiAnalyzer? TryCreate(RussianFormIndex? index)
    {
        var morphology = RussianMorphology.TryCreate(index);
        return morphology is null ? null : new RussianNeNiAnalyzer(morphology);
    }

    private static readonly HashSet<string> QuestionWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "кто", "кого", "кому", "кем", "ком", "что", "чего", "чему", "чем", "где", "куда", "откуда",
        "когда", "как", "сколько", "скольких", "какой", "какая", "какое", "какие", "какого", "какому",
        "каким", "каком", "какую", "какой-то", "каких", "какими", "чей", "чья", "чьё", "чье", "чьи",
        "чьего", "чьей", "чьим", "чьих", "насколько",
    };

    /// <summary>Fixed negative phrases that open with «ни» and are not a «ни … ни» series.</summary>
    private static readonly HashSet<string> FixedNiHeads = new(StringComparer.OrdinalIgnoreCase)
    {
        "разу", "за", "на", "в", "капли", "минуты", "слова", "звука", "шагу", "души", "один", "одна",
        "одно", "одного", "одной", "малейшего", "малейшей", "капельки", "грамма", "копейки",
    };

    protected override void CollectCore(
        string text,
        IReadOnlyList<(int Start, int End)> protectedSpans,
        ICollection<TextIssue> issues)
    {
        var tokens = TokensAtLeast(text, 2);

        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            var value = token.Value;

            if (value.Equals("не", StringComparison.OrdinalIgnoreCase) && IsNeSeries(text, tokens, i, out var second))
            {
                const string explanation = "В отрицательном предложении повторяющаяся частица перед однородными членами — "
                    + "«ни»: «нет ни денег, ни времени». «Не … а …» — это противопоставление, там «не» верно.";
                Report(text, token, "ни", protectedSpans, issues, "ru.spelling.ne-ni-series",
                    "Повторяющееся «ни … ни»", explanation, confidence: 0.86, autoApply: true);
                Report(text, tokens[second], "ни", protectedSpans, issues, "ru.spelling.ne-ni-series",
                    "Повторяющееся «ни … ни»", explanation, confidence: 0.86, autoApply: true);
                i = second;
                continue;
            }

            if (value.Equals("не", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < tokens.Count
                    && tokens[i + 1].Value.Equals("разу", StringComparison.OrdinalIgnoreCase)
                    && RussianTokens.OnlySpacesBetween(text, token, tokens[i + 1]))
                {
                    Report(text, token, "ни", protectedSpans, issues,
                        "ru.spelling.ni-razu",
                        "«Ни разу» пишется с «ни»",
                        "«Ни разу» — устойчивое выражение со значением «никогда»; в нём всегда пишется «ни».",
                        confidence: 0.95, autoApply: true);
                    continue;
                }

                if (IsConcessiveNe(text, tokens, i))
                {
                    Report(text, token, "ни", protectedSpans, issues,
                        "ru.spelling.ne-ni-concessive",
                        "В уступительном придаточном пишется «ни»",
                        "После «кто / что / где / куда / сколько / как + бы» частица «ни» усиливает уступку и "
                        + "не отрицает: «куда бы мы ни поехали», «сколько бы он ни старался».",
                        confidence: 0.9, autoApply: true);
                }

                continue;
            }

            if (value.Equals("ни", StringComparison.OrdinalIgnoreCase) && IsNiBeforeVerb(text, tokens, i))
            {
                Report(text, token, "не", protectedSpans, issues,
                    "ru.spelling.ni-ne-verb",
                    "Глагол отрицается частицей «не»",
                    "Перед глаголом пишется «не»: «никто не знал», «она не хотела». «Ни» перед глаголом "
                    + "бывает только при повторе («ни ест, ни пьёт») и в уступке («сколько ни старайся»).",
                    confidence: 0.88, autoApply: true);
            }
        }
    }

    /// <summary>
    /// «нет не денег, не времени»: «не» + noun, a comma or «и», «не» + noun again, in a sentence
    /// with a negation before it and no «а» / «но» contrast.
    /// </summary>
    private bool IsNeSeries(string text, List<RussianToken> tokens, int first, out int second)
    {
        second = -1;
        if (first + 3 >= tokens.Count) return false;
        if (!IsNoun(tokens[first + 1].Value)) return false;

        // The second «не» two or three words on: «не денег, не времени», «не денег и не времени».
        for (var j = first + 2; j <= Math.Min(first + 3, tokens.Count - 2); j++)
        {
            if (!tokens[j].Value.Equals("не", StringComparison.OrdinalIgnoreCase)) continue;
            if (!IsNoun(tokens[j + 1].Value)) return false;
            if (SentenceBreakBetween(text, tokens[first], tokens[j])) return false;
            second = j;
            break;
        }

        if (second < 0) return false;

        // A negation before the series: «нет», «не было», «никто», «ничего» …
        var negated = false;
        for (var k = first - 1; k >= 0 && !SentenceBreakBetween(text, tokens[k], tokens[k + 1]); k--)
        {
            var v = tokens[k].Value.ToLowerInvariant();
            if (v is "нет" or "нету" or "не" || v.StartsWith("ни", StringComparison.Ordinal) && v.Length > 2) { negated = true; break; }
        }

        if (!negated) return false;

        // «не Петя, не Маша, а Вася»: contrast keeps «не».
        for (var k = second + 1; k < tokens.Count && !SentenceBreakBetween(text, tokens[k - 1], tokens[k]); k++)
        {
            if (tokens[k].Value.ToLowerInvariant() is "а" or "но") return false;
        }

        return true;
    }

    private bool IsNoun(string word) =>
        _morphology.PartOfSpeech(word.ToLowerInvariant()) == RussianPartOfSpeech.Noun;

    /// <summary>«Куда бы мы не поехали, …»: question word, «бы», «не», a verb, then a comma.</summary>
    private bool IsConcessiveNe(string text, List<RussianToken> tokens, int ne)
    {
        // A finite verb: «как бы не опоздать» (fear, with an infinitive) keeps «не».
        if (ne + 1 >= tokens.Count || !IsFiniteVerb(tokens[ne + 1].Value)) return false;
        // «бы и не»: «как будто бы и не было» — «и» makes it plain negation.
        if (ne > 0 && tokens[ne - 1].Value.Equals("и", StringComparison.OrdinalIgnoreCase)) return false;

        // «бы» within three words before «не», in the same clause.
        var by = -1;
        for (var j = ne - 1; j >= Math.Max(0, ne - 3); j--)
        {
            if (ClauseBreakBetween(text, tokens[j], tokens[j + 1])) return false;
            if (tokens[j].Value.Equals("бы", StringComparison.OrdinalIgnoreCase)) { by = j; break; }
        }

        if (by < 1) return false;

        // The question word right before «бы», or one word earlier («сколько денег бы …» is rare;
        // «куда бы», «что бы», «как бы» are the shape).
        var question = -1;
        for (var j = by - 1; j >= Math.Max(0, by - 2); j--)
        {
            if (ClauseBreakBetween(text, tokens[j], tokens[j + 1])) return false;
            if (QuestionWords.Contains(tokens[j].Value)) { question = j; break; }
        }

        if (question < 0) return false;

        // «как будто бы», «словно бы», «точно бы» are comparisons, not concessions.
        for (var j = question + 1; j < by; j++)
        {
            if (Comparators.Contains(tokens[j].Value)) return false;
        }

        // Subordinate: the clause ends in a comma or a dash and the sentence goes on. A clause
        // that ends the sentence — «Кто бы не хотел отдохнуть?» — is a rhetorical negation.
        var clauseEnd = NextClauseMark(text, tokens[ne + 1].End);
        return clauseEnd is ',' or '—' or '–';
    }

    /// <summary>«Никто ни знал»: «ни» right before a verb, outside a series and a concession.</summary>
    private bool IsNiBeforeVerb(string text, List<RussianToken> tokens, int ni)
    {
        if (ni + 1 >= tokens.Count) return false;
        var next = tokens[ni + 1];
        if (!RussianTokens.OnlySpacesBetween(text, tokens[ni], next) || !IsVerb(next.Value)) return false;

        // A series: another «ни» later in the clause («ни ест, ни пьёт» — the comma is part of
        // the series, so the whole sentence up to its end is searched).
        for (var j = ni + 1; j < tokens.Count; j++)
        {
            if (SentenceBreakBetween(text, tokens[j - 1], tokens[j])) break;
            if (tokens[j].Value.Equals("ни", StringComparison.OrdinalIgnoreCase)) return false;
        }

        // Earlier «ни» in the sentence: a series («ни ест, ни пьёт» — across the comma), unless
        // it opens a fixed phrase («ни разу ни …»). A question word earlier in the same clause:
        // a concession («как ни странно»).
        var sameClause = true;
        for (var j = ni - 1; j >= 0; j--)
        {
            if (SentenceBreakBetween(text, tokens[j], tokens[j + 1])) break;
            if (ClauseBreakBetween(text, tokens[j], tokens[j + 1])) sameClause = false;
            var value = tokens[j].Value;
            if (sameClause && QuestionWords.Contains(value)) return false;
            if (value.Equals("ни", StringComparison.OrdinalIgnoreCase))
            {
                var head = j + 1 < ni ? tokens[j + 1].Value : string.Empty;
                if (!FixedNiHeads.Contains(head)) return false;
            }
        }

        return true;
    }

    private static readonly HashSet<string> Comparators = new(StringComparer.OrdinalIgnoreCase)
    {
        "будто", "словно", "точно", "якобы",
    };

    private bool IsFiniteVerb(string word) =>
        _morphology.PartOfSpeech(word.ToLowerInvariant()) == RussianPartOfSpeech.Verb;

    private bool IsVerb(string word)
    {
        var pos = _morphology.PartOfSpeech(word.ToLowerInvariant());
        return pos is RussianPartOfSpeech.Verb or RussianPartOfSpeech.Infinitive;
    }

    private static bool ClauseBreakBetween(string text, RussianToken left, RussianToken right)
    {
        for (var k = left.End; k < right.Start; k++)
        {
            if (text[k] is ',' or '.' or '!' or '?' or ';' or ':' or '—' or '–' or '\n' or '…') return true;
        }

        return false;
    }

    private static bool SentenceBreakBetween(string text, RussianToken left, RussianToken right)
    {
        for (var k = left.End; k < right.Start; k++)
        {
            if (text[k] is '.' or '!' or '?' or '\n' or '…') return true;
        }

        return false;
    }

    /// <summary>The first clause-ending mark after <paramref name="from"/>, or '\0' at the end of text.</summary>
    private static char NextClauseMark(string text, int from)
    {
        for (var k = from; k < text.Length; k++)
        {
            if (text[k] is ',' or '.' or '!' or '?' or ';' or ':' or '—' or '–' or '\n' or '…')
            {
                // A sentence-final mark with nothing after it is the end, not a clause boundary.
                return text[k];
            }
        }

        return '\0';
    }

    private static void Report(
        string text,
        RussianToken token,
        string particle,
        IReadOnlyList<(int Start, int End)> protectedSpans,
        ICollection<TextIssue> issues,
        string ruleId,
        string title,
        string explanation,
        double confidence,
        bool autoApply)
    {
        if (ProtectedTextSpans.Overlaps(token.Start, token.Length, protectedSpans)) return;

        issues.Add(new TextIssue(
            token.Start,
            token.Length,
            token.Value,
            RussianTokens.MatchLeadingCase(token.Value, particle),
            title,
            explanation,
            IssueCategory.Orthography,
            IssueSeverity.Error,
            CanApplyAutomatically: autoApply,
            RuleId: ruleId,
            LinguisticCategory: LinguisticIssueCategory.NeWithPartsOfSpeech,
            Confidence: confidence));
    }
}
