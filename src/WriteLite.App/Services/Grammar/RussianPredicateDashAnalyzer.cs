using WriteLite.Language.Russian;
using WriteLite.Models;

namespace WriteLite.Services.Grammar;

/// <summary>
/// The dash between subject and predicate: «Мой брат — врач», «Москва — столица России».
/// </summary>
/// <remarks>
/// <para>When subject and predicate are both nouns in the nominative and there is no linking verb,
/// a dash stands between them. The rule is the school one; the conditions are what keep it from
/// firing on the many other «noun noun» sequences Russian has:</para>
/// <list type="bullet">
///   <item>The clause opens the sentence and holds no verb, no «это», no «не», no «есть» — with
///   any of them the dash is not written («Брат — врач», but «Брат не врач», «Брат работает
///   врачом»).</item>
///   <item>Both words are nouns that read as nominative, and the second reads <em>only</em> as
///   nominative: a second word that can be genitive or accusative is far more often its
///   dependent («брат друга») than a predicate.</item>
///   <item>Neither is a proper name or a pronoun: «Он врач» takes no dash, and «брат Иван» is
///   an apposition.</item>
/// </list>
/// <para>Offered, not auto-applied: word order and intonation can make the same words an
/// apposition, and the writer knows which they meant.</para>
/// </remarks>
public sealed class RussianPredicateDashAnalyzer : GrammarAnalyzerBase
{
    private readonly RussianMorphology _morphology;

    public RussianPredicateDashAnalyzer(RussianMorphology morphology)
        => _morphology = morphology ?? throw new ArgumentNullException(nameof(morphology));

    public static RussianPredicateDashAnalyzer? TryCreate(RussianFormIndex? index)
    {
        var morphology = RussianMorphology.TryCreate(index);
        return morphology is null ? null : new RussianPredicateDashAnalyzer(morphology);
    }

    private static readonly HashSet<string> Blockers = new(StringComparer.OrdinalIgnoreCase)
    {
        "это", "не", "есть", "был", "была", "было", "были", "будет", "будут", "является", "являются",
        "стал", "стала", "стало", "стали", "как", "словно", "будто", "точно", "вот", "и", "или", "но",
    };

    protected override void CollectCore(
        string text,
        IReadOnlyList<(int Start, int End)> protectedSpans,
        ICollection<TextIssue> issues)
    {
        var tokens = TokensAtLeast(text, 2);
        if (tokens.Count < 2) return;

        for (var start = 0; start < tokens.Count; start++)
        {
            if (!RussianTokens.IsSentenceStart(text, tokens[start].Start)) continue;

            // The first clause of the sentence: up to a comma, dash or sentence end.
            var end = start;
            while (end + 1 < tokens.Count && !BreakBetween(text, tokens[end], tokens[end + 1])) end++;

            TryClause(text, tokens, start, end, protectedSpans, issues);
            start = end;
        }
    }

    private void TryClause(
        string text,
        List<RussianToken> tokens,
        int start,
        int end,
        IReadOnlyList<(int Start, int End)> protectedSpans,
        ICollection<TextIssue> issues)
    {
        for (var k = start; k <= end; k++)
        {
            var value = tokens[k].Value;
            if (Blockers.Contains(value)) return;
            var pos = _morphology.PartOfSpeech(value.ToLowerInvariant());
            if (pos is RussianPartOfSpeech.Verb or RussianPartOfSpeech.Infinitive or RussianPartOfSpeech.ParticipleShort
                or RussianPartOfSpeech.AdjectiveShort or RussianPartOfSpeech.Predicative or RussianPartOfSpeech.Gerund
                or RussianPartOfSpeech.Pronoun)
            {
                // Possessives («мой», «наша») are modifiers; personal pronouns end the attempt.
                if (pos == RussianPartOfSpeech.Pronoun && _morphology.IsModifier(value)) continue;
                return;
            }
        }

        // Modifiers, then the subject noun, then the predicate noun directly after it.
        var subject = start;
        while (subject <= end && _morphology.IsModifier(tokens[subject].Value) && !_morphology.IsNoun(tokens[subject].Value)) subject++;
        var predicate = subject + 1;
        if (predicate > end) return;

        var first = tokens[subject];
        var second = tokens[predicate];
        if (!RussianTokens.OnlySpacesBetween(text, first, second)) return;
        if (!_morphology.IsNoun(first.Value) || !_morphology.IsNoun(second.Value)) return;
        // A proper name may be the subject («Москва — столица России»), never the predicate:
        // «брат Иван» is an apposition.
        if (_morphology.IsProperName(second.Value)) return;
        if (char.IsUpper(second.Value[0])) return;

        var subjectReading = _morphology.Nominal(first.Value);
        var predicateReading = _morphology.Nominal(second.Value);
        if (!subjectReading.CanBe(RuCase.Nom)) return;
        if (predicateReading.IsEmpty || predicateReading.Readings.Any(r => r.Case != RuCase.Nom)) return;

        // The modifiers before the subject must agree with it, or the run is not its phrase.
        for (var m = start; m < subject; m++)
        {
            var modifier = _morphology.Nominal(tokens[m].Value);
            if (!modifier.IsEmpty && !modifier.AgreesWith(subjectReading)) return;
        }

        var spanStart = first.Start;
        var spanEnd = second.End;
        if (ProtectedTextSpans.Overlaps(spanStart, spanEnd - spanStart, protectedSpans)) return;

        var original = text[spanStart..spanEnd];
        var replacement = $"{first.Value} — {second.Value}";
        issues.Add(new TextIssue(
            spanStart,
            original.Length,
            original,
            replacement,
            "Тире между подлежащим и сказуемым",
            "Подлежащее и сказуемое выражены существительными в именительном падеже, связки нет — "
            + "между ними ставится тире: «Мой брат — врач».",
            IssueCategory.Punctuation,
            IssueSeverity.Warning,
            CanApplyAutomatically: false,
            RuleId: "ru.punctuation.predicate-dash",
            LinguisticCategory: LinguisticIssueCategory.PunctuationRecommendation,
            Confidence: 0.75));
    }

    private static bool BreakBetween(string text, RussianToken left, RussianToken right)
    {
        for (var k = left.End; k < right.Start; k++)
        {
            if (text[k] is ',' or '.' or '!' or '?' or ';' or ':' or '—' or '–' or '\n' or '…' or '(' or ')' or '"' or '«' or '»') return true;
        }

        return false;
    }
}
