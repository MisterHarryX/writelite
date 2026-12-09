using System.Reflection;
using System.Text.Json;
using WriteLite.Services.Personal;

namespace WriteLite.Tests.Personal;

/// <summary>
/// Keystroke savings of word prediction («Т9»): the library learns from earlier sentences,
/// then later sentences are typed letter by letter; a correct grey completion is taken with
/// Tab. Runs only when asked: set WL_BENCH=1 and filter FullyQualifiedName~PredictionBench.
/// </summary>
[TestClass]
public sealed class PredictionBench
{
    private static void RequireBench()
    {
        if (Environment.GetEnvironmentVariable("WL_BENCH") is null) Assert.Inconclusive("Benchmark: set WL_BENCH=1 to run.");
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "WriteLite.sln")) && !Directory.Exists(Path.Combine(dir, "ai", "data")))
            dir = Path.GetDirectoryName(dir);
        return dir ?? throw new InvalidOperationException("repo root");
    }

    private static List<string> Corpus(string root)
    {
        var lines = new List<string>();
        foreach (var name in new[] { "ru_frozen_v1.jsonl", "ru_clean_wiki_v1.jsonl" })
        {
            var path = Path.Combine(root, "ai", "data", "benchmark", name);
            foreach (var line in File.ReadLines(path))
            {
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                var text = r.TryGetProperty("target", out var t) ? t.GetString() : r.GetProperty("source").GetString();
                if (!string.IsNullOrWhiteSpace(text) && text.Length >= 20) lines.Add(text!);
            }
        }

        var distinct = lines.Distinct().ToList();
        var random = new Random(20261209);
        return distinct.OrderBy(_ => random.Next()).ToList();
    }

    /// <summary>What-if: the same run with suggestions of a given kind suppressed before they show.</summary>
    [TestMethod]
    [TestCategory("Bench")]
    [DataRow("baseline")]
    [DataRow("adds3")]
    [DataRow("adds3+nogeneral")]
    [DataRow("adds3+general4")]
    [DataRow("adds3+general4+conf")]
    [DataRow("adds3+general4+conf+stem")]
    public void PredictionBench_variants(string variant)
    {
        RequireBench();
        var corpus = Corpus(RepoRoot());
        var split = corpus.Count * 4 / 5;
        using var style = PersonalStyleService.CreateInMemory();
        var useGeneral = typeof(PersonalStyleService).GetProperty("UseGeneralVocabulary", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
        useGeneral.SetValue(style, true);
        for (var i = 0; i < split; i++) style.LearnNow(corpus[i]);

        long chars = 0, saved = 0, shown = 0, right = 0;
        foreach (var sentence in corpus.Skip(split))
        {
            chars += sentence.Length;
            string? lastShown = null;
            var at = 0;
            while (at < sentence.Length)
            {
                var text = sentence[..at];
                var p = style.Predict(text);
                if (p is { Completion.Length: > 0 })
                {
                    useGeneral.SetValue(style, false);
                    var personal = style.Predict(text);
                    useGeneral.SetValue(style, true);
                    var general = personal?.Word != p.Word;
                    var typed = p.Word.Length - p.Completion.Length;

                    if (variant.Contains("adds3") && p.Completion.Length < 3) p = null;
                    else if (variant.Contains("nogeneral") && general) p = null;
                    else if (variant.Contains("general4") && general && (typed < 4 || p.Completion.Length < 4)) p = null;
                    else if (variant.Contains("conf") && !general && !p.IsNextWord && p.Confidence < 0.5) p = null;
                }

                if (p is { Completion.Length: > 0 } && variant.Contains("stem") && !p.IsNextWord)
                {
                    // Complete only the part all likely forms share: «предложе» → «предложени».
                    var stemEnd = p.Word.Length;
                    while (stemEnd > text.Length && "аяоеёиыуюйьмхв".Contains(char.ToLowerInvariant(p.Word[stemEnd - 1]))) stemEnd--;
                    var keep = Math.Max(0, stemEnd - (p.Word.Length - p.Completion.Length));
                    if (keep >= 3 && keep < p.Completion.Length)
                        p = p with { Completion = p.Completion[..keep], Word = p.Word[..(p.Word.Length - p.Completion.Length + keep)] };
                }

                if (p is { Completion.Length: > 0 } && p.Word != lastShown)
                {
                    shown++;
                    lastShown = p.Word;
                    var rest = sentence[at..];
                    var whole = rest.StartsWith(p.Completion, StringComparison.Ordinal)
                                && (rest.Length == p.Completion.Length || !char.IsLetter(rest[p.Completion.Length]));
                    var stem = variant.Contains("stem") && rest.StartsWith(p.Completion, StringComparison.Ordinal);
                    if (whole || stem)
                    {
                        right++;
                        saved += p.Completion.Length - 1;
                        at += p.Completion.Length;
                        lastShown = null;
                        continue;
                    }
                }

                at++;
            }

            style.LearnNow(sentence);
        }

        File.AppendAllText(Path.Combine(Path.GetTempPath(), "wl-prediction-variants.txt"),
            $"{variant,-28} savings {(double)saved / chars:P1}  shown {shown,5}  right {right,5}  precision {(double)right / Math.Max(1, shown):P0}  wrong {shown - right,5}{Environment.NewLine}");
    }

    /// <summary>Where the shown suggestions come from and how often each kind is right.</summary>
    [TestMethod]
    [TestCategory("Bench")]
    public void PredictionBench_breakdown()
    {
        RequireBench();
        var corpus = Corpus(RepoRoot());
        var split = corpus.Count * 4 / 5;
        using var style = PersonalStyleService.CreateInMemory();
        var useGeneral = typeof(PersonalStyleService).GetProperty("UseGeneralVocabulary", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
        useGeneral.SetValue(style, true);
        for (var i = 0; i < split; i++) style.LearnNow(corpus[i]);

        var stats = new SortedDictionary<string, (int Shown, int Right, int Saved)>(StringComparer.Ordinal);
        void Note(string key, bool right, int saved)
        {
            stats.TryGetValue(key, out var v);
            stats[key] = (v.Shown + 1, v.Right + (right ? 1 : 0), v.Saved + saved);
        }

        foreach (var sentence in corpus.Skip(split))
        {
            string? lastShown = null;
            var at = 0;
            while (at < sentence.Length)
            {
                var p = style.Predict(sentence[..at]);
                if (p is { Completion.Length: > 0 } && p.Word != lastShown)
                {
                    lastShown = p.Word;
                    useGeneral.SetValue(style, false);
                    var personal = style.Predict(sentence[..at]);
                    useGeneral.SetValue(style, true);
                    var source = personal?.Word == p.Word ? "personal" : "general";
                    var typed = p.Word.Length - p.Completion.Length;
                    var prefix = p.IsNextWord ? "0 next-word" : typed switch { 1 => "1", 2 => "2", 3 => "3", 4 => "4", _ => "5+" };
                    var conf = p.Confidence switch { < 0.5 => "conf<.5", < 0.7 => "conf.5-.7", < 0.9 => "conf.7-.9", _ => "conf>=.9" };
                    var gain = p.Completion.Length switch { <= 2 => "adds<=2", <= 4 => "adds3-4", _ => "adds5+" };

                    var rest = sentence[at..];
                    var right = rest.StartsWith(p.Completion, StringComparison.Ordinal)
                                && (rest.Length == p.Completion.Length || !char.IsLetter(rest[p.Completion.Length]));
                    var saved = right ? p.Completion.Length - 1 : 0;
                    Note($"{source} | prefix {prefix}", right, saved);
                    Note($"{source} | {conf}", right, saved);
                    Note($"{source} | {gain}", right, saved);
                    if (right)
                    {
                        at += p.Completion.Length;
                        lastShown = null;
                        continue;
                    }
                }

                at++;
            }

            style.LearnNow(sentence);
        }

        var lines = stats.Select(kv => $"{kv.Key,-32} shown {kv.Value.Shown,5}  right {kv.Value.Right,5}  ({(double)kv.Value.Right / kv.Value.Shown:P0})  saved {kv.Value.Saved,5}");
        File.WriteAllLines(Path.Combine(Path.GetTempPath(), "wl-prediction-breakdown.txt"), lines);
    }

    private static WriteLite.Language.Russian.RussianFormIndex? _index;

    /// <summary>The service the way App.xaml.cs builds it: real lexicon, general vocabulary, grammar fit.</summary>
    private static PersonalStyleService AppLike()
    {
        _index ??= WriteLite.Language.Russian.RussianFormIndex.Load();
        var index = _index;
        var style = PersonalStyleService.CreateInMemory(word => index?.Contains(word.ToLowerInvariant().Replace('ё', 'е')) ?? true);
        typeof(PersonalStyleService).GetProperty("UseGeneralVocabulary", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.SetValue(style, true);
        if (Environment.GetEnvironmentVariable("WL_BENCH_NOMODEL") is null)
        {
            typeof(PersonalStyleService).GetProperty("LanguageModel", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                ?.SetValue(style, (Func<WriteLite.AI.Local.MaskedLanguageScorer?>)(() => WriteLite.AI.Local.MaskedLanguageScorer.Shared));
        }

        if (index is not null)
        {
            var fit = new WriteLite.Services.Grammar.RussianContextFit(new WriteLite.Language.Russian.RussianMorphology(index));
            typeof(PersonalStyleService).GetProperty("ContextFit", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.SetValue(style, fit);
        }

        return style;
    }

    /// <summary>The app's configuration, end to end: count, accuracy and savings.</summary>
    [TestMethod]
    [TestCategory("Bench")]
    public void PredictionBench_app()
    {
        RequireBench();
        var corpus = Corpus(RepoRoot());
        var split = corpus.Count * 4 / 5;
        if (Environment.GetEnvironmentVariable("WL_GATES") is { } gates)
        {
            var parts = gates.Split(',');
            PersonalStyleService.ModelShareGate = double.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture);
            PersonalStyleService.ModelLeadGate = double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
        }

        if (Environment.GetEnvironmentVariable("WL_PW") is { } pw)
            PersonalStyleModel.PersonalWeight = double.Parse(pw, System.Globalization.CultureInfo.InvariantCulture);

        using var style = AppLike();
        for (var i = 0; i < split; i++) style.LearnNow(corpus[i]);

        long chars = 0, saved = 0, shown = 0, right = 0, general = 0, generalRight = 0;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        long calls = 0;
        foreach (var sentence in corpus.Skip(split))
        {
            chars += sentence.Length;
            string? lastShown = null;
            var at = 0;
            while (at < sentence.Length)
            {
                calls++;
                var p = style.Predict(sentence[..at]);
                if (p is { Completion.Length: > 0 } && p.Word != lastShown)
                {
                    shown++;
                    lastShown = p.Word;
                    var isGeneral = !p.IsNextWord && p.Confidence < 1 && Source(style, sentence[..at]) != p.Word;
                    if (isGeneral) general++;
                    var rest = sentence[at..];
                    if (rest.StartsWith(p.Completion, StringComparison.Ordinal)
                        && (rest.Length == p.Completion.Length || !char.IsLetter(rest[p.Completion.Length])))
                    {
                        right++;
                        if (isGeneral) generalRight++;
                        saved += p.Completion.Length - 1;
                        at += p.Completion.Length;
                        lastShown = null;
                        continue;
                    }
                }

                at++;
            }

            style.LearnNow(sentence);
        }

        File.AppendAllText(Path.Combine(Path.GetTempPath(), "wl-prediction-app.txt"),
            $"{Environment.GetEnvironmentVariable("WL_BENCH_LABEL") ?? "run",-10} shown {shown,5}  right {right,5}  precision {(double)right / shown:P1}  " +
            $"savings {(double)saved / chars:P1}  general {general} ({(double)generalRight / Math.Max(1, general):P0} right)  " +
            $"ms/keystroke {watch.Elapsed.TotalMilliseconds / calls:F2}{Environment.NewLine}");
    }

    private static string? Source(PersonalStyleService style, string text)
    {
        var flag = typeof(PersonalStyleService).GetProperty("UseGeneralVocabulary", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
        flag.SetValue(style, false);
        var personal = style.Predict(text)?.Word;
        flag.SetValue(style, true);
        return personal;
    }

    [TestMethod]
    [TestCategory("Bench")]
    [DataRow(false)]
    [DataRow(true)]
    public void PredictionBench_keystrokes(bool general)
    {
        RequireBench();
        var root = RepoRoot();
        var corpus = Corpus(root);
        var split = corpus.Count * 4 / 5;

        using var style = PersonalStyleService.CreateInMemory();
        var useGeneral = typeof(PersonalStyleService).GetProperty("UseGeneralVocabulary", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        if (general)
        {
            if (useGeneral is null) Assert.Inconclusive("This version has no general vocabulary.");
            useGeneral.SetValue(style, true);
        }

        for (var i = 0; i < split; i++) style.LearnNow(corpus[i]);

        long chars = 0, keys = 0, accepted = 0, shown = 0, wrong = 0, saved = 0, phrases = 0, crashes = 0;
        foreach (var sentence in corpus.Skip(split))
        {
            chars += sentence.Length;
            string? lastShown = null;
            var at = 0;
            while (at < sentence.Length)
            {
                WordPrediction? p = null;
                try
                {
                    p = style.Predict(sentence[..at]);
                }
                catch
                {
                    crashes++;
                }

                if (p is { Completion.Length: > 0 } && p.Word != lastShown)
                {
                    shown++;
                    lastShown = p.Word;
                    var rest = sentence[at..];
                    var fits = rest.StartsWith(p.Completion, StringComparison.Ordinal)
                               && (rest.Length == p.Completion.Length || !char.IsLetter(rest[p.Completion.Length]));
                    if (fits)
                    {
                        accepted++;
                        if (p.Completion.Contains(' ')) phrases++;
                        saved += p.Completion.Length - 1;
                        keys += 1;
                        at += p.Completion.Length;
                        lastShown = null;
                        continue;
                    }

                    wrong++;
                }

                keys++;
                at++;
            }

            style.LearnNow(sentence);
        }

        var report = $"general={general} train={split} test={corpus.Count - split} chars={chars} keys={keys} " +
                     $"savings={(double)saved / chars:P1} shown={shown} accepted={accepted} wrong={wrong} " +
                     $"precision={(double)accepted / Math.Max(1, shown):P1} phrases={phrases} crashes={crashes}";
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "wl-prediction-bench.txt"), report + Environment.NewLine);
        Console.WriteLine(report);
    }
}
