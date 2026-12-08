using WriteLite.Language.Russian;
using WriteLite.Models;

namespace WriteLite.Services.Grammar;

/// <summary>
/// Real-word typos: a slip that lands on another existing word, which the spelling layer cannot
/// see and the agreement rules then "repair" into nonsense.
/// </summary>
/// <remarks>
/// <para><b>The case that prompted it.</b> «Как твои дела мой дрогой друг» (2026-12-08, typed by
/// the user in another application). «дрогой» is a real word — the instrumental of «дрога», a
/// cart — so spelling passed it, and attributive agreement, seeing «мой» before a feminine noun,
/// offered «мой → моей». The user had typed «дорогой» with two letters swapped. A card that
/// rewrites the correct word around the typo is worse than no card.</para>
///
/// <para><b>The rule.</b> Before an agreement finding is reported, each word of the phrase that
/// is rare gets its neighbours one edit away (transpositions included). If a far more frequent
/// neighbour makes the whole phrase agree, the finding is that typo — reported as a spelling
/// fix — and the agreement finding is dropped. Frequency is what keeps this honest: a common word
/// is not second-guessed, and a neighbour no more common than the word itself is not preferred.</para>
/// </remarks>
public sealed partial class RussianAgreementAnalyzer
{
    /// <summary>A word ranked beyond this (or unranked) counts as rare.</summary>
    private const int RareRank = 25_000;

    /// <summary>
    /// Looks for a typo that explains the disagreement between the modifier run
    /// <paramref name="first"/>..<paramref name="noun"/>-1 and the noun at <paramref name="noun"/>.
    /// </summary>
    /// <returns>A spelling issue, or null when no typo explains it.</returns>
    private TextIssue? RealWordTypo(
        string text,
        List<RussianToken> tokens,
        int first,
        int noun,
        IReadOnlyList<(int Start, int End)> protectedSpans)
    {
        TextIssue? best = null;
        var bestRank = int.MaxValue;
        var bestPenalty = int.MaxValue;

        for (var p = first; p <= noun; p++)
        {
            var token = tokens[p];
            var word = token.Value;
            if (word.Length < 3 || ProtectedTextSpans.Overlaps(token.Start, token.Length, protectedSpans)) continue;

            var rank = Rank(word);
            if (rank is > 0 and <= RareRank) continue;

            foreach (var match in _morphology.Index.FindWithin(word.ToLowerInvariant(), maxDistance: 1, maxResults: 48))
            {
                if (match.Distance != 1) continue;
                var candidate = _morphology.Canonical(match.Word);
                var candidateRank = Rank(candidate);
                if (candidateRank <= 0 || candidateRank > RareRank) continue;
                if (rank > 0 && candidateRank * 20 > rank) continue;

                // How people mistype comes first, frequency second: «дрогой» is a swap of two
                // letters in «дорогой» and a non-adjacent substitution in «другой», and the swap
                // is by far the likelier slip, even though «другой» is the commoner word.
                var penalty = TypingPenalty(word.ToLowerInvariant(), candidate.ToLowerInvariant());
                if (penalty > bestPenalty || penalty == bestPenalty && candidateRank >= bestRank) continue;

                if (!PhraseAgreesWith(text, tokens, first, noun, p, candidate)) continue;

                bestRank = candidateRank;
                bestPenalty = penalty;
                var replacement = RussianTokens.MatchLeadingCase(word, candidate);
                best = new TextIssue(
                    token.Start,
                    token.Length,
                    word,
                    replacement,
                    "Похоже на опечатку",
                    $"«{word}» — редкое слово, которое здесь не согласуется с соседними. "
                    + $"Скорее всего, имелось в виду «{replacement}».",
                    IssueCategory.Orthography,
                    IssueSeverity.Warning,
                    CanApplyAutomatically: false,
                    RuleId: "ru.spelling.real-word",
                    LinguisticCategory: LinguisticIssueCategory.Typo,
                    Confidence: 0.86);
            }
        }

        return best;
    }

    /// <summary>
    /// How unlikely a single edit is as a typing slip: 0 for a swap of neighbouring letters, a
    /// neighbouring key or a doubled/dropped repeat; 1 for any other insertion or deletion; 2
    /// for a substitution between keys that are not neighbours.
    /// </summary>
    internal static int TypingPenalty(string typed, string intended)
    {
        if (typed.Length == intended.Length)
        {
            var diffs = new List<int>(2);
            for (var i = 0; i < typed.Length && diffs.Count <= 2; i++)
            {
                if (RussianFormIndex.Fold(typed[i]) != RussianFormIndex.Fold(intended[i])) diffs.Add(i);
            }

            if (diffs.Count == 2 && diffs[1] == diffs[0] + 1
                && typed[diffs[0]] == intended[diffs[1]] && typed[diffs[1]] == intended[diffs[0]])
            {
                return 0;
            }

            if (diffs.Count == 1)
            {
                return RussianKeyboard.AreNeighbours(
                    RussianFormIndex.Fold(typed[diffs[0]]), RussianFormIndex.Fold(intended[diffs[0]])) ? 0 : 2;
            }

            return 2;
        }

        var (longer, shorter) = typed.Length > intended.Length ? (typed, intended) : (intended, typed);
        for (var i = 0; i < longer.Length; i++)
        {
            if (i < shorter.Length && longer[i] == shorter[i]) continue;

            // The extra (or missing) letter repeats its neighbour: «класс»/«клас», «оччень».
            var extra = longer[i];
            var repeat = i > 0 && longer[i - 1] == extra || i + 1 < longer.Length && longer[i + 1] == extra;
            var neighbour = i > 0 && RussianKeyboard.AreNeighbours(RussianFormIndex.Fold(longer[i - 1]), RussianFormIndex.Fold(extra))
                            || i + 1 < longer.Length && RussianKeyboard.AreNeighbours(RussianFormIndex.Fold(longer[i + 1]), RussianFormIndex.Fold(extra));
            return repeat || neighbour ? 0 : 1;
        }

        return 1;
    }

    private int Rank(string word)
    {
        var info = _morphology.Index.GetInfo(word.ToLowerInvariant());
        return info.FrequencyRank;
    }

    /// <summary>
    /// True when the phrase agrees once the word at <paramref name="position"/> is replaced by
    /// <paramref name="candidate"/>: either it becomes a modifier agreeing with the noun after
    /// the run (the run then extends over the next word), or it stays the noun and the
    /// modifiers agree with it, or it is a modifier that now agrees.
    /// </summary>
    private bool PhraseAgreesWith(string text, List<RussianToken> tokens, int first, int noun, int position, string candidate)
    {
        var candidateAnalysis = _morphology.Nominal(candidate);
        if (candidateAnalysis.IsEmpty) return false;

        bool RunAgrees(int from, int to, RuAnalysis head)
        {
            for (var m = from; m < to; m++)
            {
                var analysis = m == position ? candidateAnalysis : _morphology.Nominal(tokens[m].Value);
                if (analysis.IsEmpty || !analysis.AgreesWith(head)) return false;
            }

            return true;
        }

        // The noun slot turns out to be a modifier of the word after it: «мой дрогой друг».
        if (position == noun
            && _morphology.IsModifier(candidate)
            && noun + 1 < tokens.Count
            && RussianTokens.OnlySpacesBetween(text, tokens[noun], tokens[noun + 1])
            && IsContentNoun(tokens[noun + 1].Value))
        {
            var next = _morphology.Nominal(tokens[noun + 1].Value);
            if (!next.IsEmpty && candidateAnalysis.AgreesWith(next) && RunAgrees(first, noun + 1, next)) return true;
        }

        if (position == noun)
        {
            return _morphology.IsNoun(candidate) && RunAgrees(first, noun, candidateAnalysis);
        }

        var headAnalysis = _morphology.Nominal(tokens[noun].Value);
        return _morphology.IsModifier(candidate) && RunAgrees(first, noun, headAnalysis);
    }
}
