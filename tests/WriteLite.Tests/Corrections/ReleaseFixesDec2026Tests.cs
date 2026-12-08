using WriteLite.Models;
using WriteLite.Services;
using WriteLite.Services.LanguageEngine;
using WriteLite.Services.Lexical;
using WriteLite.Services.Personal;
using WriteLite.Services.Rules;
using WriteLite.Services.Spelling;

namespace WriteLite.Tests.Corrections;

/// <summary>
/// The December 2026 release fixes: «В словарь» that did not stick, «Игнорировать» that switched
/// spelling off, Tab completions inside written text, explanations by rule, and the dictionary
/// history.
/// </summary>
[TestClass]
public sealed class ReleaseFixesDec2026Tests
{
    // ── «В словарь» reaches the fast lane ────────────────────────────────────────

    [TestMethod]
    public void A_word_added_to_the_dictionary_is_no_longer_reported_by_the_fast_lane()
    {
        var dictionary = UserDictionaryService.CreateEmpty();
        var ignore = new WriteLiteIgnoreService();
        var inner = new FixedAnalyzer(Typo("мега", "меха", 10), Typo("сно", "со", 20));
        var lane = new UserPreferenceFilteringAnalyzer(inner, dictionary, ignore);

        Assert.AreEqual(2, lane.Analyze("x").Count);

        dictionary.Add("мега");
        var after = lane.Analyze("x");
        Assert.AreEqual(1, after.Count);
        Assert.AreEqual("сно", after[0].Original);
    }

    [TestMethod]
    public void The_default_dictionary_is_one_instance_for_the_whole_process()
        => Assert.AreSame(UserDictionaryService.LoadDefault(), UserDictionaryService.LoadDefault());

    // ── «Игнорировать» hides one finding, not the whole spelling rule ───────────

    [TestMethod]
    public void Ignoring_a_typo_does_not_mute_other_typos_and_survives_edits()
    {
        var ignore = new WriteLiteIgnoreService();
        var first = Typo("мега", "меха", 10);
        ignore.IgnoreForSession(first);

        ignore.NotifyText("новый текст, всё сдвинулось");
        Assert.IsTrue(ignore.IsIgnored(first with { Start = 42 }), "same finding elsewhere in the text stays ignored");
        Assert.IsFalse(ignore.IsIgnored(Typo("сно", "со", 3)), "other typos are still reported");
        Assert.IsFalse(ignore.GetIgnoredRules().Contains("ru.spelling.typo"));
    }

    // ── Clicks go through the underline layer; the hook finds the word ───────────

    [TestMethod]
    public void A_click_on_an_underlined_word_is_found_from_screen_pixels() => WpfTestHost.Run(() =>
    {
        var window = new WriteLite.Views.InlineErrorOverlayWindow { Opacity = 0 };
        try
        {
            var issue = Typo("мега", "меха", 10);
            var field = new System.Windows.Rect(100, 100, 600, 300);
            var word = new System.Windows.Rect(240, 200, 60, 22);
            window.ShowIssues(field, [new InlineIssueGeometry(issue, [word])]);
            window.UpdateLayout();

            Assert.IsTrue(window.TryHitTestPhysical(new System.Windows.Point(270, 211), out var hit, out var anchor));
            Assert.AreSame(issue, hit);
            Assert.IsFalse(anchor.IsEmpty);
            Assert.IsFalse(window.TryHitTestPhysical(new System.Windows.Point(500, 350), out _, out _), "empty field area is not a word");
        }
        finally
        {
            window.Close();
        }
    });

    [TestMethod]
    public void Pen_menu_switches_say_what_they_will_do_and_report_the_new_state() => WpfTestHost.Run(() =>
    {
        WpfTestHost.EnsureThemeApplied();
        var bubble = new WriteLite.Views.BubbleWindow { Opacity = 0 };
        try
        {
            bool? cards = null, underlines = null;
            bubble.CorrectionCardsToggled += v => cards = v;
            bubble.UnderlinesToggled += v => underlines = v;
            bubble.ApplyHintSettings(showCards: true, showUnderlines: true);

            var hints = (System.Windows.Controls.MenuItem)bubble.FindName("HideHintsItem");
            var marks = (System.Windows.Controls.MenuItem)bubble.FindName("HideUnderlinesItem");
            Assert.AreEqual(WriteLite.Resources.Strings.Bubble_HideHints, hints.Header);

            hints.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            Assert.IsFalse(cards);
            Assert.AreEqual(WriteLite.Resources.Strings.Bubble_ShowHints, hints.Header);

            marks.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            Assert.IsFalse(underlines);
            Assert.AreEqual(WriteLite.Resources.Strings.Bubble_ShowUnderlines, marks.Header);

            marks.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            Assert.IsTrue(underlines, "a second click shows them again");
        }
        finally
        {
            bubble.Close();
        }
    });

    // ── Tab completion only where nothing is written yet ─────────────────────────

    [DataTestMethod]
    [DataRow("Привет как дел", 14, true)]
    [DataRow("Привет как дел   ", 14, true)]
    [DataRow("буквальном ссмысле предлагает", 13, false)]   // inside a word
    [DataRow("я пишу текст дальше", 7, false)]              // inside a sentence that goes on
    [DataRow("первая строка\nвторая", 13, true)]            // end of a line
    public void Prediction_is_offered_only_at_the_end_of_written_text(string text, int caret, bool expected)
        => Assert.AreEqual(expected, PredictionPlacement.IsAtEndOfWrittenText(text, caret));

    // ── Explanations by the rule of Russian ─────────────────────────────────────

    [DataTestMethod]
    [DataRow("малако", "молоко", "ru.lesson.unstressed-vowel")]
    [DataRow("дуп", "дуб", "ru.lesson.paired-consonant")]
    [DataRow("чуство", "чувство", "ru.lesson.unpronounced-consonant")]
    [DataRow("класный", "классный", "ru.lesson.double-consonant")]
    [DataRow("ссмысле", "смысле", "ru.lesson.double-consonant")]
    [DataRow("жызнь", "жизнь", "ru.lesson.zhi-shi")]
    [DataRow("щюка", "щука", "ru.lesson.zhi-shi")]
    [DataRow("речька", "речка", "ru.lesson.chk-chn")]
    [DataRow("пишеш", "пишешь", "ru.lesson.soft-sign-sibilant")]
    [DataRow("учиться", "учится", "ru.lesson.tsya-tsya")]
    [DataRow("обьявление", "объявление", "ru.lesson.separating-sign")]
    [DataRow("безполезный", "бесполезный", "ru.lesson.zs-prefix")]
    [DataRow("приодолеть", "преодолеть", "ru.lesson.pre-pri")]
    [DataRow("цыфра", "цифра", "ru.lesson.tsi-tsy")]
    [DataRow("жолтый", "жёлтый", "ru.lesson.yo-after-sibilant")]
    [DataRow("москва", "Москва", "ru.lesson.capital")]
    [DataRow("пивет", "привет", "ru.lesson.missed-letter")]
    [DataRow("сно", "со", "ru.lesson.extra-letter")]
    [DataRow("пирвет", "привет", "ru.lesson.swapped-letters")]
    [DataRow("пртвет", "привет", "ru.lesson.neighbour-key")]
    public void A_typo_is_explained_by_the_rule_it_breaks(string written, string correct, string lessonId)
    {
        var explained = ErrorLessons.ExplainWord(written, correct);
        Assert.IsNotNull(explained, $"{written} → {correct}");
        Assert.AreEqual(lessonId, explained.Lesson.Id, explained.Reason);
        Assert.IsFalse(explained.Reason.Contains("не найдено", StringComparison.Ordinal));
    }

    [TestMethod]
    public void The_card_explains_the_error_instead_of_the_dictionary_lookup()
    {
        var state = CorrectionCardState.ForIssue(Typo("малако", "молоко", 0));
        StringAssert.Contains(state.Explanation, "Безударн");
        Assert.AreEqual("ru.lesson.unstressed-vowel", state.Lesson?.Lesson.Id);
        Assert.IsNotNull(RuleReference.Default.Find("ru.lesson.unstressed-vowel"), "the reference has the lesson");
    }

    [TestMethod]
    public void A_missing_comma_before_a_subordinate_clause_is_explained_and_shown_in_its_words()
    {
        const string text = "проверьте структуру предложения когда пишете";
        var at = text.IndexOf(" когда", StringComparison.Ordinal);
        var issue = new TextIssue(at, 0, string.Empty, ",", "Пунктуация", "Расширенный анализ предлагает добавить знак препинания.",
            IssueCategory.Punctuation, IssueSeverity.Warning, RuleId: "WL-AI-DIFF-PUNCTUATIONINSERTION");

        var explained = ErrorLessons.Explain(issue, text);
        Assert.AreEqual("ru.lesson.comma-subordinate", explained?.Lesson.Id);

        var (original, replacement) = CorrectionCardText.DisplayPair(issue, text);
        Assert.AreEqual("предложения когда", original);
        Assert.AreEqual("предложения, когда", replacement);
    }

    [TestMethod]
    public void A_named_rule_keeps_its_own_explanation()
    {
        var issue = Typo("потому-что", "потому что", 0) with { RuleId = "ru.spelling.potomu-chto" };
        Assert.IsNull(ErrorLessons.Explain(issue, null));
    }

    // ── Synonyms never offer the word itself ────────────────────────────────────

    [TestMethod]
    public void Synonyms_inflected_into_the_word_itself_are_dropped_and_repeats_merged()
    {
        var ranked = new[]
        {
            new LexicalSuggestion("делима", "делима", LexicalPartOfSpeech.Adjective, null, 1.0, true),
            new LexicalSuggestion("делима", "делима", LexicalPartOfSpeech.Adjective, null, 0.9, true),
            new LexicalSuggestion("разделима", "разделима", LexicalPartOfSpeech.Adjective, null, 0.8, true),
            new LexicalSuggestion("разделима", "разделима", LexicalPartOfSpeech.Adjective, null, 0.7, true),
        };

        var result = OfflineLexicalKnowledgeService.DistinctFromWord(ranked, "делима", "делимый");
        CollectionAssert.AreEqual(new[] { "разделима" }, result.Select(s => s.Value).ToArray());
    }

    // ── «История словаря» ──────────────────────────────────────────────────────

    [TestMethod]
    public void Dictionary_history_lists_searches_newest_first_with_their_time()
    {
        var now = new DateTimeOffset(2026, 12, 8, 14, 5, 0, TimeSpan.FromHours(3));
        var history = DictionarySearchHistory.CreateEmpty(() => now);

        history.Record("привет", "Russian");
        now = now.AddMinutes(3);
        history.Record("делимый", "Russian");
        now = now.AddMinutes(3);
        history.Record("Привет", "Russian");

        var items = history.Snapshot();
        Assert.AreEqual(2, items.Count);
        Assert.AreEqual("Привет", items[0].Word);
        Assert.AreEqual(2, items[0].Count);
        Assert.AreEqual(now, items[0].LastSearched);
        Assert.AreEqual("Сегодня", DictionarySearchHistory.DayLabel(items[0].LastSearched, now));
        Assert.AreEqual("Вчера", DictionarySearchHistory.DayLabel(now.AddDays(-1), now));
    }

    // ── Personal mistakes ──────────────────────────────────────────────────────

    [TestMethod]
    public void Accepted_corrections_are_counted_under_their_rule()
    {
        var log = PersonalMistakeLog.CreateEmpty();
        log.Record(Typo("малако", "молоко", 0));
        log.Record(Typo("вада", "вода", 0));
        log.Record(Typo("сно", "со", 0));

        var top = log.Top();
        Assert.AreEqual("ru.lesson.unstressed-vowel", top[0].Lesson.Id);
        Assert.AreEqual(2, top[0].Count);
        Assert.AreEqual(2, log.CountOf("ru.lesson.unstressed-vowel"));
    }

    private static TextIssue Typo(string original, string replacement, int start) => new(
        start, original.Length, original, replacement,
        "Возможная орфографическая ошибка", "Слово не найдено в русском орфографическом словаре. Проверьте предложенный вариант.",
        IssueCategory.Orthography, IssueSeverity.Warning,
        CanApplyAutomatically: false, RuleId: "ru.spelling.typo");

    private sealed class FixedAnalyzer(params TextIssue[] issues) : ITextAnalyzer
    {
        public IReadOnlyList<TextIssue> Analyze(string text) => issues;
    }
}
