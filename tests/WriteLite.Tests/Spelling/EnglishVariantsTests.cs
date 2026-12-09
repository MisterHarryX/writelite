using WriteLite.Services.Spelling;

namespace WriteLite.Tests.Spelling;

/// <summary>
/// English findings measured on en_dev_v1 (December 2026): British spelling read as typos and
/// was even auto-"fixed" to American, and the stem of «doesn't» was reported on its own.
/// </summary>
[TestClass]
public sealed class EnglishVariantsTests
{
    [TestMethod]
    [DataRow("colour")]
    [DataRow("neighbours")]
    [DataRow("favourite")]
    [DataRow("centre")]
    [DataRow("theatres")]
    [DataRow("cancelled")]
    [DataRow("travelling")]
    [DataRow("organise")]
    [DataRow("realised")]
    [DataRow("organisation")]
    [DataRow("analyse")]
    [DataRow("catalogue")]
    [DataRow("defence")]
    [DataRow("licence")]
    [DataRow("grey")]
    [DataRow("programme")]
    public void British_spelling_is_a_known_word(string word)
    {
        Assert.IsTrue(EnglishSpelling.IsKnown(word), word);
    }

    [TestMethod]
    [DataRow("untill")]
    [DataRow("aftre")]
    [DataRow("othre")]
    [DataRow("recieved")]
    [DataRow("goverment")]
    [DataRow("seperate")]
    public void Real_typos_are_still_typos(string word)
    {
        Assert.IsFalse(EnglishSpelling.IsKnown(word), word);
    }

    [TestMethod]
    [DataRow("It doesn't matter.", "doesn")]
    [DataRow("We couldn’t stay.", "couldn")]
    [DataRow("They didn't call.", "didn")]
    public void The_stem_of_a_contraction_is_not_checked_on_its_own(string text, string stem)
    {
        var start = text.IndexOf(stem, StringComparison.Ordinal);
        Assert.IsTrue(EnglishSpelling.IsContractionStem(text, start, stem));
        Assert.IsNull(EnglishSpelling.TryCreateIssue(text, start, stem,
            (w, l, _) => new SpellCheckResult(w, l, true, []), CancellationToken.None));
    }
}
