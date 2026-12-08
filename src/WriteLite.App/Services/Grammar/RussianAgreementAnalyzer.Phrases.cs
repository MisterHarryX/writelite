using WriteLite.Language.Russian;
using WriteLite.Models;

namespace WriteLite.Services.Grammar;

/// <summary>
/// The phrase-level agreement rules: a whole noun phrase in the wrong case, a predicate that does
/// not agree with its subject, and the analytic future built with a past-tense verb.
/// </summary>
/// <remarks>
/// Added 2026-12-08 against the morphology misses of the frozen corpus, each written as the
/// structural relation it checks rather than as the sentence it was found in, and each measured on
/// the separate development set <c>ai/data/benchmark/ru_morph_dev_v1.jsonl</c> so that a gain is
/// evidence about the rule and not about those 46 sentences.
/// </remarks>
public sealed partial class RussianAgreementAnalyzer
{
    private void CollectPhraseRules(
        string text,
        List<RussianToken> tokens,
        IReadOnlyList<(int Start, int End)> protectedSpans,
        ICollection<TextIssue> issues)
    {
        CollectDirectObjectCase(text, tokens, protectedSpans, issues);
        CollectFutureWithPast(text, tokens, protectedSpans, issues);
        CollectPredicateAdjective(text, tokens, protectedSpans, issues);
        CollectNumeralSubject(text, tokens, protectedSpans, issues);
    }

    // ================= direct object left in the nominative ===================

    /// <summary>
    /// «рассказала мне интересная история» → «интересную историю»; «объяснил тема» → «тему».
    /// </summary>
    /// <remarks>
    /// The whole phrase is in the nominative and agrees with itself, so the attributive rule has
    /// nothing to say about it; what is wrong is its case, which the verb decides. Only phrases
    /// whose head has no accusative reading are considered — a masculine inanimate or neuter noun
    /// spells both alike and is never wrong here — and a phrase followed by a verb it could be the
    /// subject of is left alone: «я знаю мама придёт» is a missing comma, not a missing case.
    /// </remarks>
    private void CollectDirectObjectCase(
        string text,
        List<RussianToken> tokens,
        IReadOnlyList<(int Start, int End)> protectedSpans,
        ICollection<TextIssue> issues)
    {
        for (var start = 1; start < tokens.Count; start++)
        {
            var cases = ObjectCases(text, tokens, start);
            if (cases.Count == 0) continue;

            var head = FindHead(text, tokens, start - 1);
            if (head < start) continue;

            var noun = tokens[head];
            if (!IsContentNoun(noun.Value) || _morphology.IsProperName(noun.Value)) continue;
            if (NumeralNouns.Contains(noun.Value)) continue;

            var nounAnalysis = _morphology.Nominal(noun.Value);
            if (!IsNominativeOnly(nounAnalysis)) continue;
            if (FollowedByAgreeingVerb(tokens, head, nounAnalysis)) continue;

            var number = nounAnalysis.Readings[0].Number;
            var gender = number == RuNumber.Plur ? RuGender.None : nounAnalysis.LexicalGender;
            var target = new RuReading(RuCase.Acc, number, gender);

            var replacements = new List<string>();
            var ok = true;
            for (var k = start; k <= head; k++)
            {
                var word = tokens[k].Value;
                var analysis = _morphology.Nominal(word);

                // Every modifier must read as nominative too; otherwise the phrase does not
                // agree with itself and the attributive rule owns it.
                if (k < head && !analysis.CanBe(RuCase.Nom)) { ok = false; break; }

                // An animate masculine or plural object takes the genitive-shaped accusative,
                // and the modifier follows it: «моего друга», «новых студентов».
                var animateAccusative = nounAnalysis.Animate && (number == RuNumber.Plur || gender == RuGender.Masc);
                var wanted = k < head && animateAccusative ? target with { Case = RuCase.Gen } : target;

                // Already the form it needs to be — «новое» before a neuter noun.
                if (k < head && analysis.Readings.Any(r => r.Case == wanted.Case && r.Number == number
                                                           && (number == RuNumber.Plur || r.Gender == RuGender.None || r.Gender == gender)))
                {
                    replacements.Add(word);
                    continue;
                }

                var form = _morphology.Inflect(word, wanted);
                if (form is null) { ok = false; break; }
                replacements.Add(RussianTokens.MatchLeadingCase(word, form));
            }

            if (!ok) continue;

            var issue = BuildPhrase(
                text, tokens, start, head, replacements,
                "Дополнение стоит не в том падеже",
                "Переходный глагол требует прямого дополнения в винительном падеже (кого? что?), "
                + "а не в именительном.",
                confidence: 0.86,
                safe: false,
                protectedSpans);
            if (issue is not null) issues.Add(issue);
            start = head;
        }
    }

    // ================= analytic future ========================================

    /// <summary>«будем ждали» → «будем ждать».</summary>
    /// <remarks>
    /// The compound future is a form of «быть» and an imperfective infinitive. A past-tense verb
    /// after the auxiliary is never correct, and the infinitive is the verb's own lemma, so the
    /// repair is exact. A perfective verb cannot form this future at all; its correct form is not
    /// a one-word edit, so it is left unreported rather than "repaired" into «будем прочитать».
    /// </remarks>
    private void CollectFutureWithPast(
        string text,
        List<RussianToken> tokens,
        IReadOnlyList<(int Start, int End)> protectedSpans,
        ICollection<TextIssue> issues)
    {
        for (var i = 0; i + 1 < tokens.Count; i++)
        {
            if (!FutureAuxiliaries.Contains(tokens[i].Value)) continue;

            var j = i + 1;
            if (!RussianTokens.OnlySpacesBetween(text, tokens[i], tokens[j])) continue;
            if (tokens[j].Value.Equals("не", StringComparison.OrdinalIgnoreCase) && j + 1 < tokens.Count)
            {
                j++;
                if (!RussianTokens.OnlySpacesBetween(text, tokens[j - 1], tokens[j])) continue;
            }

            var verb = _morphology.Verb(tokens[j].Value);
            if (verb is not { IsPast: true }) continue;
            if (!_morphology.IsImperfectiveVerb(tokens[j].Value)) continue;

            var infinitive = _morphology.Lemma(tokens[j].Value);
            if (infinitive.Length == 0 || !_morphology.Knows(infinitive)) continue;
            if (_morphology.Verb(infinitive) is not { IsInfinitive: true }) continue;

            var issue = Build(
                tokens[j],
                text,
                RussianTokens.MatchLeadingCase(tokens[j].Value, _morphology.Canonical(infinitive)),
                "Будущее время образуется с инфинитивом",
                $"После «{tokens[i].Value.ToLowerInvariant()}» глагол ставится в неопределённой форме: "
                + $"«{tokens[i].Value.ToLowerInvariant()} {_morphology.Canonical(infinitive)}».",
                confidence: 0.9,
                safe: true,
                protectedSpans);
            if (issue is not null) issues.Add(issue);
        }
    }

    private static readonly HashSet<string> FutureAuxiliaries = new(StringComparer.OrdinalIgnoreCase)
    {
        "буду", "будешь", "будет", "будем", "будете", "будут",
    };

    // ================= predicate adjective ====================================

    /// <summary>«Наши соседи очень шумный и невнимательный» → «шумные и невнимательные».</summary>
    /// <remarks>
    /// A full adjective standing as the predicate agrees with the subject in number and, in the
    /// singular, in gender. It is recognised as a predicate by position — after the subject, with
    /// only degree adverbs between, and not followed by a noun it could be modifying. Homogeneous
    /// predicates joined by «и», «а», «но» or a comma are checked the same way.
    /// </remarks>
    private void CollectPredicateAdjective(
        string text,
        List<RussianToken> tokens,
        IReadOnlyList<(int Start, int End)> protectedSpans,
        ICollection<TextIssue> issues)
    {
        for (var s = 0; s + 1 < tokens.Count; s++)
        {
            var subject = AsSubject(tokens, s) ?? ClauseInitialSubject(text, tokens, s);
            if (subject is null) continue;
            var lower = tokens[s].Value.ToLowerInvariant();
            if (lower is "я" or "ты" or "вы") continue;

            var (number, gender, _) = subject.Value.Features;
            if (number == RuNumber.Sing && gender == RuGender.None) continue;

            var a = s + 1;
            while (a < tokens.Count
                   && DegreeAdverbs.Contains(tokens[a].Value)
                   && RussianTokens.OnlySpacesBetween(text, tokens[a - 1], tokens[a]))
            {
                a++;
            }

            if (a >= tokens.Count || a == s + 1 && !RussianTokens.OnlySpacesBetween(text, tokens[s], tokens[a])) continue;
            if (!RussianTokens.OnlySpacesBetween(text, tokens[a - 1], tokens[a])) continue;

            while (a < tokens.Count)
            {
                var adjective = tokens[a];
                if (_morphology.PartOfSpeech(adjective.Value) != RussianPartOfSpeech.AdjectiveFull) break;

                // Followed by a noun, another modifier or a verb: an attribute or part of another
                // construction («тоже самое повторил»), not the predicate.
                if (a + 1 < tokens.Count
                    && RussianTokens.OnlySpacesBetween(text, adjective, tokens[a + 1])
                    && (_morphology.IsNoun(tokens[a + 1].Value)
                        || _morphology.IsModifier(tokens[a + 1].Value)
                        || _morphology.Verb(tokens[a + 1].Value) is not null))
                {
                    break;
                }

                var analysis = _morphology.Nominal(adjective.Value);
                if (!analysis.CanBe(RuCase.Nom)) break;

                var agrees = analysis.Readings.Any(r =>
                    r.Case == RuCase.Nom
                    && r.Number == number
                    && (number == RuNumber.Plur || r.Gender == RuGender.None || r.Gender == gender));
                if (!agrees)
                {
                    var form = _morphology.Inflect(
                        adjective.Value,
                        new RuReading(RuCase.Nom, number, number == RuNumber.Plur ? RuGender.None : gender));
                    if (form is null) break;

                    var issue = Build(
                        adjective,
                        text,
                        RussianTokens.MatchLeadingCase(adjective.Value, form),
                        "Сказуемое не согласовано с подлежащим",
                        $"Подлежащее «{subject.Value.Word}» — {DescribeSubject(number, gender)}, "
                        + $"поэтому сказуемое-прилагательное должно иметь форму «{form}».",
                        confidence: 0.86,
                        safe: false,
                        protectedSpans);
                    if (issue is not null) issues.Add(issue);
                }

                // «… и невнимательный»: a homogeneous predicate gets the same check.
                if (a + 2 < tokens.Count
                    && HomogeneousJoiners.Contains(tokens[a + 1].Value)
                    && NothingButWordsBetween(text, tokens, a, a + 2))
                {
                    a += 2;
                    continue;
                }

                break;
            }
        }
    }

    /// <summary>
    /// A noun opening its clause, with nothing but its own modifiers before it, read as the
    /// subject of a verbless predicate.
    /// </summary>
    /// <remarks>
    /// <see cref="AsSubject"/> refuses any noun with an accusative reading, because next to a
    /// verb it may be an object. In «Эти задачи очень сложные» there is no verb to take an
    /// object; a clause-initial noun phrase followed by a predicate adjective can only be its
    /// subject. The number must be the same across its nominative readings.
    /// </remarks>
    private Subject? ClauseInitialSubject(string text, List<RussianToken> tokens, int index)
    {
        if (!IsContentNoun(tokens[index].Value) || _morphology.IsProperName(tokens[index].Value)) return null;

        var first = index;
        while (first > 0
               && _morphology.IsModifier(tokens[first - 1].Value)
               && RussianTokens.OnlySpacesBetween(text, tokens[first - 1], tokens[first]))
        {
            first--;
        }

        if (!OpensClause(text, tokens, first)) return null;

        var analysis = _morphology.Nominal(tokens[index].Value);
        var nominative = analysis.Readings.Where(r => r.Case == RuCase.Nom).ToList();
        if (nominative.Count == 0) return null;
        var number = nominative[0].Number;
        if (nominative.Any(r => r.Number != number)) return null;

        // The modifiers must say the same number, or the phrase itself is the error.
        for (var k = first; k < index; k++)
        {
            if (!_morphology.Nominal(tokens[k].Value).Readings.Any(r => r.Case == RuCase.Nom && r.Number == number)) return null;
        }

        return new Subject(
            tokens[index].Value,
            index,
            (number, number == RuNumber.Plur ? RuGender.None : analysis.LexicalGender, RuPerson.Third));
    }

    private static readonly HashSet<string> DegreeAdverbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "очень", "слишком", "весьма", "крайне", "довольно", "совсем", "совершенно", "ужасно",
        "необычайно", "невероятно", "чересчур", "были", "был", "была", "было",
    };

    private static readonly HashSet<string> HomogeneousJoiners = new(StringComparer.OrdinalIgnoreCase)
    {
        "и", "но", "а", "или",
    };

    // ================= numeral subject after the verb =========================

    /// <summary>«На столе лежал две тетради» → «лежали».</summary>
    /// <remarks>
    /// A phrase with «два/три/четыре» standing after an intransitive verb is that verb's subject
    /// when nothing to the left could be: a singular masculine or feminine past form then cannot
    /// agree with it. The neuter singular («лежало две тетради») is also grammatical and is left
    /// alone; the plural is offered because it is the neutral choice.
    /// </remarks>
    private void CollectNumeralSubject(
        string text,
        List<RussianToken> tokens,
        IReadOnlyList<(int Start, int End)> protectedSpans,
        ICollection<TextIssue> issues)
    {
        for (var i = 0; i + 2 < tokens.Count; i++)
        {
            var verb = _morphology.Verb(tokens[i].Value);
            if (verb is not { IsPast: true, Number: RuNumber.Sing }) continue;
            if (verb.Value.Gender is not (RuGender.Masc or RuGender.Fem)) continue;
            // Not "is intransitive": the index files several such past forms under a short
            // adjective — «росла» under «рослый» — and has no transitivity for them. What must
            // be ruled out is a transitive verb, whose numeral phrase is its object.
            if (_morphology.IsTransitiveVerb(tokens[i].Value)) continue;

            if (!RussianTokens.OnlySpacesBetween(text, tokens[i], tokens[i + 1])) continue;
            if (!SmallCardinals.TryGetValue(tokens[i + 1].Value, out var wanted) || wanted != RuNumber.Sing) continue;

            var head = FindHead(text, tokens, i + 1);
            if (head < 0) continue;

            if (HasSubjectToTheLeft(text, tokens, i)) continue;

            var replacement = _morphology.InflectPast(tokens[i].Value, RuNumber.Plur, RuGender.None);
            if (replacement is null) continue;

            var issue = Build(
                tokens[i],
                text,
                RussianTokens.MatchLeadingCase(tokens[i].Value, replacement),
                "Сказуемое не согласовано с подлежащим",
                $"Подлежащее «{tokens[i + 1].Value} {tokens[head].Value}» — сочетание с числительным; "
                + $"сказуемое при нём ставится во множественном числе: «{replacement}».",
                confidence: 0.82,
                safe: false,
                protectedSpans);
            if (issue is not null) issues.Add(issue);
        }
    }

    private bool HasSubjectToTheLeft(string text, List<RussianToken> tokens, int verbIndex)
    {
        for (var j = verbIndex - 1; j >= 0; j--)
        {
            if (!NothingButWordsBetween(text, tokens, j, verbIndex)) return false;
            if (AsSubject(tokens, j) is not null) return true;
        }

        return false;
    }

    // ================= shared =================================================

    /// <summary>One issue covering tokens <paramref name="from"/>..<paramref name="to"/>.</summary>
    private static TextIssue? BuildPhrase(
        string text,
        List<RussianToken> tokens,
        int from,
        int to,
        IReadOnlyList<string> replacements,
        string title,
        string explanation,
        double confidence,
        bool safe,
        IReadOnlyList<(int Start, int End)> protectedSpans)
    {
        var start = tokens[from].Start;
        var end = tokens[to].Start + tokens[to].Length;
        if (ProtectedTextSpans.Overlaps(start, end - start, protectedSpans)) return null;

        var builder = new System.Text.StringBuilder();
        for (var k = from; k <= to; k++)
        {
            if (k > from)
            {
                var gapStart = tokens[k - 1].Start + tokens[k - 1].Length;
                builder.Append(text, gapStart, tokens[k].Start - gapStart);
            }

            builder.Append(replacements[k - from]);
        }

        var original = text.Substring(start, end - start);
        var replacement = builder.ToString();
        if (string.Equals(original, replacement, StringComparison.Ordinal)) return null;

        return new TextIssue(
            start,
            end - start,
            original,
            replacement,
            title,
            explanation,
            IssueCategory.Grammar,
            IssueSeverity.Error,
            CanApplyAutomatically: safe,
            RuleId: "ru.grammar.agreement",
            LinguisticCategory: LinguisticIssueCategory.AgreementError,
            Confidence: confidence);
    }
}
