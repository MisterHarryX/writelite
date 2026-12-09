using System.Reflection;
using WriteLite.AI.Local;
using WriteLite.Services.Personal;

namespace WriteLite.Tests.Personal;

/// <summary>
/// Word prediction choosing by what the sentence says, on the shipped language model.
/// Inconclusive when the model is not deployed next to the tests.
/// </summary>
[TestClass]
public sealed class PredictionMeaningTests
{
    private static PersonalStyleService Service(bool general)
    {
        if (MaskedLanguageScorer.Shared is null) Assert.Inconclusive("The language model is not deployed next to the tests.");
        var style = PersonalStyleService.CreateInMemory();
        style.UseGeneralVocabulary = general;
        style.LanguageModel = () => MaskedLanguageScorer.Shared;
        return style;
    }

    [TestMethod]
    public void Of_the_users_own_forms_the_one_the_sentence_needs_is_shown()
    {
        using var style = Service(general: false);
        // «вопрос» is written more often than «вопросы», so frequency alone would offer it.
        foreach (var sentence in new[]
                 {
                     "Это хороший вопрос.", "У меня вопрос по договору.", "Вопрос решён.", "Есть вопрос к тебе.",
                     "Мы обсудили все вопросы.", "Ответь на вопросы клиента.",
                 })
        {
            style.LearnNow(sentence);
        }

        var prediction = style.Predict("Мы обсудили все вопр");

        Assert.IsNotNull(prediction);
        Assert.AreEqual("вопросы", prediction.Word);
    }

    [TestMethod]
    public void Without_the_model_the_count_of_shown_suggestions_is_decided_the_same_way()
    {
        using var style = Service(general: false);
        style.LearnNow("Спасибо за подробный ответ. Подробный план пришлю вечером.");
        var with = style.Predict("Жду подр");
        style.LanguageModel = null;
        var without = style.Predict("Жду подр");

        Assert.AreEqual(without is null, with is null, "The model chooses the word, never whether one is shown.");
    }
}
