using System.Text.RegularExpressions;
using WriteLite.Language.Core;
using WriteLite.Models;
using WriteLite.Services.LanguageEngine;

namespace WriteLite.Services.Spelling;

public sealed partial class SpellTextAnalyzer(ISpellChecker spellChecker) : ITextAnalyzer
{
    private static readonly UserDictionaryService DefaultUserDictionary = UserDictionaryService.LoadDefault();

    /// <summary>
    /// The shared contextual pass. Null when no reranker is deployed, in which case
    /// every path below degrades to the lexical behaviour it had before.
    /// </summary>
    /// <remarks>
    /// Loaded once per process and shared: the ONNX graph is 29 MB and stateless, so a
    /// second copy would cost memory and buy nothing.
    /// </remarks>
    private static readonly Lazy<ContextualCorrectionRefiner?> SharedRefiner =
        new(() => ContextualCorrectionRefiner.TryLoad(), LazyThreadSafetyMode.ExecutionAndPublication);

    private ContextualCorrectionRefiner? _refiner = SharedRefiner.Value;

    private static readonly Lazy<RussianParonymChecker?> SharedParonyms =
        new(() => RussianParonymChecker.TryLoad(), LazyThreadSafetyMode.ExecutionAndPublication);

    private bool _paronymsEnabled = true;

    /// <summary>
    /// The paronym check («предвыборная компания» → «кампания»). On by default; it switches
    /// itself off when the model is not deployed.
    /// </summary>
    public bool ParonymCheckEnabled
    {
        get => _paronymsEnabled && SharedParonyms.Value is not null;
        set => _paronymsEnabled = value;
    }

    /// <summary>
    /// Grammatical fit of a candidate in its slot — preposition, numeral, modifiers, the noun
    /// after it — over the checker's own form index. Null when the checker has none.
    /// </summary>
    private Grammar.RussianContextFit? ContextFit => _contextFit ??=
        (spellChecker as LocalSpellChecker)?.RussianFormIndex is { } index
            ? new Grammar.RussianContextFit(new WriteLite.Language.Russian.RussianMorphology(index))
            : null;

    private Grammar.RussianContextFit? _contextFit;

    /// <summary>
    /// The user's personal style library, or null. When set and «Мой стиль» is on, candidates
    /// are reordered by what this user has meant before.
    /// </summary>
    public Personal.PersonalStyleService? PersonalStyle { get; set; }

    /// <summary>
    /// When false (default), unknown words without strong suggestions are not underlined.
    /// </summary>
    public bool FlagUnknownWordsWithoutSuggestions { get; set; }

    /// <summary>
    /// The context-aware pass over each sentence. On by default when a reranker is
    /// deployed; set false to measure the lexical layer in isolation.
    /// </summary>
    public bool ContextualRefinementEnabled
    {
        get => _refiner is not null;
        set => _refiner = value ? SharedRefiner.Value : null;
    }

    public IReadOnlyList<TextIssue> Analyze(string text)
    {
        return AnalyzeCore(text, (word, language, cancellationToken) =>
            spellChecker.CheckWord(word, language, cancellationToken), CancellationToken.None);
    }

    public Task<IReadOnlyList<TextIssue>> AnalyzeAsync(string text, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(AnalyzeCore(text, (word, language, token) =>
            spellChecker.CheckWord(word, language, token), cancellationToken));
    }

    private IReadOnlyList<TextIssue> AnalyzeCore(
        string text,
        Func<string, SpellingLanguage, CancellationToken, SpellCheckResult> checkWord,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];

        var protectedSpans = ProtectedTextSpans.Find(text);
        var issues = new List<TextIssue>();
        IReadOnlyList<Translation.LanguageSegment>? segments = null;
        List<Grammar.RussianToken>? tokens = null;

        foreach (Match match in WordRegex().Matches(text))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (ProtectedTextSpans.Overlaps(match.Index, match.Length, protectedSpans)
                || ProtectedTextSpans.IsTechnicalToken(match.Value)
                || ShouldSkipToken(match.Value))
            {
                continue;
            }

            // A stress mark («слы́шать») or a soft hyphen («ес­ли») is part of the word — text
            // copied from dictionaries and typeset pages carries them. Split at them, the word
            // became two non-words and «шать» was "corrected" to «жать». The bare word is
            // checked; if it is still unknown, marked-up text is not flagged at all.
            if (match.Value.IndexOfAny(['\u0301', '\u00AD']) >= 0)
            {
                var bare = match.Value.Replace("\u0301", string.Empty).Replace("\u00AD", string.Empty);
                var bareLanguage = DetectLanguage(bare);
                if (bareLanguage is not null) _ = checkWord(bare, bareLanguage.Value, cancellationToken);
                continue;
            }

            var language = DetectLanguage(match.Value);
            if (language is null) continue;

            // An English word in an English sentence is checked against English. Before this,
            // Latin was "ignored as a language" and English text got no spelling help at all.
            if (EnglishSpelling.Enabled && IsLatinOnly(match.Value)
                && (segments ??= Translation.LanguageSegmenter.Split(text)) is { } segs
                && IsEnglishAt(segs, match.Index))
            {
                if (EnglishSpelling.TryCreateIssue(text, match.Index, match.Value, checkWord, cancellationToken) is { } english)
                {
                    issues.Add(english);
                }

                continue;
            }
            if (DefaultUserDictionary.Contains(match.Value)
                || DefaultUserDictionary.Contains(CorrectionCandidateValidityPolicy.FoldSpelling(match.Value)))
            {
                continue;
            }

            var result = checkWord(match.Value, language.Value, cancellationToken);
            if (result.IsKnown) continue;

            // The checker has already judged which of these split the token and which of
            // those are real words; re-running that gate here without its lexicon would
            // silently drop «потомучто» → «потому что».
            var suggestions = CorrectionCandidateValidityPolicy.FilterSuggestions(
                match.Value,
                result.Suggestions,
                max: 5,
                splitsAlreadyJudged: true);

            // The lexicon ranks by edit distance and frequency; only the sentence can
            // say which candidate belongs in it. Returns the input untouched unless the
            // model separates the top two clearly.
            //
            // Not consulted when the candidates are not all in one script. The reranker is a
            // Russian acceptability model: asked to choose between «пощаду» and "google" it
            // prefers the Russian string every time, for the same reason it would prefer it
            // over any English word — which silently undid Latin-target layout recovery on
            // every sentence. Where the scripts differ the question is which language was
            // meant, and that is the layout evidence's to answer, not this model's.
            // «Мой стиль»: what this user has meant before outranks what users in general mean.
            // A correction they have already made to this exact typo is the strongest evidence
            // there is, so the contextual model is not asked to second-guess it.
            var personal = PersonalStyle?.RankSuggestions(match.Value, suggestions)
                           ?? Personal.SuggestionRanking.Unchanged(suggestions);
            suggestions = personal.Suggestions;

            var learned = personal.Reason == Personal.PersonalRankReason.LearnedCorrection;
            var lexiconOrder = suggestions;

            IReadOnlyList<string> Arrange(IReadOnlyList<string> list)
            {
                if (_refiner is not null && list.Count > 1 && !MixesScripts(list) && !learned)
                {
                    list = _refiner.Rerank(text, match.Index, match.Length, list, cancellationToken);
                }

                // «на неделч» → «неделю», not «неделя»: of the forms the lexicon offers, or other
                // forms of its first choice as close to what was typed, the one the slot takes wins.
                if (!learned && list.Count > 0 && !MixesScripts(list) && match.Value.All(IsRussianLetter)
                    && ContextFit is { } fit)
                {
                    tokens ??= Grammar.RussianTokens.Split(text);
                    var tokenIndex = tokens.FindIndex(t => t.Start == match.Index);
                    if (tokenIndex >= 0)
                    {
                        list = fit.Rerank(text, tokens, tokenIndex, match.Value, list);
                    }
                }

                return list;
            }

            // Whether the word is flagged at all is decided on the lexicon's order, as before.
            suggestions = Arrange(lexiconOrder);
            var gateCandidate = suggestions.Count > 0 ? suggestions[0] : null;

            // Which fix is offered then follows how people actually go wrong: a spelling confusion
            // (ь/ъ, д/т, an unstressed vowel) or a slip of the finger beats an unrelated letter.
            // «сьел» led with «стел», «Дискорте» with «Дисконте», «Ниросеть» with «Низость» — the
            // right word was second each time. Kept out of the flag decision above: moved in front
            // of it, it made rare words look like typos of their nearest neighbour (Dec 2026).
            if (!learned && lexiconOrder.Count > 1 && !MixesScripts(lexiconOrder) && match.Value.All(IsRussianLetter))
            {
                suggestions = Arrange(SlipOrder(match.Value, lexiconOrder));
            }

            // A candidate that reads exactly like the typed word once spelling confusions are
            // folded away («Гогаля»/«Гоголя», «Дискорте»/«Дискорде») is the word that was meant,
            // and may justify the flag on its own.
            var soundsTheSame = suggestions.Count > 0
                                && !string.Equals(suggestions[0], gateCandidate, StringComparison.Ordinal)
                                && ConfusionFold(suggestions[0].ToLowerInvariant()) == ConfusionFold(match.Value.ToLowerInvariant());

            if (!learned
                && gateCandidate is not null
                && match.Value.All(IsRussianLetter)
                && !gateCandidate.Any(IsEnglishLetter)
                && !LooksLikeATypo(text, match.Index, match.Value, gateCandidate)
                && !(soundsTheSame && LooksLikeATypo(text, match.Index, match.Value, suggestions[0])))
            {
                continue;
            }

            var personalTop = personal.Reason != Personal.PersonalRankReason.None
                              && suggestions.Count > 0
                              && string.Equals(suggestions[0], personal.Suggestions[0], StringComparison.Ordinal);

            if (suggestions.Count == 0)
            {
                // Missing from lexical pack / dictionary alone is NOT an orthography error.
                if (!FlagUnknownWordsWithoutSuggestions) continue;

                issues.Add(new TextIssue(
                    match.Index,
                    match.Length,
                    match.Value,
                    null,
                    "Возможно, неизвестное слово",
                    "Слово не найдено в орфографическом словаре. Это не доказывает ошибку. Можно добавить его в пользовательский словарь.",
                    IssueCategory.Orthography,
                    IssueSeverity.Suggestion,
                    CanApplyAutomatically: false,
                    RuleId: "ru.spelling.unknown-soft",
                    LinguisticCategory: LinguisticIssueCategory.UnknownWord,
                    Confidence: 0.2));
                continue;
            }

            var best = suggestions[0];

            // Both layout directions. The Latin-target one — Cyrillic keystrokes that were
            // meant to be an English word, «пшерги» for "github" — was unreachable before
            // Phase 5 and produced an unrelated Russian word instead.
            var latinTyped = match.Value.All(IsEnglishLetter) && best.Any(IsRussianLetter);
            var russianTyped = match.Value.All(IsRussianLetter) && best.Any(IsEnglishLetter);
            var isKeyboardLayout = latinTyped || russianTyped;
            if (CorrectionCandidateValidityPolicy.IsIdenticalCorrection(match.Value, best))
            {
                continue;
            }

            if (!CorrectionCandidateValidityPolicy.WouldChangeText(text, match.Index, match.Length, best))
            {
                continue;
            }

            var explanation = latinTyped
                ? "Латинские клавиши образуют известное русское слово. Проверьте вариант перед применением."
                : russianTyped
                    ? "Русские клавиши образуют известное английское слово. Проверьте вариант перед применением."
                    : "Слово не найдено в русском орфографическом словаре. Проверьте предложенный вариант.";
            var confidence = isKeyboardLayout ? 0.8 : 0.75;

            if (personalTop && !isKeyboardLayout)
            {
                if (personal.Reason == Personal.PersonalRankReason.LearnedCorrection)
                {
                    explanation = $"Раньше вы исправляли «{match.Value}» на «{best}» — WriteLite запомнил это в вашем стиле.";
                    confidence = 0.85;
                }
                else
                {
                    explanation += $" Вариант «{best}» первый, потому что вы часто его пишете.";
                }
            }

            issues.Add(new TextIssue(
                match.Index,
                match.Length,
                match.Value,
                best,
                isKeyboardLayout ? "Возможно, выбрана не та раскладка" : "Возможная орфографическая ошибка",
                explanation,
                IssueCategory.Orthography,
                IssueSeverity.Warning,
                CanApplyAutomatically: false,
                RuleId: isKeyboardLayout ? "ru.spelling.keyboard-layout" : "ru.spelling.typo",
                LinguisticCategory: LinguisticIssueCategory.Typo,
                Confidence: confidence));
        }

        AddRealWordFindings(text, issues, protectedSpans, cancellationToken);
        AddParonymFindings(text, issues, protectedSpans, cancellationToken);
        return issues;
    }

    /// <summary>
    /// Words that are spelled correctly but do not belong in this sentence —
    /// "кампания"/"компания", "будит"/"будет". Nothing upstream can see these, because
    /// every one of them passes a dictionary lookup.
    /// </summary>
    /// <remarks>
    /// Reported as a suggestion and never auto-applicable, regardless of how confident
    /// the model is. The evidence is a 29 M-parameter acceptability score, not a rule,
    /// and quietly rewriting a word the user spelled correctly is the most damaging
    /// thing this application can do. The refiner's own margin gate has already rejected
    /// everything it was not clearly sure about before we get here.
    /// </remarks>
    private void AddRealWordFindings(
        string text,
        List<TextIssue> issues,
        IReadOnlyList<(int Start, int End)> protectedSpans,
        CancellationToken cancellationToken)
    {
        if (_refiner is null) return;

        List<ContextualCorrectionRefiner.ContextualFinding> findings = [];
        try
        {
            // Sentence at a time, with offsets mapped back.
            //
            // The reranker's encoder has a 64-token window, and this used to be handed the
            // entire analysed text. Past roughly the first forty words the model was being
            // asked about a token that had already been truncated away, so real-word
            // detection silently stopped working for anything longer than a short note —
            // and scored the wrong sentence for everything else. Feeding it one sentence
            // means the candidate is always inside the window, and it makes the cost of a
            // hundred-page document the same per sentence as a one-line one.
            foreach (var (start, length) in SentenceWindowBuilder.Split(text))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (length < 2) continue;

                var sentence = text.Substring(start, length);
                foreach (var finding in _refiner.FindRealWordErrors(sentence, cancellationToken))
                {
                    findings.Add(finding with { Start = finding.Start + start });
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // A contextual pass is an enhancement. If the model misbehaves the user still
            // gets every lexical result rather than an empty panel.
            CompatibilityLogger.Technical("contextual-realword-failed", ex);
            return;
        }

        foreach (var finding in findings)
        {
            if (ProtectedTextSpans.Overlaps(finding.Start, finding.Length, protectedSpans)) continue;
            if (DefaultUserDictionary.Contains(finding.Original)) continue;

            // The lexical pass owns any span it already flagged: it has harder evidence.
            var end = finding.Start + finding.Length;
            if (issues.Any(i => i.Start < end && finding.Start < i.Start + i.Length)) continue;

            issues.Add(new TextIssue(
                finding.Start,
                finding.Length,
                finding.Original,
                finding.Replacement,
                "Возможно, перепутано слово",
                $"«{finding.Original}» написано без ошибок, но в этом предложении обычно уместно "
                + $"«{finding.Replacement}». Проверьте, какое слово вы имели в виду.",
                IssueCategory.Grammar,
                IssueSeverity.Suggestion,
                CanApplyAutomatically: false,
                RuleId: "ru.context.real-word",
                LinguisticCategory: LinguisticIssueCategory.EndingError,
                Confidence: Math.Clamp(finding.Confidence, 0.0, 1.0)));
        }
    }

    /// <summary>
    /// Paronyms and homophones, sentence by sentence: see <see cref="RussianParonymChecker"/>.
    /// </summary>
    private void AddParonymFindings(
        string text,
        List<TextIssue> issues,
        IReadOnlyList<(int Start, int End)> protectedSpans,
        CancellationToken cancellationToken)
    {
        if (!_paronymsEnabled || SharedParonyms.Value is not { } checker) return;

        foreach (var (start, length) in SentenceWindowBuilder.Split(text))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (length < 2) continue;

            var sentence = text.Substring(start, length);
            IReadOnlyList<RussianParonymChecker.Finding> found;
            try
            {
                found = checker.Check(sentence, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                CompatibilityLogger.Technical("paronym-check-failed", ex);
                return;
            }

            foreach (var finding in found)
            {
                var at = start + finding.Start;
                if (ProtectedTextSpans.Overlaps(at, finding.Length, protectedSpans)) continue;
                if (DefaultUserDictionary.Contains(finding.Original)) continue;
                var end = at + finding.Length;
                if (issues.Any(i => i.Start < end && at < i.Start + i.Length)) continue;

                issues.Add(new TextIssue(
                    at,
                    finding.Length,
                    finding.Original,
                    finding.Replacement,
                    "Возможно, перепутаны похожие слова",
                    $"«{finding.Original}» и «{finding.Replacement}» звучат похоже, но значат разное. "
                    + $"В этом предложении, скорее всего, нужно «{finding.Replacement}».",
                    IssueCategory.Grammar,
                    IssueSeverity.Suggestion,
                    CanApplyAutomatically: false,
                    RuleId: "ru.context.paronym",
                    LinguisticCategory: LinguisticIssueCategory.EndingError,
                    Confidence: Math.Clamp(0.6 + finding.Gain / 40.0, 0.6, 0.9)));
            }
        }
    }

    /// <summary>
    /// True when the candidate list spans both scripts, so a Russian-only ranker cannot
    /// meaningfully order it.
    /// </summary>
    private static bool MixesScripts(IReadOnlyList<string> suggestions)
    {
        var russian = false;
        var latin = false;
        foreach (var suggestion in suggestions)
        {
            foreach (var character in suggestion)
            {
                russian |= IsRussianLetter(character);
                latin |= IsEnglishLetter(character);
            }
        }

        return russian && latin;
    }

    private static bool IsLatinOnly(string word) => word.All(c => IsEnglishLetter(c) || c is '\'' or '’' or '-');

    private static bool IsEnglishAt(IReadOnlyList<Translation.LanguageSegment> segments, int index)
    {
        foreach (var segment in segments)
        {
            if (index >= segment.Start && index < segment.Start + segment.Length) return segment.Language == "en";
        }

        return false;
    }

    public static bool IsRussianLetter(char value)
        => (value >= 'а' && value <= 'я') || (value >= 'А' && value <= 'Я') || value is 'ё' or 'Ё';

    public static bool IsEnglishLetter(char value)
        => (value >= 'a' && value <= 'z') || (value >= 'A' && value <= 'Z');

    private static SpellingLanguage? DetectLanguage(string value)
    {
        var hasRussian = false;
        var hasEnglish = false;
        foreach (var character in value)
        {
            hasRussian |= IsRussianLetter(character);
            hasEnglish |= IsEnglishLetter(character);
        }

        return (hasRussian, hasEnglish) switch
        {
            (true, false) => SpellingLanguage.Russian,
            // Latin is ignored as a language. It is routed through the Russian
            // checker only for the bounded Latin-keyboard -> Cyrillic heuristic.
            (false, true) => SpellingLanguage.Russian,
            // A word mixing both scripts used to be dropped as "no language",
            // which silently exempted exactly the tokens most likely to be
            // wrong: "привeт" with a Latin e looks perfect and fails every
            // lookup. The Russian checker recognises the homoglyph pattern and
            // rewrites it, so these have to reach it.
            (true, true) => SpellingLanguage.Russian,
            _ => null
        };
    }

    /// <summary>A candidate needs this frequency rank or better to be offered two edits away.</summary>
    private const int DistantCandidateRank = 20_000;

    /// <summary>
    /// Whether an unknown word with this best candidate is worth a card at all.
    /// </summary>
    /// <remarks>
    /// Measured on 3 000 sentences of edited Russian from Wiktionary (2026-12-08): 1 227 of 1 594
    /// findings on that correct text were "typos", and nearly all were one of two kinds.
    /// <list type="bullet">
    /// <item>A capitalised word inside a sentence — «Уффици», «Ковякин», «Уиткофф» — is a name the
    /// dictionary does not know, and the "correction" was a common word that happens to be
    /// close («Улитковый»). Such a word is reported only when the candidate is itself a known
    /// name one edit away: «Ломоносава» → «Ломоносова».</item>
    /// <item>A rare but correct word — «сыроедческих», «вибропресса» — got a candidate two or
    /// more edits away that is a different word. Real typos are overwhelmingly one edit; two
    /// are accepted only for a common word.</item>
    /// </list>
    /// </remarks>
    private bool LooksLikeATypo(string text, int start, string word, string best)
    {
        var index = (spellChecker as LocalSpellChecker)?.RussianFormIndex;
        if (index is null) return true;

        var lowerWord = word.ToLowerInvariant();
        var lowerBest = best.ToLowerInvariant();

        // Splitting one word into two is right for «потомучто», «вобщем», «какбудто» — a
        // function word glued to its neighbour — and wrong for a compound: «кинонаграду» →
        // «кино награду», «ножеточка» → «ноже точка», «труповозка» → «тру повозка». A part
        // must be a function word or a common word of four letters or more, and a first part
        // ending in the linking «о»/«е» marks a compound, not two words.
        if (lowerBest.Contains(' '))
        {
            var parts = lowerBest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2
                && parts[0].Length >= 3 && parts[0][^1] is 'о' or 'е'
                && !FunctionWords.Contains(parts[0]) && !FunctionWords.Contains(parts[1]))
            {
                return false;
            }

            foreach (var part in parts)
            {
                if (FunctionWords.Contains(part)) continue;
                var partRank = index.GetInfo(part).FrequencyRank;
                if (part.Length < 4 || partRank <= 0 || partRank > DistantCandidateRank) return false;
            }

            return true;
        }

        var distance = Grammar.RussianContextFit.Distance(lowerWord, lowerBest);

        // Two edits that are one spelling confusion — «Иркуцке», «подпеську», «Ниросеть»,
        // «Тарковскава» — are the commonest real mistakes, not the noise of a rare word.
        var plausible = distance <= 1
                        || Grammar.RussianContextFit.Distance(SpellingFold(lowerWord), SpellingFold(lowerBest)) <= 1;
        var info = index.GetInfo(lowerBest);

        if (char.IsUpper(word[0]) && !Grammar.RussianTokens.IsSentenceStart(text, start))
        {
            if (word.Length > 1 && word.All(char.IsUpper)) return false;
            const WriteLite.Language.Russian.RussianFormFlags nameLike =
                WriteLite.Language.Russian.RussianFormFlags.ProperName
                | WriteLite.Language.Russian.RussianFormFlags.Borrowing
                | WriteLite.Language.Russian.RussianFormFlags.Slang;
            return plausible && (info.Flags & nameLike) != 0;
        }

        if (plausible) return true;
        return info.FrequencyRank > 0 && info.FrequencyRank <= DistantCandidateRank;
    }

    private static readonly HashSet<string> FunctionWords = new(StringComparer.Ordinal)
    {
        "в", "во", "на", "по", "за", "из", "от", "до", "с", "со", "к", "ко", "у", "о", "об", "при", "про",
        "без", "для", "над", "под", "через", "не", "ни", "и", "а", "но", "или", "что", "чтобы", "как",
        "так", "то", "же", "бы", "ли", "уж", "вот", "всё", "все", "потому", "поэтому", "тоже", "также",
        "будто", "когда", "если", "где", "куда", "общем", "целом", "течение", "продолжение", "силу",
        "связи", "виду", "кто", "это", "ещё", "еще", "либо", "нибудь", "таки",
    };

    /// <summary>
    /// Folds the confusions Russian spelling is made of: unstressed «о/а» and «е/и/я», «тс/тьс»
    /// for «ц», soft and hard signs, doubled consonants.
    /// </summary>
    internal static string SpellingFold(string word)
    {
        var w = word.Replace("тьс", "ц").Replace("тс", "ц").Replace("дс", "ц");
        var builder = new System.Text.StringBuilder(w.Length);
        foreach (var c in w)
        {
            var folded = c switch
            {
                'о' => 'а',
                'е' or 'ё' or 'я' or 'э' => 'и',
                'ы' => 'и',
                'ь' or 'ъ' => '\0',
                _ => c,
            };
            if (folded == '\0') continue;
            if (builder.Length > 0 && builder[^1] == folded && !"аиуи".Contains(folded)) continue;
            builder.Append(folded);
        }

        return builder.ToString();
    }

    /// <summary>
    /// Stable reordering of spelling candidates by how plausible the mistake is: first by distance
    /// under <see cref="ConfusionFold"/>, then by typing penalty. Ties keep the lexicon's order.
    /// </summary>
    internal static IReadOnlyList<string> SlipOrder(string typed, IReadOnlyList<string> suggestions)
    {
        var lowerTyped = typed.ToLowerInvariant();
        var foldedTyped = ConfusionFold(lowerTyped);
        return suggestions
            .Select((candidate, order) =>
            {
                var lower = candidate.ToLowerInvariant();
                var fold = Grammar.RussianContextFit.Distance(foldedTyped, ConfusionFold(lower));
                var penalty = Grammar.RussianContextFit.Distance(lowerTyped, lower) == 1 ? SlipPenalty(lowerTyped, lower) : 3;
                return (candidate, order, fold, penalty);
            })
            .OrderBy(x => x.fold)
            .ThenBy(x => x.penalty)
            .ThenBy(x => x.order)
            .Select(x => x.candidate)
            .ToList();
    }

    /// <summary>
    /// <see cref="SpellingFold"/> plus the voicing pairs: «д/т», «б/п», «г/к», «з/с», «в/ф», «ж/ш»
    /// are spelt by ear and confused at the end of a syllable — «Дискорте», «лотка».
    /// </summary>
    internal static string ConfusionFold(string word)
    {
        // «г» is said as «в» in «-ого / -его»: «сиводня», «нево», «чево».
        var folded = SpellingFold(word.Replace("ого", "ово", StringComparison.Ordinal).Replace("его", "ево", StringComparison.Ordinal));
        var builder = new System.Text.StringBuilder(folded.Length);
        foreach (var c in folded)
        {
            builder.Append(c switch
            {
                'д' => 'т', 'б' => 'п', 'г' => 'к', 'з' => 'с', 'в' => 'ф', 'ж' => 'ш',
                _ => c,
            });
        }

        return builder.ToString();
    }

    /// <summary>Typing penalty, with the orthographic confusions counted as no slip at all.</summary>
    private static int SlipPenalty(string typed, string intended)
    {
        if (typed.Length == intended.Length)
        {
            for (var i = 0; i < typed.Length; i++)
            {
                if (typed[i] == intended[i]) continue;
                var pair = (typed[i], intended[i]);
                if (pair is ('ь', 'ъ') or ('ъ', 'ь') or ('е', 'ё') or ('ё', 'е')) return 0;
                break;
            }
        }

        return Grammar.RussianAgreementAnalyzer.TypingPenalty(typed, intended);
    }

    private static bool ShouldSkipToken(string value)
    {
        if (value.Length <= 1) return true;
        if (value.Any(char.IsDigit)) return true;
        if (value.Contains('_')) return true;
        if (value.Any(character => character is '/' or '\\' or '@' or ':')) return true;
        return false;
    }

    /// <summary>Underscore is part of a token here — real-word detection scans host
    /// identifiers (snake_case and friends), not dictionary words.</summary>
    [GeneratedRegex(@"[\p{L}_][\p{L}\p{N}_\u0301\u00AD]*", RegexOptions.CultureInvariant)]
    private static partial Regex WordRegex();
}
