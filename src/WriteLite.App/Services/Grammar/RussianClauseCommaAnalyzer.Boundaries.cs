using WriteLite.Language.Russian;
using WriteLite.Models;

namespace WriteLite.Services.Grammar;

/// <summary>
/// Commas at clause boundaries the rest of the analyzer does not reach: after a fronted
/// subordinate clause, around a relative clause, between two clauses joined without a
/// conjunction, after an address, and around «пожалуйста».
/// </summary>
/// <remarks>
/// Added 2026-12-08. Each rule finds a boundary by structure — where one predicate's clause
/// ends and another's subject or predicate begins — and stays silent when the structure is not
/// there to see. Measured on the frozen corpus and on <c>ai/data/benchmark/ru_punct_dev_v1.jsonl</c>,
/// a separate set written with traps for each rule.
/// </remarks>
public sealed partial class RussianClauseCommaAnalyzer
{
    private void CollectBoundaryCommas(
        string text,
        List<RussianToken> tokens,
        IReadOnlyList<(int Start, int End)> protectedSpans,
        ICollection<TextIssue> issues)
    {
        CollectFrontedSubordinate(text, tokens, protectedSpans, issues);
        CollectRelativeClauses(text, tokens, protectedSpans, issues);
        CollectAsyndeticClauses(text, tokens, protectedSpans, issues);
        CollectAddressAndPlease(text, tokens, protectedSpans, issues);
    }

    // ================= fronted subordinate clause ==============================

    /// <summary>
    /// «Когда он пришёл было уже поздно» → «Когда он пришёл, было уже поздно»;
    /// «Если будет время позвони мне» → «Если будет время, позвони мне».
    /// </summary>
    /// <remarks>
    /// The subordinate clause opens the sentence with its conjunction and must contain its own
    /// predicate. The main clause is recognised by what can only open it once that predicate has
    /// been seen: another finite verb, an imperative, a nominative pronoun, a noun followed by a
    /// verb that agrees with it, or the correlative «то». Anything else — a comma already there,
    /// a second conjunction, the end of the sentence — and nothing is said.
    /// </remarks>
    private void CollectFrontedSubordinate(
        string text,
        List<RussianToken> tokens,
        IReadOnlyList<(int Start, int End)> protectedSpans,
        ICollection<TextIssue> issues)
    {
        for (var i = 0; i < tokens.Count; i++)
        {
            if (!RussianTokens.IsSentenceStart(text, tokens[i].Start)) continue;

            var bodyStart = SubordinatorLength(tokens, i);
            if (bodyStart == 0) continue;
            bodyStart += i;

            var sawPredicate = false;
            for (var k = bodyStart; k < tokens.Count; k++)
            {
                if (!RussianTokens.OnlySpacesBetween(text, tokens[k - 1], tokens[k])) break;

                var word = tokens[k].Value;
                var lower = word.ToLowerInvariant();

                if (sawPredicate && k > bodyStart)
                {
                    var opens = OpensMainClause(text, tokens, k, out var insertBefore);
                    if (insertBefore < 0) break;
                    if (opens)
                    {
                        AddCommaAfter(text, tokens[insertBefore - 1], protectedSpans, issues,
                            "Запятая после придаточной части",
                            $"Придаточная часть «{tokens[i].Value} …» стоит перед главной и отделяется от неё запятой.",
                            0.88);
                        break;
                    }
                }

                if (Conjunctions.Contains(lower) || Subordinators.Contains(lower)) break;
                if (IsFinite(word) || _morphology.IsImperative(word) && k > bodyStart) sawPredicate = true;
                if (PredicativeStateWords.Contains(lower)) sawPredicate = true;
            }
        }
    }

    /// <summary>The number of tokens the subordinator at <paramref name="i"/> spans, or 0.</summary>
    private static int SubordinatorLength(List<RussianToken> tokens, int i)
    {
        var first = tokens[i].Value.ToLowerInvariant();
        var second = i + 1 < tokens.Count ? tokens[i + 1].Value.ToLowerInvariant() : string.Empty;
        var third = i + 2 < tokens.Count ? tokens[i + 2].Value.ToLowerInvariant() : string.Empty;

        if (first is "так" && second is "как") return 2;
        if (first is "как" && second is "только") return 2;
        if (first is "после" && second is "того" && third is "как") return 3;
        if (first is "перед" && second is "тем" && third is "как") return 3;
        if (first is "с" && second is "тех" && third is "пор") return 3;
        return FrontedSubordinators.Contains(first) ? 1 : 0;
    }

    private static readonly HashSet<string> FrontedSubordinators = new(StringComparer.OrdinalIgnoreCase)
    {
        "если", "когда", "хотя", "пока", "поскольку", "едва", "ежели", "коли",
    };

    private static readonly HashSet<string> Subordinators = new(StringComparer.OrdinalIgnoreCase)
    {
        "если", "когда", "хотя", "пока", "поскольку", "потому", "чтобы", "который", "которая",
        "которое", "которые", "которого", "которой", "которому", "которым", "котором", "которых",
        "которую", "которыми", "где", "куда", "откуда", "как",
    };

    /// <summary>Predicative words that head an impersonal clause: «холодно», «можно», «надо».</summary>
    private static readonly HashSet<string> PredicativeStateWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "можно", "нельзя", "надо", "нужно", "пора", "жаль", "лень", "некогда",
    };

    /// <summary>
    /// True when the token at <paramref name="k"/> can only be the start of a new clause, given
    /// that the clause before it already has its predicate. <paramref name="insertBefore"/> is
    /// the token the comma goes in front of.
    /// </summary>
    private bool OpensMainClause(string text, List<RussianToken> tokens, int k, out int insertBefore)
    {
        insertBefore = k;
        var word = tokens[k].Value;
        var lower = word.ToLowerInvariant();

        if (lower == "то") return true;
        if (_morphology.IsImperative(word)) return true;

        // A nominative pronoun after the subordinate predicate is the main clause's subject. When
        // its verb cannot be confirmed the boundary is still here and nowhere later, so the scan
        // stops rather than placing the comma further on — «Хотя было холодно мы всё равно
        // пошли» once got «всё равно, пошли».
        if (RussianTokens.NominativePronouns.Contains(lower))
        {
            if (NextIsPredicateOf(text, tokens, k)) return true;
            insertBefore = -1;
            return false;
        }

        // Two finite verbs side by side that cannot share a subject: «Когда он пришёл было уже
        // поздно» — the second is the impersonal main clause.
        if (IsFinite(word) && IsFinite(tokens[k - 1].Value)
            && _morphology.Verb(word) is { } second && _morphology.Verb(tokens[k - 1].Value) is { } first
            && (first.Number != second.Number
                || first.IsPast && second.IsPast && first.Gender != second.Gender && first.Gender != RuGender.None && second.Gender != RuGender.None))
        {
            return true;
        }

        // A verb opens the main clause only when nothing of its own stands before it. After «не»,
        // «ничего», «никто» the main clause began earlier — «Хотя он старался у него ничего не
        // получилось» — at a point this scan cannot see, so no comma is offered at all.
        if (IsFinite(word) && !IsFinite(tokens[k - 1].Value))
        {
            var before = tokens[k - 1].Value.ToLowerInvariant();
            if (before == "не" || before.StartsWith("ни", StringComparison.Ordinal)) { insertBefore = -1; return false; }
            return true;
        }

        // A noun the next verb agrees with is that verb's subject, and so the start of its clause.
        if (_morphology.IsNoun(word) && !_morphology.IsProperName(word) && NextIsPredicateOf(text, tokens, k)
            && IsNominativeOnlyNoun(word))
        {
            return true;
        }

        return false;
    }

    // ================= relative clause =========================================

    /// <summary>
    /// «Книга которую ты дал очень интересная» → «Книга, которую ты дал, очень интересная».
    /// </summary>
    /// <remarks>
    /// The opening comma goes before «который» or before the preposition governing it. The
    /// closing one is placed only when the main clause visibly resumes after the relative
    /// clause's own predicate: with a finite verb, or with a predicate adjective agreeing with
    /// the word «который» refers to. Where that cannot be seen, only the opening comma is offered.
    /// </remarks>
    private void CollectRelativeClauses(
        string text,
        List<RussianToken> tokens,
        IReadOnlyList<(int Start, int End)> protectedSpans,
        ICollection<TextIssue> issues)
    {
        for (var i = 1; i < tokens.Count; i++)
        {
            if (!tokens[i].Value.StartsWith("котор", StringComparison.OrdinalIgnoreCase)) continue;
            if (_morphology.Nominal(tokens[i].Value).IsEmpty) continue;

            var open = i;
            if (Prepositions.Contains(tokens[i - 1].Value) && RussianTokens.OnlySpacesBetween(text, tokens[i - 1], tokens[i]))
            {
                open = i - 1;
            }

            if (open == 0) continue;
            var before = tokens[open - 1];
            if (!RussianTokens.OnlySpacesBetween(text, before, tokens[open])) continue;
            if (Conjunctions.Contains(before.Value)) continue;

            // The opening comma is the subordinate-comma rule's; offering it here as well showed
            // the same comma twice in two shapes. This rule adds the closing one.

            // The antecedent: the nearest noun before the opening.
            var antecedent = -1;
            for (var a = open - 1; a >= 0 && open - a <= 3; a--)
            {
                if (_morphology.IsNoun(tokens[a].Value)) { antecedent = a; break; }
            }

            if (antecedent < 0) continue;

            var sawPredicate = false;
            for (var k = i + 1; k < tokens.Count; k++)
            {
                if (!RussianTokens.OnlySpacesBetween(text, tokens[k - 1], tokens[k])) break;
                var word = tokens[k].Value;

                if (sawPredicate && ResumesMainClause(tokens, antecedent, k))
                {
                    AddCommaAfter(text, tokens[k - 1], protectedSpans, issues,
                        "Запятая после придаточного определительного",
                        "Придаточная часть со словом «который» закончилась; перед продолжением главной части ставится запятая.",
                        0.84);
                    break;
                }

                if (IsFinite(word)) sawPredicate = true;
            }
        }
    }

    /// <summary>The main clause resuming at <paramref name="k"/> with the antecedent's predicate.</summary>
    private bool ResumesMainClause(List<RussianToken> tokens, int antecedent, int k)
    {
        var subject = _morphology.Nominal(tokens[antecedent].Value);
        var word = tokens[k].Value;

        if (_morphology.Verb(word) is { IsInfinitive: false } verb && IsFinite(word))
        {
            foreach (var r in subject.Readings)
            {
                if (r.Case != RuCase.Nom || r.Number != verb.Number) continue;
                if (!verb.IsPast || verb.Number == RuNumber.Plur || verb.Gender == RuGender.None
                    || verb.Gender == (subject.LexicalGender != RuGender.None ? subject.LexicalGender : r.Gender))
                {
                    return true;
                }
            }

            return false;
        }

        // «… очень интересная»: a degree adverb and a full adjective agreeing with the antecedent
        // in the nominative, with nothing after it to modify.
        var a = k;
        if (DegreeWords.Contains(word) && a + 1 < tokens.Count) a++;
        if (_morphology.PartOfSpeech(tokens[a].Value) != RussianPartOfSpeech.AdjectiveFull) return false;
        if (a + 1 < tokens.Count && (_morphology.IsNoun(tokens[a + 1].Value) || _morphology.IsModifier(tokens[a + 1].Value))) return false;

        var adjective = _morphology.Nominal(tokens[a].Value);
        foreach (var r in adjective.Readings)
        {
            if (r.Case != RuCase.Nom) continue;
            foreach (var s in subject.Readings)
            {
                if (s.Case != RuCase.Nom || s.Number != r.Number) continue;
                if (r.Number == RuNumber.Plur) return true;
                var g = subject.LexicalGender != RuGender.None ? subject.LexicalGender : s.Gender;
                if (r.Gender == g) return true;
            }
        }

        return false;
    }

    /// <summary>Particles that stand between a subject and its verb: «мы всё равно пошли».</summary>
    private static readonly HashSet<string> PreverbalParticles = new(StringComparer.OrdinalIgnoreCase)
    {
        "не", "всё", "все", "равно", "уже", "же", "тоже", "ещё", "даже", "только", "лишь", "так",
    };

    private static readonly HashSet<string> DegreeWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "очень", "слишком", "весьма", "крайне", "довольно", "совсем", "совершенно", "ужасно",
        "невероятно", "чересчур", "такой", "такая", "такое", "такие",
    };

    // ================= clauses joined without a conjunction ====================

    /// <summary>
    /// «Лето прошло быстро осень наступила незаметно» → «… быстро, осень наступила …».
    /// </summary>
    /// <remarks>
    /// Two predicative cores side by side need a mark between them. The left clause must have a
    /// finite verb; the right one starts with a subject that cannot be the left verb's object — a
    /// nominative pronoun or a noun with no accusative reading — and is followed by a verb that
    /// agrees with it. If the left verb would agree with that subject too, it may be an inverted
    /// subject of the left clause, and nothing is said unless the left clause already has one.
    /// «только» or «лишь» in front of the new subject takes the comma before it.
    /// </remarks>
    private void CollectAsyndeticClauses(
        string text,
        List<RussianToken> tokens,
        IReadOnlyList<(int Start, int End)> protectedSpans,
        ICollection<TextIssue> issues)
    {
        for (var k = 2; k + 1 < tokens.Count; k++)
        {
            var word = tokens[k].Value;
            var lower = word.ToLowerInvariant();
            var pronoun = RussianTokens.NominativePronouns.Contains(lower);
            if (!pronoun && !(_morphology.IsNoun(word) && !_morphology.IsProperName(word)
                              && _morphology.Nominal(word).CanBe(RuCase.Nom))) continue;
            if (!NextIsPredicateOf(text, tokens, k)) continue;
            var accusativeShaped = !pronoun && !IsNominativeOnlyNoun(word);

            var insertBefore = k;
            if (tokens[k - 1].Value is "только" or "лишь" && RussianTokens.OnlySpacesBetween(text, tokens[k - 1], tokens[k]))
            {
                insertBefore = k - 1;
            }

            if (insertBefore == 0) continue;
            var previous = tokens[insertBefore - 1];
            if (!RussianTokens.OnlySpacesBetween(text, previous, tokens[insertBefore])) continue;
            if (Conjunctions.Contains(previous.Value) || Subordinators.Contains(previous.Value)
                || Prepositions.Contains(previous.Value)) continue;

            // The left clause: back to the last punctuation or sentence start, with a finite verb.
            var leftVerb = -1;
            var leftStart = insertBefore - 1;
            for (var j = insertBefore - 1; j >= 0; j--)
            {
                if (j < insertBefore - 1 && !RussianTokens.OnlySpacesBetween(text, tokens[j], tokens[j + 1])) break;
                leftStart = j;
                var lw = tokens[j].Value.ToLowerInvariant();
                if (Conjunctions.Contains(lw) || Subordinators.Contains(lw)) { leftVerb = -2; break; }
                if (leftVerb < 0 && IsFinite(tokens[j].Value)) leftVerb = j;
            }

            if (leftVerb < 0) continue;

            // The new subject must not be the left verb's own subject standing after it.
            if (AgreesWithSubject(tokens[leftVerb].Value, word) && !HasSubjectBefore(tokens, leftStart, leftVerb))
            {
                continue;
            }

            // A noun spelt alike in both direct cases could also be the left verb's object. It
            // is taken as a new subject only when the left verb would not agree with it either
            // — «Лето прошло быстро осень наступила», «было тихо только ветер шумел» — so the
            // left clause cannot be claiming it in any role the right verb also wants.
            if (accusativeShaped
                && (AgreesWithSubject(tokens[leftVerb].Value, word)
                    || _morphology.IsTransitiveVerb(tokens[leftVerb].Value) && !HasSubjectBefore(tokens, leftStart, leftVerb)))
            {
                continue;
            }

            AddCommaAfter(text, previous, protectedSpans, issues,
                "Запятая между частями сложного предложения",
                "Здесь соединены две части со своими подлежащими и сказуемыми; между ними нужна запятая "
                + "(или другой знак, например двоеточие или тире).",
                0.82);
        }
    }

    private bool HasSubjectBefore(List<RussianToken> tokens, int from, int verb)
    {
        for (var j = from; j < verb; j++)
        {
            var w = tokens[j].Value;
            if (RussianTokens.NominativePronouns.Contains(w)) return true;
            if (_morphology.IsNoun(w) && AgreesWithSubject(tokens[verb].Value, w)
                && _morphology.Nominal(w).Readings.Any(r => r.Case == RuCase.Nom)) return true;
        }

        return false;
    }

    // ================= address and «пожалуйста» ================================

    /// <summary>
    /// «Витя принеси пожалуйста стул» → «Витя, принеси, пожалуйста, стул»;
    /// «Иван Петрович вы забыли документы» → «Иван Петрович, вы забыли …».
    /// </summary>
    /// <remarks>
    /// A first name — optionally with a patronymic — opening the sentence and followed by an
    /// imperative or by «ты»/«вы» is an address. A name followed by an ordinary verb is the
    /// subject («Витя принёс стул») and is not touched. «Пожалуйста» inside a sentence is set
    /// off on both sides; opening one, after it.
    /// </remarks>
    private void CollectAddressAndPlease(
        string text,
        List<RussianToken> tokens,
        IReadOnlyList<(int Start, int End)> protectedSpans,
        ICollection<TextIssue> issues)
    {
        for (var i = 0; i + 1 < tokens.Count; i++)
        {
            if (!RussianTokens.IsSentenceStart(text, tokens[i].Start)) continue;
            if (!char.IsUpper(tokens[i].Value[0]) || !_morphology.IsFirstName(tokens[i].Value)) continue;

            var last = i;
            if (_morphology.IsPatronymic(tokens[i + 1].Value) && RussianTokens.OnlySpacesBetween(text, tokens[i], tokens[i + 1]))
            {
                last = i + 1;
            }

            if (last + 1 >= tokens.Count) continue;
            var next = tokens[last + 1];
            if (!RussianTokens.OnlySpacesBetween(text, tokens[last], next)) continue;

            var nextLower = next.Value.ToLowerInvariant();
            if (!_morphology.IsImperative(next.Value) && nextLower is not ("ты" or "вы")) continue;

            AddCommaAfter(text, tokens[last], protectedSpans, issues,
                "Обращение выделяется запятой",
                $"«{text.Substring(tokens[i].Start, tokens[last].Start + tokens[last].Length - tokens[i].Start)}» — "
                + "обращение к собеседнику, оно отделяется запятой.",
                0.88);
        }

        for (var i = 0; i < tokens.Count; i++)
        {
            if (!tokens[i].Value.Equals("пожалуйста", StringComparison.OrdinalIgnoreCase)) continue;

            if (i > 0 && !RussianTokens.IsSentenceStart(text, tokens[i].Start)
                && RussianTokens.OnlySpacesBetween(text, tokens[i - 1], tokens[i])
                && !Conjunctions.Contains(tokens[i - 1].Value))
            {
                AddCommaAfter(text, tokens[i - 1], protectedSpans, issues,
                    "«Пожалуйста» выделяется запятыми",
                    "Слово «пожалуйста» в середине предложения выделяется запятыми с обеих сторон.",
                    0.9);
            }

            if (i + 1 < tokens.Count && RussianTokens.OnlySpacesBetween(text, tokens[i], tokens[i + 1]))
            {
                AddCommaAfter(text, tokens[i], protectedSpans, issues,
                    "«Пожалуйста» выделяется запятыми",
                    "После слова «пожалуйста» ставится запятая, если предложение продолжается.",
                    0.9);
            }
        }
    }

    // ================= shared =================================================

    private bool IsFinite(string word)
        => BeForms.Contains(word)
           || _morphology.PartOfSpeech(word) == RussianPartOfSpeech.Verb
           && _morphology.Verb(word) is { IsInfinitive: false };

    /// <summary>
    /// Forms of «быть», which the index files as particles («было» of «чуть было не») and which
    /// are, in every clause this analyzer looks at, the predicate: «было уже поздно».
    /// </summary>
    private static readonly HashSet<string> BeForms = new(StringComparer.OrdinalIgnoreCase)
    {
        "был", "была", "было", "были", "буду", "будешь", "будет", "будем", "будете", "будут",
    };

    private bool IsNominativeOnlyNoun(string word)
    {
        var analysis = _morphology.Nominal(word);
        if (analysis.IsEmpty) return false;
        var nominative = false;
        foreach (var r in analysis.Readings)
        {
            if (r.Case == RuCase.Acc) return false;
            if (r.Case == RuCase.Nom) nominative = true;
        }

        return nominative;
    }

    /// <summary>The next word (or the one after an adverb) is a finite verb agreeing with this one as its subject.</summary>
    private bool NextIsPredicateOf(string text, List<RussianToken> tokens, int k)
    {
        for (var j = k + 1; j < tokens.Count && j <= k + 3; j++)
        {
            if (!RussianTokens.OnlySpacesBetween(text, tokens[j - 1], tokens[j])) return false;
            var w = tokens[j].Value;
            if (IsFinite(w)) return AgreesWithSubject(w, tokens[k].Value);
            if (_morphology.PartOfSpeech(w) != RussianPartOfSpeech.Adverb && !PreverbalParticles.Contains(w)) return false;
        }

        return false;
    }

    private static readonly Dictionary<string, (RuNumber Number, RuGender Gender, RuPerson Person)> SubjectPronouns =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["я"] = (RuNumber.Sing, RuGender.None, RuPerson.First),
            ["ты"] = (RuNumber.Sing, RuGender.None, RuPerson.Second),
            ["он"] = (RuNumber.Sing, RuGender.Masc, RuPerson.Third),
            ["она"] = (RuNumber.Sing, RuGender.Fem, RuPerson.Third),
            ["оно"] = (RuNumber.Sing, RuGender.Neut, RuPerson.Third),
            ["мы"] = (RuNumber.Plur, RuGender.None, RuPerson.First),
            ["вы"] = (RuNumber.Plur, RuGender.None, RuPerson.Second),
            ["они"] = (RuNumber.Plur, RuGender.None, RuPerson.Third),
        };

    private bool AgreesWithSubject(string verbWord, string subjectWord)
    {
        if (_morphology.Verb(verbWord) is not { IsInfinitive: false } verb) return false;

        IEnumerable<(RuNumber Number, RuGender Gender, RuPerson Person)> candidates;
        if (SubjectPronouns.TryGetValue(subjectWord, out var p))
        {
            candidates = [p];
        }
        else
        {
            var analysis = _morphology.Nominal(subjectWord);
            candidates = analysis.Readings
                .Where(r => r.Case == RuCase.Nom)
                .Select(r => (r.Number, r.Number == RuNumber.Plur ? RuGender.None : analysis.LexicalGender, RuPerson.Third))
                .ToList();
        }

        foreach (var (number, gender, person) in candidates)
        {
            if (verb.Number != number) continue;
            if (verb.IsPast)
            {
                if (verb.Gender == RuGender.None || gender == RuGender.None || verb.Gender == gender) return true;
                continue;
            }

            if (verb.Person == RuPerson.None || person == RuPerson.None || verb.Person == person) return true;
        }

        return false;
    }

    private static void AddCommaAfter(
        string text,
        RussianToken word,
        IReadOnlyList<(int Start, int End)> protectedSpans,
        ICollection<TextIssue> issues,
        string title,
        string explanation,
        double confidence)
    {
        if (ProtectedTextSpans.Overlaps(word.Start, word.Length, protectedSpans)) return;
        var end = word.Start + word.Length;
        if (end < text.Length && text[end] == ',') return;
        foreach (var existing in issues)
        {
            if (existing.Category == IssueCategory.Punctuation
                && existing.Start + existing.Length == end
                && (existing.Replacement ?? string.Empty).EndsWith(',')) return;
        }

        var original = text.Substring(word.Start, word.Length);
        issues.Add(new TextIssue(
            word.Start,
            word.Length,
            original,
            original + ",",
            title,
            explanation,
            IssueCategory.Punctuation,
            IssueSeverity.Error,
            CanApplyAutomatically: confidence >= 0.88,
            RuleId: "ru.punctuation.clause-boundary",
            LinguisticCategory: LinguisticIssueCategory.PunctuationRecommendation,
            Confidence: confidence));
    }
}
