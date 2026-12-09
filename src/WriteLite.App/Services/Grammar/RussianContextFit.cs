using WriteLite.Language.Russian;

namespace WriteLite.Services.Grammar;

/// <summary>
/// How well a word form fits the grammatical slot it stands in — used to choose between spelling
/// candidates that the dictionary alone cannot tell apart.
/// </summary>
/// <remarks>
/// <para><b>Why.</b> For a typo the lexicon offers forms of the right word in the wrong case as
/// readily as the right one: «на неделч» → «неделя», «много времч» → «время», «под хвостм» →
/// «хвоста» (measured on the frozen corpus, 2026-12-08). Edit distance and frequency rank those
/// equally; the sentence does not — the preposition, the numeral, the modifiers before the word
/// and the noun after it all say which case and number the slot takes.</para>
///
/// <para><b>How.</b> A score, positive for evidence the form fits and negative for evidence it
/// does not, from the same government tables the agreement rules use. Zero means "no opinion",
/// and a candidate is only moved up when it scores strictly better than the one in front of it,
/// so a sentence with no grammatical evidence keeps the lexicon's order.</para>
/// </remarks>
internal sealed class RussianContextFit(RussianMorphology morphology)
{
    private readonly RussianMorphology _morphology = morphology ?? throw new ArgumentNullException(nameof(morphology));

    /// <summary>The score of <paramref name="candidate"/> standing in place of the token at <paramref name="index"/>.</summary>
    public int Score(string text, IReadOnlyList<RussianToken> tokens, int index, string candidate)
    {
        // A short adjective or participle is a predicate; directly before a noun it cannot
        // stand. «очень доброжелательнй человек» led with «доброжелательна», which the
        // nominal analysis cannot read and so scored as "no opinion" — and was kept.
        if (_morphology.PartOfSpeech(candidate.ToLowerInvariant()) is RussianPartOfSpeech.AdjectiveShort or RussianPartOfSpeech.ParticipleShort
            && Right(text, tokens, index) is { } next
            && _morphology.IsNoun(tokens[next].Value))
        {
            return -2;
        }

        // A comparative before a noun only works with the genitive of comparison («сильнее
        // брата»); before a noun that cannot be genitive it is no attribute either.
        if ((_morphology.PartOfSpeech(candidate.ToLowerInvariant()) == RussianPartOfSpeech.Comparative
             || RussianMorphology.IsComparativeShaped(candidate))
            && Right(text, tokens, index) is { } after
            && _morphology.IsNoun(tokens[after].Value)
            && !_morphology.Nominal(tokens[after].Value).CanBe(RuCase.Gen))
        {
            return -2;
        }

        var analysis = _morphology.Nominal(candidate);
        if (analysis.IsEmpty) return 0;

        var score = 0;
        var left = Left(text, tokens, index);

        // Modifiers directly before the word: they and it must agree.
        var run = index;
        while (run - 1 >= 0 && Left(text, tokens, run) is { } m && _morphology.IsModifier(tokens[m].Value) && index - m <= 2)
        {
            run = m;
        }

        var governor = Left(text, tokens, run);
        IReadOnlyList<RuCase>? cases = null;
        if (governor is { } g)
        {
            var word = tokens[g].Value.ToLowerInvariant();
            if (RussianAgreementAnalyzer.Prepositions.TryGetValue(word, out var prepositionCases))
            {
                cases = prepositionCases;
            }
            else if (RussianAgreementAnalyzer.SmallCardinals.TryGetValue(word, out var counted))
            {
                score += analysis.Readings.Any(r => r.Case == RuCase.Gen && r.Number == counted) ? 3 : -2;
            }
            else if (word is "много" or "мало" or "несколько" or "сколько" or "столько" or "нет" or "нету" or "без")
            {
                cases = [RuCase.Gen];
            }
            else if (_morphology.Lemma(tokens[g].Value) is { Length: > 0 } lemma
                     && RussianAgreementAnalyzer.VerbGovernment.TryGetValue(lemma, out var required))
            {
                cases = [required];
            }
        }

        if (cases is not null)
        {
            score += analysis.CanBeAny(cases) ? 3 : -3;
        }

        for (var m = run; m < index; m++)
        {
            var modifier = _morphology.Nominal(tokens[m].Value);
            if (modifier.IsEmpty) continue;
            var restrictedModifier = cases is null ? modifier : modifier with { Readings = modifier.Readings.Where(r => cases.Contains(r.Case)).ToList() };
            var restrictedCandidate = cases is null ? analysis : analysis with { Readings = analysis.Readings.Where(r => cases.Contains(r.Case)).ToList() };
            score += !restrictedModifier.IsEmpty && !restrictedCandidate.IsEmpty && restrictedModifier.AgreesWith(restrictedCandidate) ? 2 : -2;
        }

        // A modifier candidate agrees with the noun after it.
        if (_morphology.IsModifier(candidate) && Right(text, tokens, index) is { } r
            && _morphology.IsNoun(tokens[r].Value))
        {
            var noun = _morphology.Nominal(tokens[r].Value);
            if (!noun.IsEmpty) score += AgreesAsWritten(candidate, analysis, noun) ? 2 : -2;
        }

        return score;
    }

    /// <summary>
    /// Reorders <paramref name="suggestions"/> for the token at <paramref name="tokenIndex"/>,
    /// widening the list with other forms of the leading candidate's word that are as close to
    /// what was typed. Returns the input when nothing fits better.
    /// </summary>
    public IReadOnlyList<string> Rerank(string text, IReadOnlyList<RussianToken> tokens, int tokenIndex, string typed, IReadOnlyList<string> suggestions)
    {
        if (suggestions.Count == 0) return suggestions;

        var pool = new List<string>(suggestions);
        // Siblings of the lexicon's first choice, and the full adjective behind any short form or
        // comparative among the first three: «доброжелательнй» came back as «доброжелательней»,
        // «доброжелательна», «доброжелательны» — never as the full form it was.
        var sources = new List<string> { suggestions[0] };
        sources.AddRange(suggestions.Skip(1).Take(2).Where(IsShortOrComparative));
        foreach (var form in sources.SelectMany(SiblingForms))
        {
            if (pool.Contains(form, StringComparer.OrdinalIgnoreCase)) continue;
            // Other forms of the same word may sit one edit further from a truncated typo —
            // «времч» is three from «времени» — and they only ever replace a definite misfit.
            if (Distance(typed.ToLowerInvariant(), form.ToLowerInvariant()) > 3) continue;
            pool.Add(RussianTokensCase(typed, form));
        }

        var scores = pool.Select(c => Score(text, tokens, tokenIndex, c)).ToList();

        // Only a definite misfit is replaced, and only by a definite fit. A candidate the
        // morphology cannot analyse — «Телеграм», «аккаунту», a pronoun — scores zero, and zero
        // is "no opinion", not evidence against it; letting any fitting form overtake it turned
        // «в Телеграм» into «в Телеграммы».
        if (scores[0] >= 0) return suggestions;

        var topNumbers = _morphology.Nominal(suggestions[0]).Readings.Select(r => r.Number).ToHashSet();
        var bestIndex = 0;
        for (var i = 1; i < pool.Count; i++)
        {
            if (scores[i] <= 0) continue;
            if (bestIndex == 0 || scores[i] > scores[bestIndex])
            {
                bestIndex = i;
                continue;
            }

            // Equal fit: the form keeping the number the lexicon's choice had — «нет времени»,
            // not «нет времён».
            if (scores[i] == scores[bestIndex]
                && _morphology.Nominal(pool[i]).Readings.Any(r => topNumbers.Contains(r.Number))
                && !_morphology.Nominal(pool[bestIndex]).Readings.Any(r => topNumbers.Contains(r.Number)))
            {
                bestIndex = i;
            }
        }

        if (bestIndex == 0) return suggestions;

        var reordered = new List<string> { pool[bestIndex] };
        reordered.AddRange(suggestions.Where(s => !string.Equals(s, pool[bestIndex], StringComparison.OrdinalIgnoreCase)));
        return reordered;
    }

    /// <summary>
    /// True when the modifier agrees with the noun in a reading its word actually spells this way.
    /// </summary>
    /// <remarks>
    /// Readings are derived from endings, and the ending cannot tell stress: «-ой» is a
    /// masculine nominative for «молодой» but not for «доброжелательный», so both
    /// «доброжелательной» and «доброжелательный» read as agreeing with «человек». The word's own
    /// form for that reading — its lemma inflected — settles which one the language writes.
    /// </remarks>
    private bool AgreesAsWritten(string candidate, RuAnalysis analysis, RuAnalysis noun)
    {
        if (!analysis.AgreesWith(noun)) return false;

        var lemma = _morphology.Lemma(candidate);
        foreach (var reading in analysis.Readings)
        {
            var single = analysis with { Readings = [reading] };
            if (!single.AgreesWith(noun)) continue;

            // The masculine nominative of an adjective is its lemma; «-ой» is that form only
            // for words whose lemma ends in «-ой» («молодой»), never for «доброжелательный».
            var masculineBase = reading.Number == RuNumber.Sing && reading.Gender == RuGender.Masc
                                && reading.Case is RuCase.Nom or RuCase.Acc;
            if (masculineBase && lemma is { Length: > 0 }
                && !string.Equals(lemma, candidate, StringComparison.OrdinalIgnoreCase)
                && _morphology.IsModifier(candidate))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    private bool IsShortOrComparative(string word)
    {
        var pos = _morphology.PartOfSpeech(word.ToLowerInvariant());
        return pos is RussianPartOfSpeech.AdjectiveShort or RussianPartOfSpeech.Comparative
               || pos == RussianPartOfSpeech.Unknown && RussianMorphology.IsComparativeShaped(word);
    }

    /// <summary>The other case and number forms of <paramref name="word"/>'s noun or adjective.</summary>
    private IEnumerable<string> SiblingForms(string word)
    {
        var analysis = _morphology.Nominal(word);

        // A short adjective or comparative has no case forms of its own; its full adjective
        // does, and is what a typo before a noun usually meant: «доброжелательнй человек».
        if (analysis.IsEmpty
            && IsShortOrComparative(word)
            && _morphology.Lemma(word) is { Length: > 0 } full
            && !string.Equals(full, word, StringComparison.OrdinalIgnoreCase))
        {
            word = full;
            analysis = _morphology.Nominal(word);
            // Inflect never returns the word it is given, so the full form itself goes first.
            yield return full;
        }

        if (analysis.IsEmpty) yield break;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { word };
        foreach (var number in new[] { RuNumber.Sing, RuNumber.Plur })
        {
            foreach (var kase in new[] { RuCase.Nom, RuCase.Gen, RuCase.Dat, RuCase.Acc, RuCase.Ins, RuCase.Loc })
            {
                var genders = number == RuNumber.Plur || analysis.LexicalGender != RuGender.None
                    ? new[] { number == RuNumber.Plur ? RuGender.None : analysis.LexicalGender }
                    : new[] { RuGender.Masc, RuGender.Fem, RuGender.Neut };
                foreach (var gender in genders)
                {
                    var form = _morphology.Inflect(word, new RuReading(kase, number, gender));
                    if (form is not null && seen.Add(form)) yield return form;
                }
            }
        }
    }

    private static int? Left(string text, IReadOnlyList<RussianToken> tokens, int index)
        => index > 0 && RussianTokens.OnlySpacesBetween(text, tokens[index - 1], tokens[index]) ? index - 1 : null;

    private static int? Right(string text, IReadOnlyList<RussianToken> tokens, int index)
        => index + 1 < tokens.Count && RussianTokens.OnlySpacesBetween(text, tokens[index], tokens[index + 1]) ? index + 1 : null;

    private static string RussianTokensCase(string typed, string form) => RussianTokens.MatchLeadingCase(typed, form);

    /// <summary>Optimal string alignment distance (Damerau with adjacent transpositions).</summary>
    internal static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = RussianFormIndex.Fold(a[i - 1]) == RussianFormIndex.Fold(b[j - 1]) ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
                }
            }
        }

        return d[a.Length, b.Length];
    }
}
