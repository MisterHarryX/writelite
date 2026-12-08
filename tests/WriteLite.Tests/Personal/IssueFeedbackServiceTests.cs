using System.IO;
using WriteLite.Models;
using WriteLite.Services.Personal;
using WriteLite.Services.Rules;

namespace WriteLite.Tests.Personal;

/// <summary>
/// Adaptation from what the user does with remarks: when the card offers to switch a kind off,
/// when weak findings of a kind stop being shown, and what is never quieted.
/// </summary>
[TestClass]
public sealed class IssueFeedbackServiceTests
{
    private static IssueFeedbackService NewService()
        => new(Path.Combine(Path.GetTempPath(), "wl-feedback-test-" + Guid.NewGuid() + ".json"));

    /// <summary>A remark of the «точка в конце» kind, found through the catalog so the test follows it.</summary>
    private static TextIssue KindIssue(string kindId, double confidence = 0.8)
    {
        var kind = IssueKindCatalog.Find(kindId) ?? throw new AssertFailedException($"no kind {kindId}");
        var prefix = kind.RulePrefixes.FirstOrDefault() ?? throw new AssertFailedException($"kind {kindId} has no rule ids");
        var rule = prefix.EndsWith('*') ? prefix.TrimEnd('*') + "-test" : prefix;
        return new TextIssue(0, 1, "a", "b", "t", "e", IssueCategory.Punctuation, IssueSeverity.Suggestion,
            CanApplyAutomatically: false, RuleId: rule, Confidence: confidence);
    }

    [TestMethod]
    public void RepeatedIgnores_OfferToMute_AndApplyingWithdrawsTheOffer()
    {
        var service = NewService();
        var issue = KindIssue("terminal-mark");

        for (var i = 0; i < IssueFeedbackService.OfferAfter - 1; i++) service.Record(issue, IssueFeedback.Ignored);
        Assert.IsFalse(service.ShouldOfferMute(issue));
        service.Record(issue, IssueFeedback.Ignored);
        Assert.IsTrue(service.ShouldOfferMute(issue));

        service.Record(issue, IssueFeedback.Applied);
        Assert.IsFalse(service.ShouldOfferMute(issue), "a kind the user just applied is wanted");
    }

    [TestMethod]
    public void UnknownWords_AreNeverOfferedForMuting()
    {
        var service = NewService();
        var issue = KindIssue("unknown-words");
        for (var i = 0; i < 50; i++) service.Record(issue, IssueFeedback.Ignored);

        Assert.IsFalse(service.ShouldOfferMute(issue));
    }

    [TestMethod]
    public void IgnoredKinds_AreNeverHidden()
    {
        // The user asked that errors always stay underlined: no amount of ignoring may filter one.
        var service = NewService();
        var issue = KindIssue("terminal-mark", confidence: 0.75);
        for (var i = 0; i < 50; i++) service.Record(issue, IssueFeedback.Ignored);

        Assert.IsTrue(IssuePreferences.Allows(issue));
    }

    [TestMethod]
    public void Continuations_StopWhenNeverTaken_AndResetRestoresThem()
    {
        var service = NewService();
        for (var i = 0; i < IssueFeedbackService.ContinuationGiveUpAfter; i++) service.RecordContinuation(taken: false);
        Assert.IsFalse(service.ContinuationsWanted);

        service.Reset();
        Assert.IsTrue(service.ContinuationsWanted);
    }

    [TestMethod]
    public void Counts_SurviveARestart_AndHoldNoText()
    {
        var path = Path.Combine(Path.GetTempPath(), "wl-feedback-test-" + Guid.NewGuid() + ".json");
        var issue = KindIssue("terminal-mark");
        new IssueFeedbackService(path).Record(issue, IssueFeedback.Ignored);

        var reloaded = new IssueFeedbackService(path).StatsFor("terminal-mark");
        var stored = File.ReadAllText(path);
        File.Delete(path);

        Assert.AreEqual(1, reloaded.Ignored);
        Assert.IsFalse(stored.Contains("\"a\"") || stored.Contains("\"b\""), "only counts may be stored: " + stored);
    }
}
