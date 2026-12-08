using WriteLite.Language.Russian;
using WriteLite.Models;
using WriteLite.Services;
using WriteLite.Services.Grammar;
using WriteLite.Services.Rules;

namespace WriteLite.Tests.Language;

/// <summary>
/// Phrase-level agreement added 2026-12-08: a direct object left in the nominative, agreement
/// judged on the readings the governor allows, the analytic future, predicate adjectives,
/// numeral subjects — and the homonymy traps each of them must stay silent on.
/// </summary>
/// <remarks>
/// None of these sentences is in the frozen corpus or the development set; they are a third
/// sample of the same structures, so a rule that only fits its measurement data fails here.
/// </remarks>
[TestClass]
public sealed class PhraseAgreementTests
{
    private static RussianFormIndex? _index;
    private static RuleBasedAnalyzer? _analyzer;

    [ClassInitialize]
    public static void Load(TestContext _)
    {
        _index = RussianFormIndex.Load();
        _analyzer = new RuleBasedAnalyzer(RuleCatalog.LoadDefault(), _index);
    }

    private static IReadOnlyList<TextIssue> Agreement(string text)
    {
        Assert.IsNotNull(_analyzer, "form index is not deployed");
        return _analyzer.Analyze(text).Where(i => i.RuleId == "ru.grammar.agreement").ToArray();
    }

    private static void AssertFix(string text, string original, string replacement)
    {
        var found = Agreement(text);
        Assert.IsTrue(
            found.Any(i => i.Original == original && i.Replacement == replacement),
            $"«{text}»: expected «{original}» -> «{replacement}», got: "
            + (found.Count == 0 ? "nothing" : string.Join("; ", found.Select(i => $"«{i.Original}» -> «{i.Replacement}»"))));
    }

    private static void AssertClean(string text)
    {
        var found = Agreement(text);
        Assert.IsEmpty(
            found,
            $"«{text}» is correct, but the rule offered: "
            + string.Join("; ", found.Select(i => $"«{i.Original}» -> «{i.Replacement}»")));
    }

    // ── direct object ───────────────────────────────────────────────────────

    [TestMethod]
    public void DirectObject_InTheNominative_IsMovedToTheAccusative()
    {
        AssertFix("Бабушка испекла вкусная булка.", "вкусная булка", "вкусную булку");
        AssertFix("Я прочитал интересная статья.", "интересная статья", "интересную статью");
        AssertFix("Он показал нам старая карта.", "старая карта", "старую карту");
    }

    [TestMethod]
    public void DirectObject_Animate_TakesTheGenitiveShape()
        => AssertFix("Я позвал мой младший брат.", "мой младший брат", "моего младшего брата");

    [TestMethod]
    public void DirectObject_TrapsStaySilent()
    {
        AssertClean("У меня есть новая машина.");
        AssertClean("Меня зовут Анна.");
        AssertClean("Её назвали Мария.");
        AssertClean("Рассказала эту историю бабушка.");
        AssertClean("Я знаю мама придёт.");
        AssertClean("Он стал хорошим врачом.");
        AssertClean("Она купила мою любимую книгу.");
    }

    // ── agreement under a governor ──────────────────────────────────────────

    [TestMethod]
    public void Agreement_IsJudgedOnTheGovernedReadings()
    {
        AssertFix("Он гулял с этим собакой.", "этим", "этой");
        AssertFix("Мы думали о новом работе.", "новом", "новой");
    }

    [TestMethod]
    public void SubstantivisedHead_WithAGenitive_IsNotAnError()
    {
        AssertClean("Ключ хранится в переменной окружения.");
        AssertClean("Мы ждали в приёмной директора.");
        AssertClean("Он работает в столовой завода.");
    }

    // ── government of verbs and short adjectives ────────────────────────────

    [TestMethod]
    public void Government_RepairsTheWholePhrase_AndItsHomogeneousPartner()
    {
        AssertFix("Мы гордимся нашего города.", "нашего города", "нашим городом");
        AssertFix("Они гордятся своей школой и своего учителя.", "своего учителя", "своим учителем");
    }

    [TestMethod]
    public void ShortAdjective_GovernsLikeItsVerb()
        => AssertFix("Он доволен свой выбор.", "свой выбор", "своим выбором");

    // ── numerals ────────────────────────────────────────────────────────────

    [TestMethod]
    public void Raz_AfterTwoToFour_IsGenitiveSingular()
    {
        AssertFix("Я был там четыре раз.", "раз", "раза");
        AssertClean("Я был там четыре раза.");
        AssertClean("Раз уж пришёл, садись.");
    }

    [TestMethod]
    public void NumeralSubject_TakesAPluralVerb()
    {
        AssertFix("У дома росла три берёзы.", "росла", "росли");
        AssertClean("У дома росли три берёзы.");
        AssertClean("У дома росло три берёзы.");
        AssertClean("Он купил две тетради.");
    }

    // ── analytic future ─────────────────────────────────────────────────────

    [TestMethod]
    public void FutureAuxiliary_WithAPastVerb_TakesTheInfinitive()
    {
        AssertFix("Мы будем ждали вас.", "ждали", "ждать");
        AssertFix("Она будет учила стихи.", "учила", "учить");
        AssertClean("Мы будем ждать вас.");
        AssertClean("Он был ждал её весь вечер.");
    }

    // ── predicate adjective ─────────────────────────────────────────────────

    [TestMethod]
    public void PredicateAdjective_AgreesWithItsSubject()
    {
        AssertFix("Эти вопросы очень трудный.", "трудный", "трудные");
        AssertFix("Моя комната совсем маленький.", "маленький", "маленькая");
        AssertClean("Эти вопросы очень трудные.");
        AssertClean("Моя комната совсем маленькая.");
        AssertClean("Эти вопросы трудный экзамен не решит.");
    }

    // ── irregular past ──────────────────────────────────────────────────────

    [TestMethod]
    public void PastWithoutL_IsStillAVerb()
    {
        var verb = new RussianMorphology(_index!).Verb("принёс");
        Assert.IsNotNull(verb);
        Assert.IsTrue(verb.Value.IsPast);
        Assert.AreEqual(RuGender.Masc, verb.Value.Gender);
    }
}
