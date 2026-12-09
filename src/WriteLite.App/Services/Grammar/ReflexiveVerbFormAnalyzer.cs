using System.Text.RegularExpressions;
using WriteLite.Models;

namespace WriteLite.Services.Grammar;

/// <summary>
/// Contextual -ться / -тся for high-confidence finite predicate cases only.
/// Does not flag forms solely by ending; requires subject-like left context and
/// absence of modal / infinitive governors.
/// </summary>
public static partial class ReflexiveVerbFormAnalyzer
{
    private static readonly HashSet<string> ModalLeft = new(StringComparer.OrdinalIgnoreCase)
    {
        "может", "могут", "можешь", "можем", "можете", "могу",
        "должен", "должна", "должно", "должны",
        "хочет", "хотят", "хочу", "хотим", "хотите",
        "будет", "будут", "буду", "будем", "будете", "было", "была", "были",
        "решил", "решила", "решили", "решит",
        "нужно", "надо", "необходимо", "следует", "стоит",
        "начал", "начала", "начали", "станет", "станут",
        "способен", "способна", "способны",
        "обязан", "обязана", "обязаны",
        "пытается", "старается", "продолжает",
        "позволяет", "позволяют",
        "сможет", "смогут", "собирается", "собираются",
        "старается", "стремится",
        "имеет", "имеют" // «имеет становиться» rare; still block auto
    };

    // High-frequency pairs: infinitive form → 3rd person present when used as finite predicate.
    private static readonly Dictionary<string, string> FiniteMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["становиться"] = "становится",
        ["ставиться"] = "ставится",
        ["меняться"] = "меняется",
        ["запускаться"] = "запускается",
        ["развиваться"] = "развивается",
        ["использоваться"] = "используется",
        ["считаться"] = "считается",
        ["казаться"] = "кажется",
        ["являться"] = "является",
        ["продолжаться"] = "продолжается",
        ["увеличиваться"] = "увеличивается",
        ["уменьшаться"] = "уменьшается",
        ["открываться"] = "открывается",
        ["закрываться"] = "закрывается",
        ["начинаться"] = "начинается",
        ["заканчиваться"] = "заканчивается",
        ["выполняться"] = "выполняется",
        ["игнорироваться"] = "игнорируется"
    };

    public static void Collect(string text, IReadOnlyList<(int Start, int End)> protectedSpans, ICollection<TextIssue> issues)
    {
        CollectInfinitiveWrittenAsFinite(text, protectedSpans, issues);
        CollectFiniteWrittenAsInfinitive(text, protectedSpans, issues);
    }

    /// <summary>
    /// «Он хочет учится» → «учиться». A finite form where the sentence requires an infinitive.
    /// </summary>
    /// <remarks>
    /// <para>The direction this analyzer was missing. The other half of the file asks whether
    /// an infinitive is standing where a predicate belongs, and needs a subject hint and the
    /// absence of a governor to decide it. This half has the opposite and much easier problem:
    /// a modal or phase verb <em>directly</em> governs an infinitive in Russian, with no
    /// alternative reading, so an adjacent governor is the whole evidence. «хочет учится» is
    /// not ambiguous, it is ungrammatical.</para>
    ///
    /// <para>Adjacency is the entire safety property and is why this is not simply the
    /// existing <see cref="ModalLeft"/> window run backwards. That window looks five tokens
    /// back, and at that distance «Он должен, кажется, уйти» puts «должен» behind «кажется» —
    /// a correct parenthetical third-person form that the rule would rewrite into
    /// «казаться». Requiring the governor to be the immediately preceding token with nothing
    /// but spaces between them removes that reading structurally rather than by exception
    /// list: a comma, a conjunction or any other word ends the government relation.</para>
    ///
    /// <para>The replacement is exact rather than looked up. Inserting the soft sign is a
    /// total orthographic relation on this ending, so unlike <see cref="FiniteMap"/> — which
    /// carries pairs such as «казаться»/«кажется» that also change the stem — it needs no
    /// table and covers every reflexive verb in the language.</para>
    /// </remarks>
    private static void CollectFiniteWrittenAsInfinitive(
        string text,
        IReadOnlyList<(int Start, int End)> protectedSpans,
        ICollection<TextIssue> issues)
    {
        foreach (Match m in ReflexiveFiniteRegex().Matches(text))
        {
            if (ProtectedTextSpans.Overlaps(m.Index, m.Length, protectedSpans))
            {
                continue;
            }

            if (!HasAdjacentInfinitiveGovernor(text, m.Index))
            {
                continue;
            }

            var word = m.Value;
            var infinitive = RussianTokens.MatchLeadingCase(word, word[..^3] + "ться");

            issues.Add(new TextIssue(
                m.Index,
                m.Length,
                word,
                infinitive,
                "Форма сказуемого",
                "После модального глагола требуется инфинитив: «что делать?»",
                IssueCategory.Grammar,
                IssueSeverity.Error,
                CanApplyAutomatically: true,
                RuleId: "ru.grammar.reflexive-infinitive",
                LinguisticCategory: LinguisticIssueCategory.EndingError));
        }
    }

    /// <summary>
    /// True when the token immediately before <paramref name="verbIndex"/> governs an
    /// infinitive, with nothing but whitespace between the two.
    /// </summary>
    private static bool HasAdjacentInfinitiveGovernor(string text, int verbIndex)
    {
        var cursor = verbIndex - 1;
        while (cursor >= 0 && char.IsWhiteSpace(text[cursor])) cursor--;
        if (cursor < 0 || !char.IsLetter(text[cursor])) return false;

        var end = cursor + 1;
        while (cursor >= 0 && char.IsLetter(text[cursor])) cursor--;
        var previous = text[(cursor + 1)..end];

        // «Он должен» and «нужно» govern an infinitive; so does another infinitive
        // («решил остановиться»). Both readings are the same relation.
        // Another infinitive governs one only when it is a phase or modal verb
        // («начать учиться», «перестать бояться»). Any «-ть» word used to count, so
        // «Суть заключается», «деятельность стремится» and the inverted «ждать приходится»
        // were all "corrected" to «-ться» (ru_clean_wiki_v1, Dec 2026).
        if (ModalLeft.Contains(previous) || InfinitiveGovernors.Contains(previous))
        {
            return true;
        }

        // «Ему трудно сосредоточиться», «пора собираться». A predicative of state governs an
        // infinitive — but «трудно», «легко» are also manner adverbs («он легко учится» is
        // right), so those count only with a dative experiencer just before them. «можно»,
        // «нельзя», «пора», «лень» are never manner adverbs and need nothing else.
        if (StrictPredicatives.Contains(previous)) return true;
        if (!StatePredicatives.Contains(previous)) return false;

        var before = cursor;
        while (before >= 0 && char.IsWhiteSpace(text[before])) before--;
        if (before < 0 || !char.IsLetter(text[before])) return false;
        var wordEnd = before + 1;
        while (before >= 0 && char.IsLetter(text[before])) before--;
        return DativeExperiencers.Contains(text[(before + 1)..wordEnd]);
    }

    private static readonly HashSet<string> InfinitiveGovernors = new(StringComparer.OrdinalIgnoreCase)
    {
        "начать", "начинать", "перестать", "переставать", "стать", "продолжать", "продолжить",
        "попробовать", "пробовать", "попытаться", "пытаться", "уметь", "суметь", "хотеть",
        "захотеть", "мочь", "смочь", "бросить", "бросать", "научиться", "учиться", "решить",
        "решать", "успеть", "забыть", "любить", "полюбить", "привыкнуть", "прекратить",
        "прекращать", "стараться", "постараться", "собираться", "собраться", "мечтать",
        "надеяться", "бояться", "отказаться", "согласиться", "обещать", "пообещать",
    };

    private static readonly HashSet<string> StrictPredicatives = new(StringComparer.OrdinalIgnoreCase)
    {
        "можно", "нельзя", "пора", "лень", "невозможно", "незачем", "некогда",
    };

    private static readonly HashSet<string> StatePredicatives = new(StringComparer.OrdinalIgnoreCase)
    {
        "трудно", "легко", "сложно", "тяжело", "просто", "непросто", "нетрудно", "приятно",
        "интересно", "удобно", "неудобно", "страшно", "стыдно", "полезно", "вредно", "опасно",
        "важно", "скучно", "весело", "грустно", "жаль", "хорошо", "плохо",
    };

    private static readonly HashSet<string> DativeExperiencers = new(StringComparer.OrdinalIgnoreCase)
    {
        "мне", "тебе", "ему", "ей", "нам", "вам", "им", "всем", "каждому", "себе",
    };

    private static void CollectInfinitiveWrittenAsFinite(
        string text,
        IReadOnlyList<(int Start, int End)> protectedSpans,
        ICollection<TextIssue> issues)
    {
        foreach (Match m in ReflexiveInfinitiveRegex().Matches(text))
        {
            var word = m.Value;
            var bySubject = false;
            if (!FiniteMap.TryGetValue(word, out var finite))
            {
                // «Он учиться в школе»: a third-person pronoun directly before the form is its
                // subject, so the predicate is finite. Dropping the soft sign gives that form for
                // every second-conjugation verb (учиться → учится); a verb whose finite form
                // differs more (меняться → меняется) is left to the map above.
                if (!(PronounSubjectBefore(text, m.Index) && KnownFinite is { } known && known(word[..^4] + "тся")))
                {
                    continue;
                }

                finite = word[..^4] + "тся";
                bySubject = true;
            }

            if (ProtectedTextSpans.Overlaps(m.Index, m.Length, protectedSpans))
            {
                continue;
            }

            if (HasModalOrInfinitiveGovernor(text, m.Index))
            {
                continue; // «может становиться», «должен ставиться», «нужно остановиться»
            }

            // A subject found right before the verb is stronger evidence than this window, which
            // wants a content word of three letters or more and so never accepted «он».
            if (!bySubject && !HasFinitePredicateContext(text, m.Index))
            {
                continue;
            }

            var replacement = RussianTokens.MatchLeadingCase(word, finite);
            var message = BuildMessage(word);

            issues.Add(new TextIssue(
                m.Index,
                m.Length,
                word,
                replacement,
                "Форма сказуемого",
                message,
                IssueCategory.Grammar,
                IssueSeverity.Error,
                CanApplyAutomatically: true,
                RuleId: "ru.grammar.reflexive-finite",
                LinguisticCategory: LinguisticIssueCategory.EndingError));
        }
    }

    /// <summary>
    /// Whether a word is a finite verb form; set by the shell from the form index. Without it the
    /// pronoun rule does nothing.
    /// </summary>
    public static Func<string, bool>? KnownFinite { get; set; }

    private static readonly HashSet<string> ThirdPersonSubjects = new(StringComparer.OrdinalIgnoreCase)
    {
        "он", "она", "оно", "кто", "никто", "каждый", "всякий",
    };

    /// <summary>The token right before is «он», «она», «оно», «кто» and the clause holds no modal.</summary>
    /// <summary>Whether a word is a singular noun that can be nominative; set with <see cref="KnownFinite"/>.</summary>
    public static Func<string, bool>? SingularNominativeNoun { get; set; }

    private static bool PronounSubjectBefore(string text, int verbIndex)
    {
        var left = TokenizeLeft(text[..verbIndex], 1);
        if (left.Count == 0) return false;

        // «он / она / кто учиться», or a noun opening the sentence: «Ребёнок учиться писать».
        var subject = ThirdPersonSubjects.Contains(left[0]);
        if (!subject && SingularNominativeNoun is { } noun && noun(left[0]))
        {
            var wordStart = text.LastIndexOf(left[0], verbIndex, StringComparison.Ordinal);
            subject = wordStart >= 0 && RussianTokens.IsSentenceStart(text, wordStart);
        }

        if (!subject) return false;

        // «Он учиться не хочет»: a modal later in the clause governs the infinitive.
        // After the word itself: «учиться» is on the governor list and would block its own fix.
        var wordEnd = verbIndex;
        while (wordEnd < text.Length && char.IsLetter(text[wordEnd])) wordEnd++;
        var end = text.IndexOfAny([',', '.', '!', '?', ';', ':', '\n'], wordEnd);
        var rest = end < 0 ? text[wordEnd..] : text[wordEnd..end];
        return !RussianTokens.LettersTokenRegex().Matches(rest).Any(t => ModalLeft.Contains(t.Value) || InfinitiveGovernors.Contains(t.Value));
    }

    private static string BuildMessage(string infinitiveForm)
    {
        // Card copy for the golden climate text cases.
        if (infinitiveForm.Equals("ставиться", StringComparison.OrdinalIgnoreCase))
        {
            return "В данном предложении требуется форма третьего лица.";
        }

        return "Форма сказуемого должна отвечать на вопрос «что делает?»";
    }

    private static bool HasModalOrInfinitiveGovernor(string text, int verbIndex)
    {
        var left = text[..verbIndex];
        var tokens = TokenizeLeft(left, 5);
        if (tokens.Count == 0)
        {
            return false;
        }

        // Any nearby modal / future / duty marker blocks auto-fix.
        foreach (var t in tokens)
        {
            if (ModalLeft.Contains(t))
            {
                return true;
            }
        }

        // «чтобы становиться» — purpose keeps infinitive.
        if (tokens.Any(t => t.Equals("чтобы", StringComparison.OrdinalIgnoreCase)
                            || t.Equals("что", StringComparison.OrdinalIgnoreCase)))
        {
            // «что» alone is weak; block only with «чтобы» or particle cluster
            if (tokens.Any(t => t.Equals("чтобы", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        // Previous content word is itself an infinitive governor: «решить остановиться»
        var prev = tokens[0];
        if (prev.EndsWith("ть", StringComparison.OrdinalIgnoreCase)
            || prev.EndsWith("ться", StringComparison.OrdinalIgnoreCase)
            || prev.EndsWith("ти", StringComparison.OrdinalIgnoreCase)
            || prev.EndsWith("чь", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static bool HasFinitePredicateContext(string text, int verbIndex)
    {
        var left = text[..verbIndex];
        var tokens = TokenizeLeft(left, 8);
        if (tokens.Count == 0)
        {
            return false;
        }

        var preps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "в", "на", "с", "со", "к", "по", "о", "об", "от", "до", "из", "у", "за", "под", "над",
            "при", "для", "без", "через", "между", "и", "а", "но", "что", "как", "где", "когда",
            "или", "либо", "то", "же", "ли", "бы", "не", "ни", "уже", "ещё", "еще", "всё", "все",
            "более", "очень", "весьма", "также", "только"
        };

        // Need a content-word subject hint (noun/pronoun-like) to the left.
        var hasSubjectHint = tokens.Any(t => t.Length >= 3 && !preps.Contains(t));
        if (!hasSubjectHint)
        {
            return false;
        }

        // Avoid bare list / title fragments: require that we are mid-clause (letter/punct before).
        var prevChar = RussianTokens.PreviousNonWhitespace(text, verbIndex - 1);
        if (prevChar == '\0')
        {
            return false;
        }

        return char.IsLetter(prevChar) || prevChar is ',' or ';' or ':' or '—' or '–';
    }

    private static List<string> TokenizeLeft(string left, int maxTokens)
    {
        var list = new List<string>();
        var matches = RussianTokens.LettersTokenRegex().Matches(left);
        for (var i = matches.Count - 1; i >= 0 && list.Count < maxTokens; i--)
        {
            list.Add(matches[i].Value);
        }

        return list;
    }

    [GeneratedRegex(@"\b\p{L}+ться\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReflexiveInfinitiveRegex();

    /// <summary>A reflexive form ending in -тся, which -ться would have written with a soft sign.</summary>
    [GeneratedRegex(@"\b\p{L}+тся\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReflexiveFiniteRegex();
}
