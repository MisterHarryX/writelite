using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WriteLite.Services.Translation;

/// <summary>One user rule for the translator: how a term is translated, or that it is kept.</summary>
/// <param name="Source">The term as it is written in the source text.</param>
/// <param name="Target">Its translation; empty means "keep the term exactly as it is".</param>
/// <param name="Direction">«ru-en», «en-ru» or «*» for both.</param>
public sealed record GlossaryEntry(string Source, string Target, string Direction = "*")
{
    [JsonIgnore]
    public bool KeepAsIs => string.IsNullOrWhiteSpace(Target);

    public bool AppliesTo(string from, string to)
        => Direction == "*" || string.Equals(Direction, $"{from}-{to}", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The user's translation glossary: product names to keep, terms with a fixed translation.
/// </summary>
/// <remarks>
/// A general-purpose model translates «заявка» as «application» in one message and «request» in
/// the next, and turns a product name into a common noun. People who translate their own writing
/// every day want the same word every time; the glossary is that promise, applied before the
/// model sees the text, so the model cannot overrule it. Stored as JSON beside the other user
/// data and read once.
/// </remarks>
public sealed class TranslationGlossary
{
    private readonly string _path;
    private readonly object _gate = new();
    private List<GlossaryEntry>? _entries;

    public TranslationGlossary(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WriteLite",
            "translation-glossary.json");
    }

    public event EventHandler? Changed;

    public IReadOnlyList<GlossaryEntry> Entries
    {
        get
        {
            lock (_gate) return [.. Load()];
        }
    }

    /// <summary>The entries that apply to one direction, longest term first.</summary>
    public IReadOnlyList<GlossaryEntry> For(string from, string to)
    {
        lock (_gate)
        {
            return Load()
                .Where(e => e.AppliesTo(from, to) && !string.IsNullOrWhiteSpace(e.Source))
                .OrderByDescending(e => e.Source.Length)
                .ToList();
        }
    }

    /// <summary>Adds or replaces the entry for <paramref name="entry"/>'s term and direction.</summary>
    public void Upsert(GlossaryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var normalised = entry with { Source = entry.Source.Trim(), Target = entry.Target.Trim() };
        if (normalised.Source.Length == 0) return;

        lock (_gate)
        {
            var list = Load();
            list.RemoveAll(e => string.Equals(e.Source, normalised.Source, StringComparison.OrdinalIgnoreCase)
                                && string.Equals(e.Direction, normalised.Direction, StringComparison.OrdinalIgnoreCase));
            list.Add(normalised);
            Save(list);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Remove(GlossaryEntry entry)
    {
        lock (_gate)
        {
            var list = Load();
            if (list.RemoveAll(e => e == entry) == 0) return;
            Save(list);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private List<GlossaryEntry> Load()
    {
        if (_entries is not null) return _entries;
        try
        {
            if (File.Exists(_path))
            {
                _entries = JsonSerializer.Deserialize<List<GlossaryEntry>>(File.ReadAllText(_path)) ?? [];
                return _entries;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            CompatibilityLogger.Technical("translation-glossary-load-failed", ex);
        }

        _entries = [];
        return _entries;
    }

    private void Save(List<GlossaryEntry> entries)
    {
        _entries = entries;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CompatibilityLogger.Technical("translation-glossary-save-failed", ex);
        }
    }
}
