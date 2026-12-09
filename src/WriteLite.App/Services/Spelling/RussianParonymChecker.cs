using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using WriteLite.AI.Local;

namespace WriteLite.Services.Spelling;

/// <summary>
/// Paronyms and homophones: «предвыборная компания», «одень шапку», «эффектный способ
/// снизить расходы» — words spelled correctly that do not belong in their sentence.
/// </summary>
/// <remarks>
/// <para><b>Candidates come from a table, not from guessing.</b> <c>forms.json</c>, built by
/// <c>ai/scripts/build_paronym_table.py</c>, maps every form of a classic paronym or homophone
/// to the same form of its partners: «кампанию» → «компанию», «надел» → «одел». The list is
/// the standard school paronym vocabulary plus same-sounding spellings; loose meaning
/// neighbours («говорить / сказать») are deliberately absent, because measured on correct
/// text they were nearly all of the false alarms.</para>
///
/// <para><b>Context decides.</b> The sentence is scored by a small masked language model as
/// written and with each partner substituted; a partner is proposed only when it reads better
/// by <see cref="Margin"/> nats of pseudo-log-likelihood. Measured in December 2026 that
/// margin found 28 of the 80 paronym errors of the frozen corpus with no wrong fix, and
/// flagged 6 of 3 000 correct Wiktionary sentences.</para>
///
/// <para>A finding is a suggestion, never applied automatically: the evidence is a model's
/// preference, and turning a correct word into its paronym is worse than missing an error.</para>
/// </remarks>
public sealed partial class RussianParonymChecker : IDisposable
{
    /// <summary>How much better, in nats, the partner must read before it is proposed.</summary>
    public const double Margin = 4.0;

    /// <summary>Sentences longer than this are scored on a window around the word.</summary>
    private const int WindowChars = 200;

    private readonly MaskedLanguageScorer _scorer;
    private readonly Dictionary<string, string[]> _forms;
    private bool _disposed;
    private bool _ownsScorer;

    private RussianParonymChecker(MaskedLanguageScorer scorer, Dictionary<string, string[]> forms)
    {
        _scorer = scorer;
        _forms = forms;
    }

    public int FormCount => _forms.Count;

    public string ModelVersion => _scorer.Version;

    public readonly record struct Finding(int Start, int Length, string Original, string Replacement, double Gain);

    public static RussianParonymChecker? TryLoad(string? directory = null)
    {
        var shared = directory is null;
        directory ??= MaskedLanguageScorer.DefaultDirectory;
        var formsPath = Path.Combine(directory, "forms.json");
        if (!File.Exists(formsPath)) return null;

        Dictionary<string, string[]> forms;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(formsPath));
            forms = new Dictionary<string, string[]>(StringComparer.Ordinal);
            foreach (var entry in document.RootElement.GetProperty("forms").EnumerateObject())
            {
                forms[entry.Name] = entry.Value.EnumerateArray().Select(v => v.GetString()!).Where(v => v is { Length: > 0 }).ToArray();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            CompatibilityLogger.Technical("paronym-table-failed", $"type={ex.GetType().Name}");
            return null;
        }

        // The default model is shared with word prediction: one copy in memory.
        var scorer = shared ? MaskedLanguageScorer.Shared : MaskedLanguageScorer.TryLoad(directory);
        if (scorer is null)
        {
            CompatibilityLogger.Technical("paronym-model-missing", "paronym check off");
            return null;
        }

        CompatibilityLogger.Technical(
            "paronym-model-loaded",
            $"version={scorer.Version} forms={forms.Count} ms={scorer.LoadTime.TotalMilliseconds:F0}");
        return new RussianParonymChecker(scorer, forms) { _ownsScorer = !shared };
    }

    /// <summary>Whether a word could be a paronym at all — cheap, no model call.</summary>
    public bool IsCandidate(string word) => _forms.ContainsKey(Key(word));

    /// <summary>The paronym findings of one sentence.</summary>
    public IReadOnlyList<Finding> Check(string sentence, CancellationToken cancellationToken = default)
    {
        var findings = new List<Finding>();
        if (_disposed || string.IsNullOrWhiteSpace(sentence)) return findings;

        foreach (Match match in Word().Matches(sentence))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_forms.TryGetValue(Key(match.Value), out var partners) || partners.Length == 0) continue;

            // A capitalised word inside a sentence is a name: «Компания "Ромашка"», «Адресант».
            if (char.IsUpper(match.Value[0]) && !OpensSentence(sentence, match.Index)) continue;

            var (window, offset) = Window(sentence, match.Index, match.Length);
            var at = match.Index - offset;
            var variants = new List<string>(partners.Length + 1) { window };
            var replacements = new List<string>(partners.Length);
            foreach (var partner in partners)
            {
                var replacement = MatchCase(match.Value, partner);
                replacements.Add(replacement);
                variants.Add(window[..at] + replacement + window[(at + match.Length)..]);
            }

            double[] scores;
            try
            {
                scores = _scorer.Score(variants);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                CompatibilityLogger.Technical("paronym-score-failed", $"type={ex.GetType().Name}");
                return findings;
            }

            var best = -1;
            for (var i = 1; i < scores.Length; i++)
            {
                if (best < 0 || scores[i] > scores[best]) best = i;
            }

            var gain = scores[best] - scores[0];
            if (gain > Margin)
            {
                findings.Add(new Finding(match.Index, match.Length, match.Value, replacements[best - 1], gain));
            }
        }

        return findings;
    }

    private static string Key(string word) => word.ToLowerInvariant().Replace('ё', 'е');

    private static string MatchCase(string original, string replacement)
    {
        if (original.Length > 1 && original.All(ch => !char.IsLetter(ch) || char.IsUpper(ch)))
            return replacement.ToUpperInvariant();
        return char.IsUpper(original[0])
            ? char.ToUpperInvariant(replacement[0]) + replacement[1..]
            : replacement;
    }

    private static bool OpensSentence(string text, int index)
    {
        for (var at = index - 1; at >= 0; at--)
        {
            var ch = text[at];
            if (char.IsWhiteSpace(ch) || ch is '«' or '"' or '(' or '—' or '–' or '-') continue;
            return ch is '.' or '!' or '?' or '…' or '\n';
        }

        return true;
    }

    /// <summary>The sentence, or a window of whole words around the word when it is long.</summary>
    private static (string Text, int Offset) Window(string sentence, int start, int length)
    {
        if (sentence.Length <= WindowChars) return (sentence, 0);

        var from = Math.Max(0, start - WindowChars / 2);
        var to = Math.Min(sentence.Length, start + length + WindowChars / 2);
        while (from > 0 && !char.IsWhiteSpace(sentence[from - 1])) from--;
        while (to < sentence.Length && !char.IsWhiteSpace(sentence[to])) to++;
        return (sentence[from..to], from);
    }

    [GeneratedRegex(@"[А-Яа-яЁё]+(?:-[А-Яа-яЁё]+)?", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsScorer) _scorer.Dispose();
    }
}
