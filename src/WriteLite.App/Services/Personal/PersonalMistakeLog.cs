using System.IO;
using System.Text.Json;
using WriteLite.Models;
using WriteLite.Services.Rules;

namespace WriteLite.Services.Personal;

/// <summary>A rule the user tends to break, with their own recent examples.</summary>
public sealed record PersonalMistake(ErrorLesson Lesson, int Count, IReadOnlyList<(string Written, string Correct)> Examples, DateTimeOffset Last);

/// <summary>
/// «Мои частые ошибки»: which rules of Russian the user's own corrections were about.
/// </summary>
/// <remarks>
/// <para>Learned from the user's text, one accepted correction at a time: each correction they
/// apply is explained by <see cref="ErrorLessons"/>, and the lesson is counted. The reference
/// page then opens on the rules this person actually needs, with their words as examples, and a
/// card can say «такая ошибка у вас уже была» — the part of learning a reference alone cannot
/// do.</para>
///
/// <para>Stored locally next to the personal style library: the lesson id, the word as written
/// and as corrected, and the date. No sentences.</para>
/// </remarks>
public sealed class PersonalMistakeLog
{
    private const int Capacity = 2000;

    private readonly object _gate = new();
    private readonly string? _path;
    private readonly List<Entry> _entries;

    private PersonalMistakeLog(string? path, List<Entry> entries)
    {
        _path = path;
        _entries = entries;
    }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WriteLite",
        "personal-mistakes.json");

    /// <summary>
    /// The user's log, set by the app at startup. Null elsewhere (tests), so nothing but the
    /// running application ever writes the user's file.
    /// </summary>
    public static PersonalMistakeLog? Current { get; set; }

    public static PersonalMistakeLog CreateEmpty() => new(null, []);

    public static PersonalMistakeLog Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var entries = JsonSerializer.Deserialize<Entry[]>(File.ReadAllText(path)) ?? [];
                return new PersonalMistakeLog(path, entries.Where(e => ErrorLessons.Find(e.LessonId) is not null).ToList());
            }
        }
        catch (Exception exception)
        {
            CompatibilityLogger.Technical("personal-mistakes-load-failed", $"type={exception.GetType().Name}");
        }

        return new PersonalMistakeLog(path, []);
    }

    public event EventHandler? Changed;

    /// <summary>Counts an applied correction under the rule that explains it, if any.</summary>
    public void Record(TextIssue issue, string? text = null)
    {
        if (ErrorLessons.Explain(issue, text) is not { } explained) return;

        // Layout slips are not something to learn a rule for.
        if (explained.Lesson == ErrorLessons.Layout) return;

        lock (_gate)
        {
            _entries.Add(new Entry
            {
                LessonId = explained.Lesson.Id,
                Written = Short(explained.Written),
                Correct = Short(explained.Correct),
                When = DateTimeOffset.Now,
            });
            if (_entries.Count > Capacity) _entries.RemoveRange(0, _entries.Count - Capacity);
            SaveUnlocked();
        }

        CompatibilityLogger.Technical("personal-mistake-recorded", $"lesson={explained.Lesson.Id}");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>How many times the user has made the mistake this lesson explains.</summary>
    public int CountOf(string lessonId)
    {
        lock (_gate) return _entries.Count(e => e.LessonId == lessonId);
    }

    /// <summary>The rules broken most often, each with the latest few of the user's own examples.</summary>
    public IReadOnlyList<PersonalMistake> Top(int count = 8)
    {
        lock (_gate)
        {
            return _entries
                .GroupBy(e => e.LessonId)
                .Select(g => (Lesson: ErrorLessons.Find(g.Key), Items: g.OrderByDescending(e => e.When).ToArray()))
                .Where(x => x.Lesson is not null)
                .OrderByDescending(x => x.Items.Length)
                .ThenByDescending(x => x.Items[0].When)
                .Take(count)
                .Select(x => new PersonalMistake(
                    x.Lesson!,
                    x.Items.Length,
                    x.Items
                        .Select(e => (e.Written, e.Correct))
                        .Distinct()
                        .Take(3)
                        .ToArray(),
                    x.Items[0].When))
                .ToArray();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            SaveUnlocked();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static string Short(string value) => value.Length <= 48 ? value : value[..48];

    private void SaveUnlocked()
    {
        if (_path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_entries));
            if (File.Exists(_path)) File.Replace(temp, _path, null);
            else File.Move(temp, _path);
        }
        catch (Exception exception)
        {
            CompatibilityLogger.Technical("personal-mistakes-save-failed", $"type={exception.GetType().Name}");
        }
    }

    private sealed class Entry
    {
        public string LessonId { get; set; } = string.Empty;
        public string Written { get; set; } = string.Empty;
        public string Correct { get; set; } = string.Empty;
        public DateTimeOffset When { get; set; }
    }
}
