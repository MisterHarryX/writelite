using System.IO;
using System.Text.Json;
using WriteLite.Models;
using WriteLite.Services.Rules;

namespace WriteLite.Services.Personal;

/// <summary>What the user did with one remark.</summary>
public enum IssueFeedback
{
    Applied,
    Ignored,
}

/// <summary>Accept/ignore counts for one kind of remark.</summary>
public sealed record IssueKindStats(int Applied, int Ignored)
{
    public int Decisions => Applied + Ignored;
}

/// <summary>
/// Learns which kinds of remark this user wants, from what they do with them, and adapts.
/// </summary>
/// <remarks>
/// <para><b>Why.</b> «Не показывать такие» exists, but people rarely look for a switch; they press
/// «Пропустить» again and again and conclude the product nags. The pattern is visible from the
/// outside — the same kind ignored many times and never applied — and the product can act on it.</para>
///
/// <para><b>What it does — and does not.</b> Every finding stays underlined: the user asked
/// (2026-12-08) that the presence of errors always be shown, so adaptation never hides one. What
/// it changes is the conversation about them: past <see cref="OfferAfter"/> one-sided rejections
/// the correction card says «Вы часто пропускаете такие — скрыть их?» and the user decides.
/// Applying a finding of the kind withdraws the offer. Unknown words and keyboard layout are
/// never offered for muting — those are mistakes, not preferences. Only counts per kind are
/// stored, never a word of the text.</para>
///
/// <para>The same ledger decides whether to keep asking the local model for continuations in
/// other applications: offered many times and never taken, they cost CPU for nothing.</para>
/// </remarks>
public sealed class IssueFeedbackService
{
    /// <summary>One-sided rejections after which the card offers to switch the kind off.</summary>
    public const int OfferAfter = 4;

    /// <summary>Continuations offered without one being taken before they stop being requested.</summary>
    public const int ContinuationGiveUpAfter = 30;

    /// <summary>Kinds the adaptation never quiets: these are errors, not preferences.</summary>
    private static readonly HashSet<string> Protected = new(StringComparer.Ordinal)
    {
        "unknown-words", "keyboard-layout",
    };

    private const string ContinuationKey = "continuation";

    private readonly string _path;
    private readonly object _gate = new();
    private Dictionary<string, IssueKindStats>? _stats;

    public IssueFeedbackService(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WriteLite",
            "issue-feedback.json");
    }

    public event EventHandler? Changed;

    /// <summary>The application's instance, for surfaces built before the shell wires them; null in tests.</summary>
    public static IssueFeedbackService? Current { get; set; }

    /// <summary>Records what the user did with <paramref name="issue"/>.</summary>
    public void Record(TextIssue issue, IssueFeedback feedback)
    {
        ArgumentNullException.ThrowIfNull(issue);
        if (issue.RuleId == "ru.writing.continuation")
        {
            RecordContinuation(feedback == IssueFeedback.Applied);
            return;
        }

        if (IssueKindCatalog.KindOf(issue) is not { } kind) return;
        Update(kind.Id, s => feedback == IssueFeedback.Applied
            ? s with { Applied = s.Applied + 1 }
            : s with { Ignored = s.Ignored + 1 });
    }

    /// <summary>Counts a continuation shown (<c>false</c>) or taken (<c>true</c>).</summary>
    public void RecordContinuation(bool taken)
        => Update(ContinuationKey, s => taken ? s with { Applied = s.Applied + 1 } : s with { Ignored = s.Ignored + 1 });

    public IssueKindStats StatsFor(string kindId)
    {
        lock (_gate) return Load().TryGetValue(kindId, out var s) ? s : new IssueKindStats(0, 0);
    }

    /// <summary>Every kind with any decision recorded, for the settings page.</summary>
    public IReadOnlyDictionary<string, IssueKindStats> All
    {
        get
        {
            lock (_gate) return new Dictionary<string, IssueKindStats>(Load());
        }
    }

    /// <summary>True when the card should suggest switching this issue's kind off.</summary>
    public bool ShouldOfferMute(TextIssue issue)
    {
        if (IssueKindCatalog.KindOf(issue) is not { } kind || Protected.Contains(kind.Id)) return false;
        return IsOffered(StatsFor(kind.Id));
    }

    /// <summary>
    /// The offer stands after <see cref="OfferAfter"/> ignores, and each applied finding of the
    /// kind raises the bar by as many again — the user has just shown they want some of them.
    /// </summary>
    public static bool IsOffered(IssueKindStats stats) => stats.Ignored >= OfferAfter * (stats.Applied + 1);

    /// <summary>False once continuations have been offered many times and never taken.</summary>
    public bool ContinuationsWanted
    {
        get
        {
            var s = StatsFor(ContinuationKey);
            return s.Applied > 0 || s.Ignored < ContinuationGiveUpAfter;
        }
    }

    /// <summary>Forgets everything learned — the settings page's «Сбросить».</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _stats = [];
            Save();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Update(string key, Func<IssueKindStats, IssueKindStats> change)
    {
        lock (_gate)
        {
            var stats = Load();
            stats[key] = change(stats.TryGetValue(key, out var s) ? s : new IssueKindStats(0, 0));
            Save();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private Dictionary<string, IssueKindStats> Load()
    {
        if (_stats is not null) return _stats;
        try
        {
            if (File.Exists(_path))
            {
                _stats = JsonSerializer.Deserialize<Dictionary<string, IssueKindStats>>(File.ReadAllText(_path)) ?? [];
                return _stats;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            CompatibilityLogger.Technical("issue-feedback-load-failed", ex);
        }

        _stats = [];
        return _stats;
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_stats));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CompatibilityLogger.Technical("issue-feedback-save-failed", ex);
        }
    }
}
