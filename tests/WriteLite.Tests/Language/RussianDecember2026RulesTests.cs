using WriteLite.Language.Russian;
using WriteLite.Models;
using WriteLite.Services;
using WriteLite.Services.LanguageEngine;
using WriteLite.Services.Rules;
using WriteLite.Services.Spelling;

namespace WriteLite.Tests.Language;

/// <summary>
/// The December 2026 Russian work: «не/ни», the predicate dash, «впервые», -тся/-ться after
/// predicatives and subjects, candidate choice by how people err, the engine deferring to
/// WriteLite's own rules. Sentences are written for these tests, not taken from the benchmark.
/// </summary>
[TestClass]
public sealed class RussianDecember2026RulesTests
{
    private static RussianFormIndex? _index;
    private static RuleBasedAnalyzer _analyzer = null!;

    [ClassInitialize]
    public static void Setup(TestContext context)
    {
        _ = context;
        _index = RussianFormIndex.Load();
        _analyzer = new RuleBasedAnalyzer(RuleCatalog.LoadDefault(), _index);
    }

    [ClassCleanup]
    public static void Cleanup() => _index?.Dispose();

    private static IReadOnlyList<TextIssue> Issues(string text, string rulePrefix) =>
        _analyzer.Analyze(text).Where(i => i.RuleId.StartsWith(rulePrefix, StringComparison.Ordinal)).ToList();

    // ── не / ни ───────────────────────────────────────────────────────────────

    [TestMethod]
    [DataRow("Что бы ты не говорил, я останусь.", "не")]
    [DataRow("Как бы он не спешил, всё равно опоздал.", "не")]
    [DataRow("Где бы мы не жили, везде нам хорошо.", "не")]
    public void Concessive_clause_takes_ni(string text, string original)
    {
        var issue = Issues(text, "ru.spelling.ne-ni-concessive").Single();
        Assert.AreEqual(original, issue.Original);
        Assert.AreEqual("ни", issue.Replacement);
    }

    [TestMethod]
    [DataRow("Кто бы не хотел отдохнуть?")]
    [DataRow("Как бы не опоздать, выйдем пораньше.")]
    [DataRow("Он смотрел так, как будто бы и не узнал меня.")]
    public void Rhetorical_fear_and_comparison_keep_ne(string text)
    {
        Assert.IsEmpty(Issues(text, "ru.spelling.ne-ni"));
    }

    [TestMethod]
    [DataRow("Никто ни пришёл на собрание.")]
    [DataRow("Она ни знала, что ответить.")]
    public void Ni_before_a_verb_becomes_ne(string text)
    {
        Assert.AreEqual("не", Issues(text, "ru.spelling.ni-ne-verb").Single().Replacement);
    }

    [TestMethod]
    [DataRow("Он ни ест, ни пьёт.")]
    [DataRow("Сколько ни проси, он не уступит.")]
    [DataRow("Как ни странно, всё получилось.")]
    public void Series_and_concession_keep_ni(string text)
    {
        Assert.IsEmpty(Issues(text, "ru.spelling.ni-ne-verb"));
    }

    [TestMethod]
    public void Ne_razu_is_ni_razu() =>
        Assert.AreEqual("ни", Issues("Я не разу там не был.", "ru.spelling.ni-razu").Single().Replacement);

    [TestMethod]
    public void Ne_raz_is_left_alone() =>
        Assert.IsEmpty(Issues("Я не раз там бывал.", "ru.spelling.ni-razu"));

    [TestMethod]
    public void A_negated_series_takes_ni_twice() =>
        Assert.HasCount(2, Issues("В комнате не было не стола, не стула.", "ru.spelling.ne-ni-series"));

    [TestMethod]
    public void A_contrast_keeps_ne() =>
        Assert.IsEmpty(Issues("Нам нужен не стол, не стул, а шкаф.", "ru.spelling.ne-ni-series"));

    // ── «впервые», the dash ───────────────────────────────────────────────────

    [TestMethod]
    public void Preposition_and_adjective_forming_an_adverb_are_merged() =>
        Assert.AreEqual("впервые", Issues("Я в первые увидел море.", "ru.spelling.preposition-adverb").Single().Replacement);

    [TestMethod]
    public void A_following_noun_keeps_the_phrase_apart() =>
        Assert.IsEmpty(Issues("В первые дни отпуска шёл дождь.", "ru.spelling.preposition-adverb"));

    [TestMethod]
    [DataRow("Мой отец инженер.", "отец инженер", "отец — инженер")]
    [DataRow("Москва столица России.", "Москва столица", "Москва — столица")]
    public void Two_nominative_nouns_without_a_verb_take_a_dash(string text, string original, string replacement)
    {
        var issue = Issues(text, "ru.punctuation.predicate-dash").Single();
        Assert.AreEqual(original, issue.Original);
        Assert.AreEqual(replacement, issue.Replacement);
    }

    [TestMethod]
    [DataRow("Он инженер.")]
    [DataRow("Отец не инженер.")]
    [DataRow("Отец работает инженером.")]
    [DataRow("Брат друга пришёл.")]
    public void No_dash_with_a_pronoun_negation_verb_or_genitive(string text)
    {
        Assert.IsEmpty(Issues(text, "ru.punctuation.predicate-dash"));
    }

    // ── -тся / -ться ──────────────────────────────────────────────────────────

    [TestMethod]
    [DataRow("Мне трудно сосредоточится.", "сосредоточиться")]
    [DataRow("Нельзя торопится с выводами.", "торопиться")]
    public void A_predicative_takes_the_infinitive(string text, string expected)
    {
        Assert.AreEqual(expected, Issues(text, "ru.grammar.reflexive-infinitive").Single().Replacement);
    }

    [TestMethod]
    [DataRow("Он легко учится.")]
    [DataRow("Суть заключается в другом.")]
    [DataRow("Ждать приходится долго.")]
    [DataRow("Пусть посмеётся над нами.")]
    public void Manner_adverbs_nouns_in_t_and_inversion_are_left_alone(string text)
    {
        Assert.IsEmpty(Issues(text, "ru.grammar.reflexive-infinitive"));
    }

    [TestMethod]
    [DataRow("Он учиться в колледже.", "учится")]
    [DataRow("Студент учиться на третьем курсе.", "учится")]
    public void A_subject_right_before_takes_the_finite_form(string text, string expected)
    {
        Assert.AreEqual(expected, Issues(text, "ru.grammar.reflexive-finite").Single().Replacement);
    }

    [TestMethod]
    public void A_modal_later_in_the_clause_keeps_the_infinitive() =>
        Assert.IsEmpty(Issues("Он учиться не хочет.", "ru.grammar.reflexive-finite"));

    // ── agreement and candidate choice ────────────────────────────────────────

    [TestMethod]
    [DataRow("Я вижу красивую цветы.", "красивые")]
    [DataRow("Она надела новое туфли.", "новые")]
    public void A_singular_adjective_before_a_plural_object_agrees(string text, string expected)
    {
        Assert.AreEqual(expected, Issues(text, "ru.grammar.agreement").Single().Replacement);
    }

    [TestMethod]
    public void A_head_with_its_genitive_after_a_preposition_is_left_alone() =>
        Assert.IsEmpty(Issues("Значение хранится в переменной окружения.", "ru.grammar.agreement"));

    [TestMethod]
    [DataRow("сьел", new[] { "стел", "съел", "сел" }, "съел")]
    [DataRow("Дискорте", new[] { "Дисконте", "Дискорде" }, "Дискорде")]
    [DataRow("Севодня", new[] { "Сводня", "Сегодня" }, "Сегодня")]
    public void Spelling_confusions_lead_the_candidates(string typed, string[] candidates, string expected)
    {
        Assert.AreEqual(expected, SpellTextAnalyzer.SlipOrder(typed, candidates)[0]);
    }

    // ── merging engine and rules ──────────────────────────────────────────────

    [TestMethod]
    public void The_engine_defers_to_a_builtin_fix_on_the_same_word()
    {
        var builtIn = new TextIssue(4, 6, "рабoта", "работа", "Латиница", "…", IssueCategory.Orthography,
            IssueSeverity.Error, true, RuleId: "ru.spelling.homoglyph");
        var engine = new TextIssue(4, 6, "рабoта", null, "Возможно, опечатка", "…", IssueCategory.Orthography,
            IssueSeverity.Warning, false, RuleId: "WL-SPELL-123");

        var merged = new WriteLiteIssueMerger().Merge([builtIn], null, [engine]).Issues;

        Assert.HasCount(1, merged);
        Assert.AreEqual("работа", merged[0].Replacement);
    }

    [TestMethod]
    public void Different_kinds_on_one_fragment_both_stay()
    {
        var comma = new TextIssue(0, 10, "Привет друг", "Привет, друг", "Обращение", "…", IssueCategory.Punctuation,
            IssueSeverity.Error, true, RuleId: "ru.punctuation.vocative");
        var spelling = new TextIssue(7, 4, "друг", "другг", "?", "…", IssueCategory.Orthography,
            IssueSeverity.Warning, false, RuleId: "WL-SPELL-1");

        Assert.HasCount(2, new WriteLiteIssueMerger().Merge([comma], null, [spelling]).Issues);
    }
}
