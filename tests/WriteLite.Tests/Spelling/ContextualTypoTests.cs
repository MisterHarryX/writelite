using WriteLite.Models;
using WriteLite.Services;
using WriteLite.Services.Spelling;

namespace WriteLite.Tests.Spelling;

/// <summary>
/// Typo handling that has to read the sentence: the form a slot takes, real-word typos that
/// masquerade as grammar, names the dictionary does not know, compounds, and marked-up text.
/// </summary>
/// <remarks>
/// The first test is the sentence the user typed on 2026-12-08 and sent a screenshot of.
/// The rest are a sample of the classes measured on 3 000 Wiktionary sentences and the frozen
/// corpus that day; none of these sentences is in either.
/// </remarks>
[TestClass]
public sealed class ContextualTypoTests
{
    private static readonly CompositeTextAnalyzer Analyzer = new(
        new RuleBasedAnalyzer(WriteLite.Services.Rules.RuleCatalog.LoadDefault(), WriteLite.Language.Russian.RussianFormIndex.Load()),
        new SpellTextAnalyzer(new LocalSpellChecker()));

    private static IReadOnlyList<TextIssue> Analyze(string text) => Analyzer.Analyze(text);

    private static string Describe(IReadOnlyList<TextIssue> issues)
        => issues.Count == 0 ? "nothing" : string.Join("; ", issues.Select(i => $"[{i.RuleId}] «{i.Original}» -> «{i.Replacement}»"));

    [TestMethod]
    public void TheUsersSentence_IsOneTypo_NotTwoGrammarErrors()
    {
        var issues = Analyze("Как твои дела мой дрогой друг");

        Assert.IsTrue(issues.Any(i => i.Original == "дрогой" && i.Replacement == "дорогой"), Describe(issues));
        Assert.IsFalse(issues.Any(i => i.RuleId == "ru.grammar.agreement"), "no agreement finding may remain: " + Describe(issues));
    }

    [TestMethod]
    public void TypoCandidate_IsTheFormTheSlotTakes()
    {
        var week = Analyze("Я уеду на неделч к родителям.");
        Assert.IsTrue(week.Any(i => i.Original == "неделч" && i.Replacement == "неделю"), Describe(week));

        var time = Analyze("У меня совсем нет времч на отдых.");
        Assert.IsTrue(time.Any(i => i.Original == "времч" && i.Replacement == "времени"), Describe(time));
    }

    [TestMethod]
    public void UnknownNameInsideASentence_IsNotCorrectedIntoACommonWord()
    {
        var issues = Analyze("Спецпосланник Стив Уиткофф прилетел в Петербург.");
        Assert.IsFalse(issues.Any(i => i.Original == "Уиткофф"), Describe(issues));
    }

    [TestMethod]
    public void Compound_IsNotSplitIntoTwoWords()
    {
        var issues = Analyze("Режиссёр передал кинонаграду в фонд.");
        Assert.IsFalse(issues.Any(i => i.Original == "кинонаграду"), Describe(issues));

        var glued = Analyze("Я не пришёл потомучто болел.");
        Assert.IsTrue(glued.Any(i => i.Original == "потомучто" && i.Replacement == "потому что"), Describe(glued));
    }

    [TestMethod]
    public void StressMarksAndSoftHyphens_DoNotSplitAWord()
    {
        var issues = Analyze("Он приложил ладонь, чтоб лучше слы́шать. Ес­ли бы знать.");
        Assert.IsFalse(issues.Any(i => i.RuleId.StartsWith("ru.spelling", StringComparison.Ordinal)), Describe(issues));
    }

    [TestMethod]
    public void IndeclinableBorrowing_GetsNoInventedForm()
    {
        var issues = Analyze("Она смонтировала ролик для сторес за час.");
        Assert.IsFalse(issues.Any(i => i.Replacement == "сториса"), Describe(issues));
    }

    [TestMethod]
    public void CorrectProse_StaysClean()
    {
        foreach (var sentence in new[]
                 {
                     "Министр подчеркнула важность реформы.",
                     "Бывшая председатель комиссии дала интервью.",
                     "Мы будем говорить друг другу «вы».",
                     "У него остались друзья, у которых он часто бывал.",
                     "Я в одну неделю отваживаю волков от стада.",
                     "Рыжики бесполезно было бы искать в осиннике.",
                     "Каждой четверти соответствует свой сосок.",
                     "Дамы носили веера на погашенье долгов.",
                     "Он записался в добровольцы.",
                     "А что за река была под мостом?",
                     "А что такое британская модель?",
                     "Так что я приду завтра.",
                     "Мы забыли про него.",
                     "Мама приготовила вкусный обед.",
                     "Был соляной бунт.",
                 })
        {
            var issues = Analyze(sentence).Where(i => i.RuleId != "ru.punctuation.terminal.insert").ToList();
            Assert.IsEmpty(issues, $"«{sentence}»: {Describe(issues)}");
        }
    }
}
