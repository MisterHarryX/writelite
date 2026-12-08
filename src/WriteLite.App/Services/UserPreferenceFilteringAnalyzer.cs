using WriteLite.Models;
using WriteLite.Services.LanguageEngine;
using WriteLite.Services.Spelling;

namespace WriteLite.Services;

/// <summary>
/// Applies the user's own decisions — words in «Мой словарь», ignored words and findings — to
/// a lane that does not go through the orchestrator.
/// </summary>
/// <remarks>
/// The fast lane publishes first and the orchestrated lane replaces it a moment later. Only
/// the second one consulted the dictionary and the ignore list, so a word just added to the
/// dictionary, or a finding just ignored, came straight back on the next keystroke and stayed
/// until the slow lane caught up — which in a busy messenger it often never did.
/// </remarks>
public sealed class UserPreferenceFilteringAnalyzer(
    ITextAnalyzer inner,
    UserDictionaryService dictionary,
    WriteLiteIgnoreService ignore) : ITextAnalyzer
{
    public IReadOnlyList<TextIssue> Analyze(string text) => Filter(inner.Analyze(text));

    public async Task<IReadOnlyList<TextIssue>> AnalyzeAsync(string text, CancellationToken cancellationToken = default)
        => Filter(await inner.AnalyzeAsync(text, cancellationToken).ConfigureAwait(false));

    private IReadOnlyList<TextIssue> Filter(IReadOnlyList<TextIssue> issues)
    {
        if (issues.Count == 0) return issues;

        List<TextIssue>? kept = null;
        for (var i = 0; i < issues.Count; i++)
        {
            var issue = issues[i];
            var drop = ignore.IsIgnored(issue)
                       || (issue.Category == IssueCategory.Orthography
                           && issue.Original.Trim() is { Length: > 0 } word
                           && dictionary.Contains(word));
            if (drop)
            {
                kept ??= issues.Take(i).ToList();
            }
            else
            {
                kept?.Add(issue);
            }
        }

        return kept ?? issues;
    }
}
