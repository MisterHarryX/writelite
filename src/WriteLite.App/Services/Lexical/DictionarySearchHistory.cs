using System.IO;
using System.Text.Json;

namespace WriteLite.Services.Lexical;

/// <summary>One word looked up on the dictionary page, with when it was last looked up.</summary>
public sealed record DictionarySearch(string Word, string Language, DateTimeOffset LastSearched, int Count);

/// <summary>
/// «История словаря»: every word looked up on the dictionary page, newest first, with the
/// date and time of the search. Kept on disk next to the user's other WriteLite data.
/// </summary>
/// <remarks>
/// <para>One row per word: looking a word up again moves it to the top with the new time and
/// counts the repeat, so the list answers both "what did I look up" and "what do I keep
/// looking up" without filling with duplicates.</para>
///
/// <para>Local only, like everything else the dictionary does. The words are never logged —
/// only counts reach the technical log.</para>
/// </remarks>
public sealed class DictionarySearchHistory
{
    public const int Capacity = 500;

    private readonly object _gate = new();
    private readonly string? _path;
    private readonly List<DictionarySearch> _items;
    private readonly Func<DateTimeOffset> _clock;

    private DictionarySearchHistory(string? path, List<DictionarySearch> items, Func<DateTimeOffset>? clock)
    {
        _path = path;
        _items = items;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WriteLite",
        "dictionary-history.json");

    /// <summary>In memory only, for tests.</summary>
    public static DictionarySearchHistory CreateEmpty(Func<DateTimeOffset>? clock = null) => new(null, [], clock);

    public static DictionarySearchHistory Load(string path, Func<DateTimeOffset>? clock = null)
    {
        try
        {
            if (File.Exists(path))
            {
                var document = JsonSerializer.Deserialize<Document>(File.ReadAllText(path));
                var items = (document?.Items ?? [])
                    .Where(i => !string.IsNullOrWhiteSpace(i.Word))
                    .OrderByDescending(i => i.LastSearched)
                    .Take(Capacity)
                    .ToList();
                return new DictionarySearchHistory(path, items, clock);
            }
        }
        catch (Exception exception)
        {
            CompatibilityLogger.Technical("dictionary-history-load-failed", $"type={exception.GetType().Name}");
        }

        return new DictionarySearchHistory(path, [], clock);
    }

    /// <summary>Raised after every change, on the thread that made it.</summary>
    public event EventHandler? Changed;

    public int Count
    {
        get
        {
            lock (_gate) return _items.Count;
        }
    }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<DictionarySearch> Snapshot()
    {
        lock (_gate) return _items.ToArray();
    }

    public void Record(string word, string language)
    {
        var trimmed = word.Trim();
        if (trimmed.Length == 0 || trimmed.Length > 80) return;

        lock (_gate)
        {
            var index = _items.FindIndex(i => string.Equals(i.Word, trimmed, StringComparison.CurrentCultureIgnoreCase));
            var count = 1;
            if (index >= 0)
            {
                count = _items[index].Count + 1;
                _items.RemoveAt(index);
            }

            _items.Insert(0, new DictionarySearch(trimmed, language, _clock(), count));
            if (_items.Count > Capacity) _items.RemoveRange(Capacity, _items.Count - Capacity);
            SaveUnlocked();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Remove(string word)
    {
        lock (_gate)
        {
            if (_items.RemoveAll(i => string.Equals(i.Word, word, StringComparison.CurrentCultureIgnoreCase)) == 0) return;
            SaveUnlocked();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        lock (_gate)
        {
            if (_items.Count == 0) return;
            _items.Clear();
            SaveUnlocked();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>«Сегодня», «Вчера», or the date — the heading a search is listed under.</summary>
    public static string DayLabel(DateTimeOffset when, DateTimeOffset now)
    {
        var day = when.LocalDateTime.Date;
        var today = now.LocalDateTime.Date;
        if (day == today) return "Сегодня";
        if (day == today.AddDays(-1)) return "Вчера";
        var culture = System.Globalization.CultureInfo.GetCultureInfo("ru-RU");
        return day.Year == today.Year
            ? day.ToString("d MMMM, dddd", culture)
            : day.ToString("d MMMM yyyy", culture);
    }

    private void SaveUnlocked()
    {
        if (_path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new Document { Items = _items.ToArray() }));
            if (File.Exists(_path)) File.Replace(temp, _path, null);
            else File.Move(temp, _path);
        }
        catch (Exception exception)
        {
            CompatibilityLogger.Technical("dictionary-history-save-failed", $"type={exception.GetType().Name}");
        }
    }

    private sealed class Document
    {
        public int SchemaVersion { get; set; } = 1;
        public DictionarySearch[]? Items { get; set; }
    }
}
