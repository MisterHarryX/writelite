using WriteLite.Services.Spelling;

namespace WriteLite.Tests.Spelling;

/// <summary>
/// The paronym check on the shipped model: errors it must catch, correct sentences it must
/// leave alone. Inconclusive when the model is not deployed next to the tests.
/// </summary>
[TestClass]
public sealed class RussianParonymCheckerTests
{
    private static RussianParonymChecker? _checker;

    [ClassInitialize]
    public static void Load(TestContext _) => _checker = RussianParonymChecker.TryLoad();

    [ClassCleanup]
    public static void Unload() => _checker?.Dispose();

    private static RussianParonymChecker Checker =>
        _checker ?? throw new AssertInconclusiveException("The paronym model is not deployed next to the tests.");

    [TestMethod]
    [DataRow("В следующем году начнётся предвыборная компания.", "компания", "кампания")]
    [DataRow("Наша кампания открыла новый офис в Казани.", "кампания", "компания")]
    [DataRow("Это очень эффектный способ снизить расходы.", "эффектный", "эффективный")]
    [DataRow("Он поставил роспись в конце документа.", "роспись", "подпись")]
    [DataRow("Говорят, в старом замке живёт приведение.", "приведение", "привидение")]
    // «Одень шапку» (+2 nats) and «представить кредит» (≈ +4) read better with the partner too,
    // but not by the margin: the check stays quiet rather than guess on thin evidence.
    public void Classic_paronym_errors_are_caught_with_the_right_word(string sentence, string written, string expected)
    {
        var finding = Checker.Check(sentence).SingleOrDefault(f => f.Original == written);

        Assert.AreNotEqual(default, finding, $"«{written}» was not flagged in: {sentence}");
        Assert.AreEqual(expected, finding.Replacement);
    }

    [TestMethod]
    [DataRow("Наша компания открыла новый офис в Казани.")]
    [DataRow("Надень шапку, на улице очень холодно.")]
    [DataRow("Банк отказался предоставить кредит на этих условиях.")]
    [DataRow("Прошу представить вам нашего нового сотрудника.")]
    [DataRow("Рекламная кампания началась в понедельник.")]
    [DataRow("Мы готовы оплатить сотрудникам перелёт и покрыть часть расходов.")]
    [DataRow("После этого он что есть мочи рванул в раздевалку.")]
    public void Correct_sentences_are_left_alone(string sentence)
    {
        Assert.HasCount(0, Checker.Check(sentence), sentence);
    }

    [TestMethod]
    public void A_capitalised_word_inside_a_sentence_is_a_name_and_is_not_checked()
    {
        Assert.HasCount(0, Checker.Check("Вчера в «Компании Ромашка» начались выборы."));
    }

    [TestMethod]
    public void Only_listed_paronyms_are_candidates()
    {
        Assert.IsTrue(Checker.IsCandidate("кампанию"));
        Assert.IsTrue(Checker.IsCandidate("надел"));
        Assert.IsFalse(Checker.IsCandidate("говорил"), "Loose meaning neighbours are not paronyms.");
        Assert.IsFalse(Checker.IsCandidate("есть"), "«есть» is «быть» or «to eat», never «будить».");
    }
}
