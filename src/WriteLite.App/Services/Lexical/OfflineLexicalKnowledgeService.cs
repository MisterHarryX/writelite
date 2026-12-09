using System.Collections.Concurrent;
using System.IO;

namespace WriteLite.Services.Lexical;

/// <summary>
/// Offline Russian lexical lookup: immutable JSON index + morphology + syntax + optional licensed/historical layers.
/// Never calls Qwen. Never fabricates dictionary articles for unknown words.
/// </summary>
public sealed class OfflineLexicalKnowledgeService : ILexicalKnowledgeService, IDisposable
{
    private const int MaxCacheEntries = 384;

    private readonly IContextualLexicalRanker _ranker;
    private readonly IWordMorphologyService _morphology;
    private readonly ISyntacticRoleAnalyzer _syntax;
    private readonly ILexicalLanguageDetector _languages;
    private readonly IOzhegovDictionaryProvider _ozhegov;
    private readonly IHistoricalDictionaryProvider _historical;
    private readonly ConcurrentDictionary<string, LexicalLookupResult> _cache = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private IReadOnlyDictionary<string, LexicalEntry> _index =
        new Dictionary<string, LexicalEntry>(StringComparer.OrdinalIgnoreCase);
    private LexicalPackManifest? _manifest;

    // Secondary language packs, keyed by language. Russian stays in _index so the
    // existing Russian behaviour, status reporting and tests are untouched.
    private IReadOnlyDictionary<string, LexicalEntry> _englishIndex =
        new Dictionary<string, LexicalEntry>(StringComparer.OrdinalIgnoreCase);
    private LexicalPackManifest? _englishManifest;

    // Primary runtime storage. When present, entries are read on demand and the
    // JSON packs are never parsed; the JSON path remains as the fallback.
    private SqliteLexicalStore? _store;

    public OfflineLexicalKnowledgeService(
        IContextualLexicalRanker? ranker = null,
        IWordMorphologyService? morphology = null,
        ILexicalLanguageDetector? languages = null,
        ISyntacticRoleAnalyzer? syntax = null,
        IOzhegovDictionaryProvider? ozhegov = null,
        IHistoricalDictionaryProvider? historical = null,
        Func<WriteLite.Language.Russian.RussianMorphology?>? russianMorphology = null)
    {
        _ranker = ranker ?? new ContextualLexicalRanker();
        _languages = languages ?? new LexicalLanguageDetector();
        // With the form index available the card reports what the index records about a word;
        // without it, only the ending heuristics remain.
        _morphology = morphology
                      ?? (russianMorphology is not null
                          ? new FormIndexWordMorphologyService(russianMorphology, LookupEntry)
                          : new WordMorphologyService(LookupEntry));
        _syntax = syntax ?? new SyntacticRoleAnalyzer();
        _ozhegov = ozhegov ?? new LicensedOzhegovDictionaryProvider();
        _historical = historical ?? new HistoricalDictionaryProvider();
    }

    public string? PackVersion => _manifest?.PackVersion;
    public bool IsPackLoaded => _manifest is not null && (_store is not null || _index.Count > 0);

    /// <summary>True when lookups are served from SQLite rather than in-memory JSON.</summary>
    public bool IsDatabaseBacked => _store is not null;
    public bool IsDemoPack => _manifest?.IsDemo == true;
    public string? License => _manifest?.License;
    public string? LoadError { get; private set; }
    public bool OzhegovAvailable => _ozhegov.IsAvailable;
    public bool HistoricalAvailable => _historical.IsAvailable;

    public bool IsEnglishPackLoaded =>
        _englishManifest is not null && (_store is not null || _englishIndex.Count > 0);

    public LexicalEntry? LookupEntry(string word, LexicalLanguage language)
    {
        if (string.IsNullOrWhiteSpace(word)) return null;

        var store = _store;
        if (store is not null)
        {
            var resolved = store.Lookup(word, language);
            if (resolved is not null) return resolved;
            // Fall through: the JSON packs may still be loaded as a fallback.
        }

        var index = language == LexicalLanguage.English ? _englishIndex : _index;
        if (index.Count == 0) return null;
        if (index.TryGetValue(word.Trim(), out var entry)
            || index.TryGetValue(FoldYo(word.Trim()), out entry))
        {
            if (language == LexicalLanguage.Unknown || entry.Language == language || entry.Language == LexicalLanguage.Unknown)
                return entry;
        }

        var lemma = word.Trim().ToLowerInvariant();
        if (index.TryGetValue(lemma, out entry)
            || index.TryGetValue(FoldYo(lemma), out entry)) return entry;
        return null;
    }

    public void LoadPack(string path)
    {
        var result = LexicalPackLoader.LoadFromFile(path);
        ApplyLoadResult(result);
    }

    public void LoadPackBytes(byte[] bytes)
    {
        var result = LexicalPackLoader.LoadFromBytes(bytes);
        ApplyLoadResult(result);
    }

    public void LoadFromDirectory(string? directory = null)
    {
        directory ??= Path.Combine(AppContext.BaseDirectory, "resources", "lexical");

        // Primary path: the SQLite database. Loading it is opening a file handle
        // rather than parsing ~108 MB of JSON into the heap.
        if (TryLoadDatabase(directory)) return;

        var preferred = new[]
        {
            Path.Combine(directory, "writelight-lexical-open.json"),
            Path.Combine(directory, "writelight-lexical-core.json"),
            Path.Combine(directory, "pack.json")
        };

        foreach (var path in preferred)
        {
            if (!File.Exists(path)) continue;
            LoadPack(path);
            if (_index.Count > 0)
            {
                CompatibilityLogger.Technical("lexical-json-loaded", $"path={Path.GetFileName(path)} entries={_index.Count}");
                break;
            }
        }

        // Optional English pack; absence is not an error, English lookups simply
        // report that no English pack is installed.
        var englishPath = Path.Combine(directory, "writelight-lexical-en.json");
        if (File.Exists(englishPath))
        {
            LoadPack(englishPath);
            if (IsEnglishPackLoaded)
            {
                CompatibilityLogger.Technical(
                    "lexical-json-loaded",
                    $"path={Path.GetFileName(englishPath)} entries={_englishIndex.Count} lang=en");
            }
        }

        if (!IsPackLoaded)
        {
            LoadError ??= "lexical pack not found";
            CompatibilityLogger.Technical("lexical-pack-missing", "dir=resources/lexical");
        }
    }

    /// <summary>
    /// Loads the small authored core synchronously so the first double-click has
    /// an immediate local result. The large open pack can then replace it in the
    /// background through <see cref="LoadFromDirectory"/>.
    /// </summary>
    public void LoadBootstrapFromDirectory(string? directory = null)
    {
        directory ??= Path.Combine(AppContext.BaseDirectory, "resources", "lexical");

        // The database opens fast enough to serve the first double-click directly,
        // so no separate bootstrap pack is needed when it is present.
        if (TryLoadDatabase(directory)) return;

        foreach (var fileName in new[] { "writelight-lexical-core.json" })
        {
            var path = Path.Combine(directory, fileName);
            if (!File.Exists(path)) continue;
            LoadPack(path);
            if (_index.Count > 0)
            {
                CompatibilityLogger.Technical(
                    "lexical-bootstrap-loaded",
                    $"path={fileName} entries={_index.Count}");
                return;
            }
        }
    }

    /// <summary>
    /// Opens the runtime lexical database. Returns false -- without side effects --
    /// when it is absent or unusable, so the JSON packs still load and a broken
    /// database can never leave the dictionary unavailable.
    /// </summary>
    private bool TryLoadDatabase(string directory)
    {
        var path = Path.Combine(directory, "writelight-lexical.db");
        var store = SqliteLexicalStore.TryOpen(path);
        if (store is null) return false;

        var russian = store.GetManifest(LexicalLanguage.Russian);
        if (russian is null)
        {
            store.Dispose();
            return false;
        }

        lock (_gate)
        {
            _store?.Dispose();
            _store = store;
            _manifest = russian;
            _englishManifest = store.GetManifest(LexicalLanguage.English);
            _cache.Clear();
            LoadError = null;
        }

        CompatibilityLogger.Technical(
            "lexical-sqlite-loaded",
            $"entries={store.EntryCount} pack={russian.PackId} en={(_englishManifest is not null ? 1 : 0)}");
        return true;
    }

    private void ApplyLoadResult(LexicalPackLoadResult result)
    {
        if (!result.Success || result.Index is null || result.Manifest is null)
        {
            if (!IsPackLoaded)
            {
                LoadError = result.Error ?? "load failed";
                CompatibilityLogger.Technical("lexical-pack-load-failed", $"reason={Sanitize(LoadError)}");
            }

            return;
        }

        lock (_gate)
        {
            if (result.Language == LexicalLanguage.English)
            {
                _englishIndex = result.Index;
                _englishManifest = result.Manifest;
            }
            else
            {
                _index = result.Index;
                _manifest = result.Manifest;
            }

            _cache.Clear();
            LoadError = null;
        }
    }

    public Task<LexicalLookupResult> LookupAsync(LexicalLookupRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(request.Word))
            return Task.FromResult(LexicalLookupResult.Empty(request.Word ?? "", request.RequestId, "Пустой запрос."));

        if (!IsPackLoaded && !_ozhegov.IsAvailable && !_historical.IsAvailable)
        {
            return Task.FromResult(LexicalLookupResult.Empty(
                request.Word,
                request.RequestId,
                "Локальный словарный пакет не загружен. Проверка текста продолжает работать."));
        }

        var lang = _languages.DetectWord(request.Word);
        if (lang == LexicalLanguage.English)
            return Task.FromResult(LookupEnglish(request));

        if (lang != LexicalLanguage.Russian)
        {
            return Task.FromResult(LexicalLookupResult.Empty(
                request.Word,
                request.RequestId,
                "Справочный словарь WriteLite поддерживает только русские и английские слова."));
        }

        var cacheKey = BuildCacheKey(request.Word, lang, request.Sentence, request.Start);
        if (_cache.TryGetValue(cacheKey, out var cached))
            return Task.FromResult(cached with { RequestId = request.RequestId });

        cancellationToken.ThrowIfCancellationRequested();

        var entry = LookupEntry(request.Word, lang);
        if (entry is null)
        {
            var lemmaGuess = _morphology.GetLemma(request.Word, lang);
            entry = LookupEntry(lemmaGuess, lang);
        }

        var morphology = _morphology.AnalyzeFeatures(request.Word, lang, request.Sentence, request.Start);
        var pos = entry?.PartOfSpeech
                  ?? _morphology.GetPartOfSpeech(request.Word, lang);
        if (pos == LexicalPartOfSpeech.Unknown && entry is not null)
            pos = entry.PartOfSpeech;

        var syntax = _syntax.Analyze(request.Word, request.Start, request.Length, request.Sentence, pos, lang);

        var definitions = new List<LexicalDefinition>();
        var synonyms = Array.Empty<LexicalSuggestion>();
        var antonyms = Array.Empty<LexicalSuggestion>();
        var examples = Array.Empty<LexicalExample>();
        var lemma = entry?.Lemma ?? _morphology.GetLemma(request.Word, lang);

        if (entry is not null)
        {
            definitions.AddRange(entry.Definitions);
            synonyms = DistinctFromWord(_ranker.RankSynonyms(Trusted(entry.Synonyms), request.Word, request.Sentence, pos)
                .Select(s => s with
                {
                    CanReplace = true,
                    Value = _morphology.InflectLike(request.Word, s.Value, lang) ?? s.Value
                }), request.Word, entry.Lemma);
            antonyms = DistinctFromWord(_ranker.RankSynonyms(entry.Antonyms, request.Word, request.Sentence, pos)
                .Select(s => s with
                {
                    CanReplace = true,
                    Value = _morphology.InflectLike(request.Word, s.Value, lang) ?? s.Value
                }), request.Word, entry.Lemma);
            examples = entry.Examples.Select(e => e with { HighlightWord = request.Word }).ToArray();
            lang = entry.Language != LexicalLanguage.Unknown ? entry.Language : lang;
        }

        // Licensed Ozhegov layer (only if user installed pack)
        foreach (var d in _ozhegov.LookupDefinitions(lemma))
            definitions.Add(d);
        if (!string.Equals(lemma, request.Word, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var d in _ozhegov.LookupDefinitions(request.Word))
                definitions.Add(d);
        }

        // Historical / Dal PD layer
        foreach (var d in _historical.LookupHistoricalDefinitions(lemma))
            definitions.Add(d);

        string? status = null;
        if (entry is null && definitions.Count == 0)
        {
            status = IsDemoPack
                ? "Слово отсутствует в локальном словаре WriteLite. Это не ошибка модели: статья не выдумывается."
                : "Слово не найдено в установленных словарных пакетах.";
            var empty = new LexicalLookupResult(
                request.Word, lemma, lang, pos, [], [], [],
                request.RequestId, IsEmpty: true, StatusMessage: status, PackVersion: PackVersion,
                Morphology: morphology, Syntax: syntax, Antonyms: [], Relations: syntax.Relations,
                SurfaceFormNote: BuildSurfaceNote(request.Word, lemma),
                PackLicense: License, PackSource: _manifest?.Source);
            Remember(cacheKey, empty);
            return Task.FromResult(empty);
        }

        if (IsDemoPack)
            status = "Ограниченный локальный пакет WriteLite (CC0). Не полный академический словарь.";
        if (!_ozhegov.IsAvailable && definitions.Count == 0)
            status = (status is null ? "" : status + " ") + "Дополнительный толковый пакет не установлен.";

        var result = new LexicalLookupResult(
            request.Word,
            lemma,
            lang,
            pos,
            synonyms,
            definitions,
            examples,
            request.RequestId,
            IsEmpty: definitions.Count == 0 && synonyms.Length == 0,
            StatusMessage: status?.Trim(),
            PackVersion: PackVersion,
            Morphology: morphology,
            Syntax: syntax,
            Antonyms: antonyms,
            Relations: syntax.Relations,
            SurfaceFormNote: BuildSurfaceNote(request.Word, lemma),
            PackLicense: License,
            PackSource: _manifest?.Source);

        Remember(cacheKey, result);
        CompatibilityLogger.Technical(
            "lexical-lookup",
            $"request={request.RequestId} lang={lang} found={(entry is null ? 0 : 1)} " +
            $"syn={synonyms.Length} def={definitions.Count} role={syntax.Role}");
        return Task.FromResult(result);
    }

    /// <summary>
    /// English lookup: dictionary data only. The Russian morphology and syntax
    /// analysers are rule-based for Russian and are deliberately not applied to
    /// English words, so no inflected forms or syntactic roles are invented.
    /// </summary>
    private LexicalLookupResult LookupEnglish(LexicalLookupRequest request)
    {
        if (!IsEnglishPackLoaded)
        {
            return LexicalLookupResult.Empty(
                request.Word,
                request.RequestId,
                "Английский словарный пакет не установлен.");
        }

        var cacheKey = BuildCacheKey(request.Word, LexicalLanguage.English, request.Sentence, request.Start);
        if (_cache.TryGetValue(cacheKey, out var cached))
            return cached with { RequestId = request.RequestId };

        var entry = LookupEntry(request.Word, LexicalLanguage.English) ?? LookupEnglishByLemma(request.Word);
        if (entry is null)
        {
            var empty = LexicalLookupResult.Empty(
                request.Word,
                request.RequestId,
                "Слово не найдено в установленных словарных пакетах.") with
            {
                Language = LexicalLanguage.English,
                PackVersion = _englishManifest?.PackVersion,
                PackLicense = _englishManifest?.License,
                PackSource = _englishManifest?.Source
            };
            Remember(cacheKey, empty);
            return empty;
        }

        var pos = entry.PartOfSpeech;
        var synonyms = _ranker
            .RankSynonyms(entry.Synonyms, request.Word, request.Sentence, pos)
            .Select(s => s with { CanReplace = true })
            .ToArray();
        var antonyms = _ranker
            .RankSynonyms(entry.Antonyms, request.Word, request.Sentence, pos)
            .Select(s => s with { CanReplace = true })
            .ToArray();

        var result = new LexicalLookupResult(
            request.Word,
            entry.Lemma,
            LexicalLanguage.English,
            pos,
            synonyms,
            entry.Definitions,
            entry.Examples.Select(e => e with { HighlightWord = request.Word }).ToArray(),
            request.RequestId,
            IsEmpty: entry.Definitions.Count == 0 && synonyms.Length == 0,
            StatusMessage: null,
            PackVersion: _englishManifest?.PackVersion,
            Morphology: null,
            Syntax: null,
            Antonyms: antonyms,
            Relations: [],
            SurfaceFormNote: string.Equals(request.Word, entry.Lemma, StringComparison.OrdinalIgnoreCase)
                ? null
                : $"Форма слова; лемма: {entry.Lemma}.",
            PackLicense: _englishManifest?.License,
            PackSource: _englishManifest?.Source);

        Remember(cacheKey, result);
        CompatibilityLogger.Technical(
            "lexical-lookup",
            $"request={request.RequestId} lang=en found=1 " +
            $"syn={synonyms.Length} def={entry.Definitions.Count}");
        return result;
    }

    /// <summary>
    /// Finds the article for an inflected English word by reducing it to forms the pack has.
    /// </summary>
    /// <remarks>
    /// <para>The Russian path has resolved surface forms to lemmas since it was written; the
    /// English path never did, so a card opened on "running", "boxes" or "carried" reported
    /// that the word is not in the dictionary while the article for "run", "box" and "carry"
    /// sat one lookup away. Double-clicking a word in running prose lands on an inflected form
    /// most of the time, which made the English dictionary look far emptier than it is.</para>
    ///
    /// <para><b>Why this is not a stemmer.</b> Nothing here decides what the lemma is. Each
    /// candidate is a mechanical undoing of one English suffix, and a candidate counts only if
    /// the pack actually holds an article for it — so an over-eager reduction produces a miss
    /// rather than the wrong entry, and "bus" can never be served the article for "bu". The
    /// candidates are ordered from the most to the least likely so that a word which reduces
    /// two ways gets the commoner reading.</para>
    /// </remarks>
    private LexicalEntry? LookupEnglishByLemma(string word)
    {
        foreach (var candidate in EnglishLemmaCandidates(word))
        {
            if (LookupEntry(candidate, LexicalLanguage.English) is { } entry)
            {
                return entry;
            }
        }

        return null;
    }

    private static IEnumerable<string> EnglishLemmaCandidates(string word)
    {
        var lower = word.Trim().ToLowerInvariant();

        // Below this length a suffix rule removes most of the word and the remainder is
        // more likely to collide with an unrelated entry than to be the lemma.
        if (lower.Length < 4) yield break;

        if (lower.EndsWith("ies", StringComparison.Ordinal))
        {
            yield return lower[..^3] + "y";          // carries → carry
        }

        if (lower.EndsWith("es", StringComparison.Ordinal))
        {
            yield return lower[..^2];                 // boxes → box
        }

        if (lower.EndsWith('s') && !lower.EndsWith("ss", StringComparison.Ordinal))
        {
            yield return lower[..^1];                 // runs → run
        }

        if (lower.EndsWith("ied", StringComparison.Ordinal))
        {
            yield return lower[..^3] + "y";           // carried → carry
        }

        if (lower.EndsWith("ed", StringComparison.Ordinal))
        {
            yield return lower[..^2];                 // walked → walk
            yield return lower[..^1];                 // liked  → like
            yield return Undouble(lower[..^2]);       // stopped → stop
        }

        if (lower.EndsWith("ing", StringComparison.Ordinal))
        {
            yield return lower[..^3];                 // walking → walk
            yield return lower[..^3] + "e";           // liking  → like
            yield return Undouble(lower[..^3]);       // running → run
        }

        if (lower.EndsWith("er", StringComparison.Ordinal) || lower.EndsWith("est", StringComparison.Ordinal))
        {
            var stem = lower.EndsWith("er", StringComparison.Ordinal) ? lower[..^2] : lower[..^3];
            yield return stem;                        // taller  → tall
            yield return stem + "e";                  // nicer   → nice
            yield return Undouble(stem);              // bigger  → big
        }

        if (lower.EndsWith("ly", StringComparison.Ordinal))
        {
            yield return lower[..^2];                 // quickly → quick
        }

        // A doubled final consonant before a suffix — "stopp", "runn" — is spelling, not
        // stem. Returns the input unchanged when there is nothing doubled, in which case
        // the caller simply probes the same candidate twice and finds the same answer.
        static string Undouble(string stem) =>
            stem.Length > 2 && stem[^1] == stem[^2] ? stem[..^1] : stem;
    }

    /// <summary>Which word the selected form belongs to, or null when it is that word.</summary>
    /// <remarks>
    /// The grammatical features are shown by the card and the dictionary page in their own
    /// block. Repeating them here printed every feature twice, one line apart.
    /// </remarks>
    private static string? BuildSurfaceNote(string word, string lemma)
        => string.IsNullOrWhiteSpace(lemma) || string.Equals(word, lemma, StringComparison.OrdinalIgnoreCase)
            ? null
            : $"Форма слова «{lemma}».";

    /// <summary>
    /// Synonyms after inflection, without the looked-up word itself and without repeats.
    /// </summary>
    /// <remarks>
    /// Inflecting a synonym into the word's form can land on the word itself — the pack lists
    /// «делимый» among the synonyms of its own sense, and inflected like «делима» it became
    /// «делима», twice, each with a «Заменить» button that replaced the word with itself.
    /// </remarks>
    /// <summary>Relevance the pack gives a synonym the dictionary confirms from both sides.</summary>
    internal const double ConfirmedRelevance = 0.75;

    /// <summary>
    /// The synonyms worth showing. The pack keeps every synonym its source lists, across all
    /// the senses of a word — «день» has «сутки», but also «праздник», «юбилей» and «час» —
    /// and marks the ones the dictionary confirms from both sides. When there are enough of
    /// those, the card shows only them; otherwise the rest fill in, up to six.
    /// </summary>
    internal static IReadOnlyList<LexicalSuggestion> Trusted(IReadOnlyList<LexicalSuggestion> synonyms)
    {
        var confirmed = synonyms.Where(s => s.Relevance >= ConfirmedRelevance).ToList();
        return confirmed.Count >= 2
            ? confirmed
            : synonyms.OrderByDescending(s => s.Relevance).Take(6).ToList();
    }

    internal static LexicalSuggestion[] DistinctFromWord(IEnumerable<LexicalSuggestion> ranked, string word, string? lemma)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { word.Trim() };
        if (!string.IsNullOrWhiteSpace(lemma)) seen.Add(lemma.Trim());
        var result = new List<LexicalSuggestion>();
        foreach (var suggestion in ranked)
        {
            var value = suggestion.Value?.Trim();
            if (string.IsNullOrEmpty(value) || !seen.Add(value)) continue;
            result.Add(suggestion);
        }

        return result.ToArray();
    }

    private void Remember(string key, LexicalLookupResult result)
    {
        if (_cache.Count >= MaxCacheEntries)
        {
            foreach (var k in _cache.Keys.Take(MaxCacheEntries / 2).ToArray())
                _cache.TryRemove(k, out _);
        }

        _cache[key] = result;
    }

    private static string BuildCacheKey(string word, LexicalLanguage lang, string sentence, int start)
    {
        var sentenceHash = (sentence ?? string.Empty).GetHashCode(StringComparison.Ordinal);
        return $"{lang}|{word.Trim().ToLowerInvariant()}|{start}|{sentenceHash:X8}";
    }

    private static string FoldYo(string value)
        => value.Replace('ё', 'е').Replace('Ё', 'Е');

    private static string Sanitize(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return value.Length <= 48 ? value : value[..48];
    }

    public void Dispose()
    {
        // The immutable JSON index is managed memory and needs no external cleanup;
        // the SQLite connection does.
        lock (_gate)
        {
            _store?.Dispose();
            _store = null;
        }
    }
}
