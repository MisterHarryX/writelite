using WriteLite.Services.Notes;

namespace WriteLite.Tests.Notes;

[TestClass]
public sealed class QuickCaptureParserTests
{
    // Wednesday, 9 December 2026, 14:30.
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 14, 30, 0, TimeSpan.FromHours(3));

    [TestMethod]
    public void A_plain_line_is_a_note_with_that_title()
    {
        var capture = QuickCaptureParser.Parse("мысль про обложки книг", Now);

        Assert.AreEqual(NoteKind.Note, capture.Kind);
        Assert.AreEqual("Мысль про обложки книг", capture.Title);
        Assert.IsNull(capture.Due);
    }

    [TestMethod]
    public void Tomorrow_at_a_time_with_a_tag_is_a_task()
    {
        var capture = QuickCaptureParser.Parse("позвонить маме завтра в 18 #семья", Now);

        Assert.AreEqual(NoteKind.Task, capture.Kind);
        Assert.AreEqual("Позвонить маме", capture.Title);
        Assert.AreEqual(new DateTimeOffset(2026, 12, 10, 18, 0, 0, Now.Offset), capture.Due);
        Assert.IsTrue(capture.HasTime);
        Assert.AreEqual("семья", capture.Category);
    }

    [TestMethod]
    public void A_weekday_means_the_next_one()
    {
        var capture = QuickCaptureParser.Parse("сдать отчёт в пятницу", Now);

        Assert.AreEqual(new DateTimeOffset(2026, 12, 11, 0, 0, 0, Now.Offset), capture.Due);
        Assert.AreEqual("Сдать отчёт", capture.Title);
        Assert.IsFalse(capture.HasTime);
    }

    [TestMethod]
    public void The_same_weekday_as_today_means_next_week()
    {
        var capture = QuickCaptureParser.Parse("планёрка в среду в 10:30", Now);

        Assert.AreEqual(new DateTimeOffset(2026, 12, 16, 10, 30, 0, Now.Offset), capture.Due);
    }

    [TestMethod]
    public void Spelled_and_numeric_dates_are_read()
    {
        Assert.AreEqual(new DateTimeOffset(2026, 12, 25, 0, 0, 0, Now.Offset), QuickCaptureParser.Parse("подарки 25 декабря", Now).Due);
        Assert.AreEqual(new DateTimeOffset(2027, 3, 12, 0, 0, 0, Now.Offset), QuickCaptureParser.Parse("12 марта визит", Now).Due);
        Assert.AreEqual(new DateTimeOffset(2027, 1, 5, 0, 0, 0, Now.Offset), QuickCaptureParser.Parse("продлить 05.01.2027", Now).Due);
    }

    [TestMethod]
    public void In_n_days_counts_from_today()
    {
        Assert.AreEqual(Now.Date.AddDays(3), QuickCaptureParser.Parse("ответить через 3 дня", Now).Due!.Value.Date);
        Assert.AreEqual(Now.Date.AddDays(7), QuickCaptureParser.Parse("проверить через неделю", Now).Due!.Value.Date);
    }

    [TestMethod]
    public void A_time_already_past_today_means_tomorrow()
    {
        var capture = QuickCaptureParser.Parse("выпить витамины в 9", Now);

        Assert.AreEqual(new DateTimeOffset(2026, 12, 10, 9, 0, 0, Now.Offset), capture.Due);
    }

    [TestMethod]
    public void A_colon_and_commas_make_a_checklist()
    {
        var capture = QuickCaptureParser.Parse("купить: молоко, хлеб, яйца", Now);

        Assert.AreEqual(NoteKind.Checklist, capture.Kind);
        Assert.AreEqual("Купить", capture.Title);
        CollectionAssert.AreEqual(new[] { "молоко", "хлеб", "яйца" }, capture.Items.ToArray());
    }

    [TestMethod]
    public void An_exclamation_pins_it()
    {
        var capture = QuickCaptureParser.Parse("!пароль от роутера на обороте", Now);

        Assert.IsTrue(capture.Pinned);
        Assert.AreEqual("Пароль от роутера на обороте", capture.Title);
    }

    [TestMethod]
    public void Words_that_only_contain_a_date_word_are_left_alone()
    {
        var capture = QuickCaptureParser.Parse("рецепт завтрака", Now);

        Assert.IsNull(capture.Due);
        Assert.AreEqual("Рецепт завтрака", capture.Title);
    }
}
