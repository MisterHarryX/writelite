using System.IO;
using WriteLite.Language.Russian;
using WriteLite.Services.Grammar;
using WriteLite.Services.Personal;

namespace WriteLite.Tests.Personal;

/// <summary>
/// Type-ahead at the caret, accepted with Tab: the user's own words first, whole phrases they
/// always write, and — when their library has nothing — the commonest word in the form the
/// sentence takes.
/// </summary>
[TestClass]
public sealed class TypeAheadTests
{
    private static GeneralVocabulary Vocabulary(params (string Word, long Count)[] words)
    {
        var path = Path.Combine(Path.GetTempPath(), "wl-vocab-" + Guid.NewGuid() + ".tsv");
        File.WriteAllLines(path, words.Select(w => $"{w.Word}\t{w.Count}"));
        try
        {
            return GeneralVocabulary.TryLoad(path)!;
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void A_phrase_the_user_always_writes_comes_with_one_Tab()
    {
        var model = new PersonalStyleModel();
        foreach (var text in new[]
                 {
                     "С уважением Иван Петров.", "С уважением Иван Петров.", "Всегда с уважением Иван Петров.",
                     "Спасибо, с уважением Иван Петров!",
                 })
        {
            model.Learn(text, _ => true, 20_000, includeTrailingSentence: true);
        }

        var prediction = model.Predict("Жду ответа. С уваж");

        Assert.IsNotNull(prediction);
        Assert.AreEqual("ением иван петров", prediction.Completion.ToLowerInvariant());
    }

    [TestMethod]
    public void Without_a_library_the_commonest_word_completes()
    {
        using var style = PersonalStyleService.CreateInMemory();
        style.Vocabulary = Vocabulary(("магазин", 9_000), ("магазине", 4_000), ("магазинчик", 300), ("магнит", 2_000));

        var prediction = style.Predict("Я пошёл в маг");

        Assert.IsNotNull(prediction);
        Assert.AreEqual("маг" + prediction.Completion, prediction.Word);
        StringAssert.StartsWith(prediction.Word, "магазин");
    }

    [TestMethod]
    public void The_general_completion_takes_the_form_the_sentence_needs()
    {
        var index = RussianFormIndex.Load();
        if (index is null) Assert.Inconclusive("form index is not deployed");
        using var style = PersonalStyleService.CreateInMemory();
        style.ContextFit = new RussianContextFit(new RussianMorphology(index));
        style.Vocabulary = Vocabulary(("друзья", 9_000), ("друзей", 2_500), ("друзьях", 400));

        // «о» takes the prepositional: of three forms only «друзьях» fits, however rare.
        var prediction = style.Predict("Я часто думаю о друз");

        Assert.IsNotNull(prediction);
        Assert.AreEqual("друзьях", prediction.Word);

        // «с» allows the genitive and the instrumental alike: «с друзей», «с друзьями». With no
        // clear leader nothing is offered rather than a coin toss.
        style.Vocabulary = Vocabulary(("друзья", 9_000), ("друзьями", 3_000), ("друзей", 2_500));
        Assert.IsNull(style.Predict("Вчера гулял с друз"));
    }

    [TestMethod]
    public void No_clear_leader_means_no_suggestion()
    {
        using var style = PersonalStyleService.CreateInMemory();
        style.Vocabulary = Vocabulary(("пример", 1_000), ("приказ", 950), ("природа", 900));

        Assert.IsNull(style.Predict("Это при"), "three near-equal candidates are a guess, not a suggestion");
    }

    [TestMethod]
    public void Too_short_a_prefix_or_a_misspelt_word_is_never_offered()
    {
        using var style = PersonalStyleService.CreateInMemory(isKnownWord: w => w != "магазинн");
        style.Vocabulary = Vocabulary(("магазинн", 50_000), ("магазин", 10));

        Assert.IsNull(style.Predict("Я в ма"), "two letters are not enough to guess from");
        var prediction = style.Predict("Я в маг");
        Assert.IsTrue(prediction is null || prediction.Word != "магазинн", "a word the lexicon rejects must not be offered");
    }
}
