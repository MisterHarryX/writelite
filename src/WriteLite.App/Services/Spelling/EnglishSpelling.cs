using WriteLite.Models;

namespace WriteLite.Services.Spelling;

/// <summary>
/// English spelling for English sentences, on the bundled en_US Hunspell dictionary.
/// </summary>
/// <remarks>
/// <para>The fast lane's half of English support: underlines appear as soon as the word is typed,
/// before the language engine (which checks English grammar and has a context-aware speller of
/// its own) answers. Where both find the same word, the card keeps the engine's suggestion — see
/// <c>IssueDeduplicationService.OneSpellingCardPerWord</c>.</para>
///
/// <para>Two things are deliberately not flagged: capitalised words inside a sentence (names,
/// products — «Dmitry», «Figma») and words in capitals («NASA»). A Russian word typed on the
/// English layout («ghbdtn») is still offered as a layout fix, because the Russian checker is
/// consulted first for every word the English dictionary does not know.</para>
/// </remarks>
public static class EnglishSpelling
{
    private static readonly Lazy<HunspellSpellingLexicon> Lexicon =
        new(() => HunspellSpellingLexicon.LoadEnglish(), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Settings switch («Проверять английский»).</summary>
    public static bool Enabled { get; set; } = true;

    public static bool IsKnown(string word)
    {
        var lexicon = Lexicon.Value;
        if (!lexicon.IsReady) return true;
        if (lexicon.ContainsExact(word) || lexicon.ContainsExact(word.ToLowerInvariant())) return true;

        // Only en_US ships, so British spelling — «colour», «centre», «cancelled»,
        // «organise», «catalogue» — read as typos and were even auto-"fixed" to American.
        // A British form is accepted when its American counterpart is a known word.
        foreach (var american in AmericanCounterparts(word.ToLowerInvariant()))
        {
            if (lexicon.ContainsExact(american)) return true;
        }

        return false;
    }

    /// <summary>The American spellings a British word may correspond to.</summary>
    internal static IEnumerable<string> AmericanCounterparts(string word)
    {
        if (word.Length < 4) yield break;

        // colour → color, neighbours → neighbors, favourite → favorite
        if (word.Contains("our", StringComparison.Ordinal))
            yield return word.Replace("our", "or", StringComparison.Ordinal);
        // centre → center, theatres → theaters. A listed set: a general «re → er» would also
        // accept swapped-letter typos such as «aftre» or «othre».
        if (BritishRe.Contains(word))
            yield return word.EndsWith("res", StringComparison.Ordinal) ? word[..^3] + "ers" : word[..^2] + "er";
        // cancelled → canceled, travelling → traveling, jeweller → jeweler. Only before
        // these endings: a bare «ll → l» would accept the real typo «untill».
        foreach (var (british, american) in DoubledL)
        {
            if (word.EndsWith(british, StringComparison.Ordinal) && word.Length > british.Length + 2)
                yield return word[..^british.Length] + american;
        }
        // organise → organize, realised → realized, organisation → organization
        foreach (var (british, american) in IseEndings)
        {
            if (word.EndsWith(british, StringComparison.Ordinal) && word.Length > british.Length + 2)
                yield return word[..^british.Length] + american;
        }
        // catalogue → catalog, dialogue → dialog
        if (word.EndsWith("ogue", StringComparison.Ordinal))
            yield return word[..^2];
        // defence → defense, licence → license, offences → offenses
        if (word.EndsWith("ence", StringComparison.Ordinal))
            yield return word[..^4] + "ense";
        if (word.EndsWith("ences", StringComparison.Ordinal))
            yield return word[..^5] + "enses";
        // grey, programme, aluminium, tyre are single words; listed rather than ruled
        switch (word)
        {
            case "grey": yield return "gray"; break;
            case "programme": yield return "program"; break;
            case "programmes": yield return "programs"; break;
            case "tyre": yield return "tire"; break;
            case "tyres": yield return "tires"; break;
            case "aluminium": yield return "aluminum"; break;
            case "cheque": yield return "check"; break;
            case "kerb": yield return "curb"; break;
        }
    }

    private static readonly HashSet<string> BritishRe = new(StringComparer.Ordinal)
    {
        "centre", "centres", "theatre", "theatres", "metre", "metres", "litre", "litres",
        "fibre", "fibres", "calibre", "sabre", "spectre", "sombre", "lustre", "meagre",
        "kilometre", "kilometres", "centimetre", "centimetres", "millimetre", "millimetres",
        "manoeuvre", "manoeuvres", "goitre", "mitre", "ochre", "sceptre", "louvre",
    };

    private static readonly (string British, string American)[] DoubledL =
    [
        ("lled", "led"), ("lling", "ling"), ("ller", "ler"), ("llers", "lers"), ("llery", "lery"),
    ];

    private static readonly (string British, string American)[] IseEndings =
    [
        ("ise", "ize"), ("ised", "ized"), ("ises", "izes"), ("ising", "izing"),
        ("isation", "ization"), ("isations", "izations"), ("iser", "izer"), ("isers", "izers"),
        ("yse", "yze"), ("ysed", "yzed"), ("yses", "yzes"), ("ysing", "yzing"),
    ];

    /// <summary>
    /// True when the word is the stem of a contraction: «doesn» in «doesn't», «couldn» in
    /// «couldn’t». The tokenizer stops at the apostrophe, so the stem used to be checked on
    /// its own and reported as a typo.
    /// </summary>
    internal static bool IsContractionStem(string text, int start, string word)
    {
        var end = start + word.Length;
        if (end + 1 >= text.Length) return false;
        if (text[end] is not ('\'' or '’' or 'ʼ')) return false;
        if (!char.IsLetter(text[end + 1])) return false;

        var tail = new string(text.Skip(end + 1).TakeWhile(char.IsLetter).ToArray());
        return IsKnown(word + "'" + tail) || IsKnown(word + tail)
               || tail.Equals("t", StringComparison.OrdinalIgnoreCase) && word.EndsWith("n", StringComparison.OrdinalIgnoreCase);
    }

    public static TextIssue? TryCreateIssue(
        string text,
        int start,
        string word,
        Func<string, SpellingLanguage, CancellationToken, SpellCheckResult> russianCheck,
        CancellationToken cancellationToken)
    {
        if (word.Length < 2) return null;
        if (word.All(char.IsUpper)) return null;
        if (IsContractionStem(text, start, word)) return null;
        // Capitalised words are names more often than typos («Dmitry», «Figma»); the language
        // engine still checks them with its own, context-aware speller.
        if (char.IsUpper(word[0])) return null;
        if (IsKnown(word)) return null;

        // «ghbdtn» in an English sentence is still Russian on the wrong layout.
        var russian = russianCheck(word, SpellingLanguage.Russian, cancellationToken);
        var layout = russian.Suggestions.FirstOrDefault(s => s.Any(SpellTextAnalyzer.IsRussianLetter));
        if (layout is not null)
        {
            return new TextIssue(
                start, word.Length, word, layout,
                "Возможно, выбрана не та раскладка",
                "Латинские клавиши образуют известное русское слово. Проверьте вариант перед применением.",
                IssueCategory.Orthography, IssueSeverity.Warning,
                CanApplyAutomatically: false,
                RuleId: "ru.spelling.keyboard-layout",
                LinguisticCategory: LinguisticIssueCategory.Typo,
                Confidence: 0.8);
        }

        // Hunspell also proposes splits («me-sage», «mes age»); a typo inside one word is fixed
        // inside one word.
        var suggestions = Lexicon.Value.Suggest(word, 6)
            .Where(s => !s.Contains(' ') && !s.Contains('-'))
            .Take(3)
            .ToList();
        if (suggestions.Count == 0) return null;
        var best = char.IsUpper(word[0]) && suggestions[0].Length > 0
            ? char.ToUpperInvariant(suggestions[0][0]) + suggestions[0][1..]
            : suggestions[0];
        if (string.Equals(best, word, StringComparison.Ordinal)) return null;

        var others = suggestions.Skip(1).Where(s => !string.Equals(s, best, StringComparison.OrdinalIgnoreCase)).ToList();
        var explanation = $"Слова «{word}» нет в английском словаре. Скорее всего, имелось в виду «{best}»."
                          + (others.Count > 0 ? $" Другие варианты: {string.Join(", ", others.Select(o => $"«{o}»"))}." : string.Empty);
        return new TextIssue(
            start, word.Length, word, best,
            "Опечатка в английском",
            explanation,
            IssueCategory.Orthography, IssueSeverity.Warning,
            CanApplyAutomatically: false,
            RuleId: "en.spelling.typo",
            LinguisticCategory: LinguisticIssueCategory.Typo,
            Confidence: 0.8);
    }

    private static bool IsSentenceStart(string text, int index)
    {
        for (var i = index - 1; i >= 0; i--)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c) || c is '"' or '«' or '(' or '\'') continue;
            return c is '.' or '!' or '?' or '…' or '\n';
        }

        return true;
    }
}
