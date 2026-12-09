using WriteLite.Services.Ai;

namespace WriteLite.Tests.Ai;

/// <summary>
/// The meaning check on WriteAI rewrites, against answers the shipped 0.5B model actually gave
/// on chat messages in December 2026.
/// </summary>
[TestClass]
public sealed class RewriteJudgeTests
{
    private static bool Accepted(RewriteOperation operation, string original, string answer) =>
        RewriteJudge.Score(operation, original, answer, out _) is not null;

    [TestMethod]
    [DataRow(RewriteOperation.Formal,
        "слушай, а ты не знаешь, во сколько завтра собрание? я забыл",
        "Уважаемый читатель, я не могу предоставить точный дату собрания, так как не имею доступа к текущей информации.",
        DisplayName = "Answering the question instead of rewriting it")]
    [DataRow(RewriteOperation.ImproveStyle,
        "Привет! Скинь пожалуйста файлы которые мы вчера обсуждали, а то я их потерял и не могу найти нигде.",
        "Привет! Скинь пожалуйста файлы, которые мы обсуждали сегодня, так как я их потерял и не могу найти их нигде.",
        DisplayName = "вчера became сегодня")]
    [DataRow(RewriteOperation.Simplify,
        "Спасибо большое за помощь, без тебя я бы не справился!",
        "Благодарю за помощь, без меня не смогу справиться.",
        DisplayName = "без тебя became без меня")]
    [DataRow(RewriteOperation.Formal,
        "короче я завтра не смогу прийти потому что у меня дела, давай перенесем на пятницу если тебе норм",
        "Можем ли мы, сожалею, завтра не赶来, потому что у меня есть дела, давай перенесем на пятницу.",
        DisplayName = "A Chinese word mid-sentence")]
    [DataRow(RewriteOperation.Formal,
        "короче я завтра не смогу прийти потому что у меня дела, давай перенесем на пятницу если тебе норм",
        "Я не смогу прийти завтра из-за дел, давайте перенесём на пятницу, если вам не понравится.",
        DisplayName = "An invented negation")]
    [DataRow(RewriteOperation.Formal,
        "короче я завтра не смогу прийти потому что у меня дела, давай перенесем на пятницу если тебе норм",
        "Вот более официальный и профессиональный вариант: я не смогу прийти завтра, перенесём на пятницу?",
        DisplayName = "A lead-in label")]
    [DataRow(RewriteOperation.Shorten,
        "Ребята, напоминаю, что в среду в 15:00 у нас созвон с Анной по поводу релиза 2.1, не опаздывайте.",
        "Ребята, созвон с Анной у 15:00.",
        DisplayName = "The day and the version lost")]
    [DataRow(RewriteOperation.Shorten,
        "Мы провели встречу с клиентом и обсудили все вопросы, которые у нас были, и клиент согласился с большинством наших предложений, но попросил подумать над сроками.",
        "Мы обсудили вопросы, согласились с предложением, но не согласились на срок.",
        DisplayName = "Agreement turned into refusal")]
    [DataRow(RewriteOperation.Simplify,
        "Отправил тебе договор на почту, посмотри пожалуйста до четверга и напиши что думаешь",
        "Напиши, пожалуйста, что думаешь, после четверга.",
        DisplayName = "до became после, and the request to look was lost")]
    [DataRow(RewriteOperation.Shorten,
        "Привет! Скинь пожалуйста файлы которые мы вчера обсуждали, а то я их потерял и не могу найти нигде.",
        "Привет! Вчера обсудили файлы, не могу найти, нигде.",
        DisplayName = "The request itself was dropped")]
    [DataRow(RewriteOperation.Formal,
        "Привет! Скинь пожалуйста файлы которые мы вчера обсуждали, а то я их потерял и не могу найти нигде.",
        "Привет! Спасибо за поддержку! Пожалуйста, пришлите файлы, которые мы обсуждали вчера, так как я их потерял и не могу найти их даже на компьютере.",
        DisplayName = "An invented thank-you and an invented computer")]
    public void Answers_that_change_the_meaning_are_rejected(RewriteOperation operation, string original, string answer)
    {
        Assert.IsFalse(Accepted(operation, original, answer));
    }

    [TestMethod]
    [DataRow(RewriteOperation.Shorten,
        "короче я завтра не смогу прийти потому что у меня дела, давай перенесем на пятницу если тебе норм",
        "Я не смогу завтра, давай перенесем на пятницу.")]
    [DataRow(RewriteOperation.Formal,
        "Спасибо большое за помощь, без тебя я бы не справился!",
        "Благодарю за помощь! Без вас я не справился бы.")]
    [DataRow(RewriteOperation.ImproveStyle,
        "я думаю что это плохая идея, потому что у нас нет денег и времени на это",
        "Я думаю, что это плохая идея, потому что у нас нет денег и времени на это.")]
    [DataRow(RewriteOperation.Simplify,
        "Ребята, напоминаю, что в среду в 15:00 у нас созвон с Анной по поводу релиза 2.1, не опаздывайте.",
        "Ребята, в среду в 15:00 у нас созвон с Анной по релизу 2.1. Не опаздывайте.")]
    [DataRow(RewriteOperation.Shorten,
        "Наш проект сейчас находится в стадии активной разработки, и мы планируем выпустить первую версию в начале следующего года, если всё пойдёт по плану.",
        "Наш проект в разработке, первую версию выпустим в начале следующего года.")]
    public void Faithful_rewrites_are_accepted(RewriteOperation operation, string original, string answer)
    {
        Assert.IsTrue(Accepted(operation, original, answer));
    }

    [TestMethod]
    public void A_shortening_that_is_not_shorter_is_not_a_shortening()
    {
        const string original = "Отправил тебе договор на почту, посмотри до четверга.";
        Assert.IsFalse(Accepted(RewriteOperation.Shorten, original, original));
    }

    [TestMethod]
    public void Names_dates_and_numbers_are_the_words_that_must_survive()
    {
        var keys = RewriteJudge.KeyStems("Ребята, в среду в 15:00 созвон с Анной. Завтра обсудим.");

        CollectionAssert.IsSubsetOf(new[] { "среду", "15", "00", "анной", "завтр" }, keys.ToList());
        Assert.IsFalse(keys.Contains("ребят"), "A capital that opens the message is not a name.");
    }
}
