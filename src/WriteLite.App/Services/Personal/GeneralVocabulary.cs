using System.IO;

namespace WriteLite.Services.Personal;

/// <summary>
/// The commonest Russian word forms, for completing a word the user's own library has not seen
/// yet.
/// </summary>
/// <remarks>
/// <para>The personal library only offers words the user has written at least twice. That is
/// the right first choice — it is their vocabulary — and the wrong only choice: a new user, or a
/// new topic, got no completions at all. This is the fallback: the form-frequency list that
/// ships in <c>resources/lexical/ru-frequency.tsv</c>, cut to the most frequent forms and kept
/// sorted for prefix search.</para>
///
/// <para>Loaded on first use (≈150 k short strings) and shared; nothing is written.</para>
/// </remarks>
internal sealed class GeneralVocabulary
{
    /// <summary>Most frequent forms kept. Below this the list is mostly names and noise.</summary>
    public const int Size = 150_000;

    private static readonly Lazy<GeneralVocabulary?> SharedInstance = new(
        () => TryLoad(Path.Combine(AppContext.BaseDirectory, "resources", "lexical", "ru-frequency.tsv")),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly string[] _words;
    private readonly long[] _counts;

    private GeneralVocabulary(string[] words, long[] counts)
    {
        _words = words;
        _counts = counts;
    }

    public static GeneralVocabulary? Shared => SharedInstance.Value;

    public int Count => _words.Length;

    public static GeneralVocabulary? TryLoad(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var pairs = new List<(string Word, long Count)>(Size);
            foreach (var line in File.ReadLines(path))
            {
                if (pairs.Count >= Size) break;
                var tab = line.IndexOf('\t');
                if (tab <= 0) continue;
                var word = line[..tab].Trim().ToLowerInvariant();
                if (word.Length < 2 || !word.All(c => c is >= 'а' and <= 'я' or 'ё' or '-')) continue;
                if (!long.TryParse(line.AsSpan(tab + 1).Trim(), out var count)) continue;
                pairs.Add((word, count));
            }

            pairs.Sort((a, b) => string.CompareOrdinal(a.Word, b.Word));
            return new GeneralVocabulary([.. pairs.Select(p => p.Word)], [.. pairs.Select(p => p.Count)]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CompatibilityLogger.Technical("general-vocabulary-load-failed", ex);
            return null;
        }
    }

    /// <summary>The most frequent forms beginning with <paramref name="prefix"/>, most frequent first.</summary>
    public IReadOnlyList<(string Word, long Count)> StartingWith(string prefix, int take)
    {
        var low = Array.BinarySearch(_words, prefix, StringComparer.Ordinal);
        if (low < 0) low = ~low;

        var found = new List<(string Word, long Count)>();
        for (var i = low; i < _words.Length && _words[i].StartsWith(prefix, StringComparison.Ordinal); i++)
        {
            found.Add((_words[i], _counts[i]));
        }

        found.Sort((a, b) => b.Count.CompareTo(a.Count));
        return found.Count <= take ? found : found.GetRange(0, take);
    }
}
