using WriteLite.Models;

namespace WriteLite.Services.Rules;

/// <summary>A school rule an error can be explained by, as the reference presents it.</summary>
public sealed record ErrorLesson(
    string Id,
    string Section,
    string Title,
    string Summary,
    string Explanation,
    IReadOnlyList<(string Bad, string Good)> Examples)
{
    /// <summary>The lesson as a reference entry, so the card and the reference page share it.</summary>
    public RuleReferenceEntry ToEntry() => new(
        Id,
        Section,
        Title,
        Summary,
        Explanation,
        Examples.Count > 0 ? Examples[0].Bad : null,
        Examples.Count > 0 ? Examples[0].Good : null,
        Examples,
        "Правила русской орфографии и пунктуации (под ред. В. В. Лопатина); школьный курс русского языка.");
}

/// <summary>One finding explained: which lesson, and what exactly went wrong in this word.</summary>
/// <param name="Lesson">The rule behind the error.</param>
/// <param name="Written">What the user wrote (or the words around a missing mark).</param>
/// <param name="Correct">How it is written correctly.</param>
/// <param name="Reason">One short sentence about this error — what the card shows.</param>
public sealed record ErrorCase(ErrorLesson Lesson, string Written, string Correct, string Reason);

/// <summary>
/// «Разбор ошибок»: explains a finding by the rule of Russian it breaks, not by the fact that a
/// dictionary lookup failed.
/// </summary>
/// <remarks>
/// <para>The spelling checker knows only that «малако» is not a word and «молоко» is the nearest
/// one; the card used to say exactly that — «Слово не найдено в русском словаре» — with an
/// example about «пивет» whatever the word was. A learner needs the reason: an unstressed
/// vowel, a voiced consonant at the end of a word, a missing «ь» after a sibilant. The reason is
/// in the difference between the two words, and this class reads it from there.</para>
///
/// <para>Only generic findings are explained here — typos, layout slips, and the model's
/// punctuation. A finding from a named rule of the rule pack already carries that rule's own
/// explanation and reference entry, which are more specific than anything a diff can infer.</para>
/// </remarks>
public static class ErrorLessons
{
    public const string SectionTitle = "Разбор ошибок";

    private const string Vowels = "аеёиоуыэюя";
    private const string Sibilants = "жшчщ";

    private static readonly (char Voiced, char Voiceless)[] ConsonantPairs =
        [('б', 'п'), ('в', 'ф'), ('г', 'к'), ('д', 'т'), ('ж', 'ш'), ('з', 'с')];

    private static readonly string[] ZsPrefixes = ["без", "бес", "раз", "рас", "роз", "рос", "из", "ис", "воз", "вос", "вз", "вс", "низ", "нис", "через", "черес", "чрез", "чрес"];

    // ЙЦУКЕН rows, for «соседняя клавиша».
    private static readonly string[] KeyboardRows = ["йцукенгшщзхъ", "фывапролджэ", "ячсмитьбю"];

    private static readonly HashSet<string> Subordinators = new(StringComparer.OrdinalIgnoreCase)
    {
        "что", "чтобы", "когда", "если", "потому", "поскольку", "так", "хотя", "пока", "будто", "словно",
        "который", "которая", "которое", "которые", "которого", "которой", "которых", "которому", "которым",
        "которую", "котором", "которыми", "где", "куда", "откуда", "зачем", "почему", "отчего", "чей", "чья",
        "чьё", "чьи", "сколько", "насколько", "ибо", "раз", "дабы", "едва", "лишь", "прежде", "после", "ли",
    };

    private static readonly HashSet<string> Adversatives = new(StringComparer.OrdinalIgnoreCase)
    {
        "а", "но", "однако", "зато", "тогда как", "же",
    };

    private static readonly HashSet<string> Introductory = new(StringComparer.OrdinalIgnoreCase)
    {
        "конечно", "например", "кажется", "наверное", "наверно", "во-первых", "во-вторых", "в-третьих",
        "по-моему", "по-твоему", "кстати", "впрочем", "видимо", "возможно", "безусловно", "очевидно",
        "пожалуй", "разумеется", "итак", "следовательно", "значит", "вероятно", "несомненно", "правда",
        "оказывается", "к сожалению", "к счастью", "словом", "короче", "в общем", "по-видимому",
    };

    // ── The lessons ─────────────────────────────────────────────────────────────────

    public static readonly ErrorLesson UnstressedVowel = new(
        "ru.lesson.unstressed-vowel", SectionTitle,
        "Безударная гласная в корне",
        "Проверяйте безударную гласную ударением.",
        "Без ударения гласные звучат неясно: «о» и «а», «е» и «и», «я» и «и» на слух почти не различаются. " +
        "Чтобы выбрать букву, измените слово или подберите однокоренное так, чтобы сомнительная гласная " +
        "оказалась под ударением: вода́ — во́ды, лесно́й — ле́с, тяну́ть — тя́га. Если проверочного слова нет " +
        "(собака, корова, карандаш), написание запоминают — это словарные слова.",
        [("малако", "молоко"), ("вада", "вода"), ("лисной", "лесной"), ("пириход", "переход")]);

    public static readonly ErrorLesson PairedConsonant = new(
        "ru.lesson.paired-consonant", SectionTitle,
        "Парные согласные",
        "Проверяйте согласную формой, где после неё стоит гласная.",
        "Звонкие и глухие согласные образуют пары: б—п, в—ф, г—к, д—т, ж—ш, з—с. В конце слова и перед " +
        "другой согласной звонкий звучит как глухой (дуб звучит [дуп]), а глухой перед звонким — как звонкий " +
        "(просьба — [прозьба]). Проверяйте так, чтобы после согласной оказалась гласная или «н»: " +
        "дуб — дубы, ложка — ложечка, гриб — грибы, просьба — просить.",
        [("дуп", "дуб"), ("лошка", "ложка"), ("грип", "гриб"), ("скаска", "сказка")]);

    public static readonly ErrorLesson UnpronouncedConsonant = new(
        "ru.lesson.unpronounced-consonant", SectionTitle,
        "Непроизносимые согласные",
        "Согласную, которая не слышна, проверяют однокоренным словом.",
        "В сочетаниях -стн-, -здн-, -вств-, -лнц-, -рдц- одна согласная не произносится, но пишется. " +
        "Проверьте словом, где она слышна: честный — честь, праздник — праздновать, сердце — сердечный, " +
        "солнце — солнышко. Обратная ошибка — лишняя буква там, где её нет и в проверочном слове: " +
        "опасный — опасен, вкусный — вкус.",
        [("чуство", "чувство"), ("лесница", "лестница"), ("сонце", "солнце"), ("опастный", "опасный")]);

    public static readonly ErrorLesson DoubleConsonant = new(
        "ru.lesson.double-consonant", SectionTitle,
        "Удвоенные согласные",
        "Двойная согласная пишется на стыке морфем и в словарных словах.",
        "Удвоенная согласная появляется, когда одна буква заканчивает приставку или корень, а другая " +
        "начинает следующую часть слова: рас-сказ, под-держка, клас-сный (класс + н). Внутри корня двойные " +
        "буквы пишутся в словарных словах: коллектив, аллея, программа — их запоминают. Лишняя удвоенная " +
        "буква — частая опечатка быстрого набора: «ссмысле» вместо «смысле».",
        [("класный", "классный"), ("расказ", "рассказ"), ("ссмысле", "смысле"), ("колектив", "коллектив")]);

    public static readonly ErrorLesson ZhiShi = new(
        "ru.lesson.zhi-shi", SectionTitle,
        "Жи-ши, ча-ща, чу-щу",
        "После ж, ш пишется «и»; после ч, щ — «а» и «у».",
        "После шипящих не пишутся «ы», «я», «ю»: жи, ши — с буквой «и»; ча, ща — с буквой «а»; " +
        "чу, щу — с буквой «у». Исключения — заимствования: жюри, брошюра, парашют.",
        [("жызнь", "жизнь"), ("шына", "шина"), ("чяща", "чаща"), ("щюка", "щука")]);

    public static readonly ErrorLesson ChkChn = new(
        "ru.lesson.chk-chn", SectionTitle,
        "Сочетания чк, чн, нч, нщ, рщ",
        "В сочетаниях чк, чн, нч, нщ, рщ мягкий знак не пишется.",
        "Звук [ч] всегда мягкий, поэтому мягкость показывать не нужно: речка, ночной, птенчик, " +
        "каменщик, сварщик — без «ь».",
        [("речька", "речка"), ("ночьной", "ночной"), ("птеньчик", "птенчик")]);

    public static readonly ErrorLesson SoftSignAfterSibilant = new(
        "ru.lesson.soft-sign-sibilant", SectionTitle,
        "Мягкий знак после шипящих",
        "«Ь» после шипящих пишется в глаголах и в существительных женского рода.",
        "На конце слова после ж, ш, ч, щ мягкий знак пишется: в глаголах (пишешь, беречь, режь), " +
        "в существительных женского рода третьего склонения (ночь, мышь, рожь), в наречиях (сплошь, " +
        "настежь; исключения — уж, замуж, невтерпёж). Не пишется в существительных мужского рода " +
        "(врач, нож) и в кратких прилагательных (хорош, свеж).",
        [("пишеш", "пишешь"), ("ноч", "ночь"), ("врачь", "врач"), ("хорошь", "хорош")]);

    public static readonly ErrorLesson TsyaTsya = new(
        "ru.lesson.tsya-tsya", SectionTitle,
        "-тся и -ться в глаголах",
        "Задайте вопрос: «что делать?» — «-ться», «что делает?» — «-тся».",
        "Если глагол отвечает на вопрос с мягким знаком (что делать? что сделать?) — это неопределённая " +
        "форма, пишется «-ться»: хочу научиться (что сделать?). Если вопрос без мягкого знака " +
        "(что делает? что сделает?) — пишется «-тся»: он учится (что делает?).",
        [("он учиться", "он учится"), ("надо научится", "надо научиться"), ("становиться темно", "становится темно")]);

    public static readonly ErrorLesson SeparatingSign = new(
        "ru.lesson.separating-sign", SectionTitle,
        "Разделительные ъ и ь",
        "«Ъ» — после приставки на согласную, «ь» — внутри корня и в окончании.",
        "Перед е, ё, ю, я разделительный твёрдый знак пишется после приставок на согласную и в сложных " +
        "словах (объявление, подъезд, двухъярусный). В остальных случаях — внутри корня, перед " +
        "окончанием, в заимствованиях — пишется мягкий знак (вьюга, семья, бульон).",
        [("обьявление", "объявление"), ("подьезд", "подъезд"), ("въюга", "вьюга")]);

    public static readonly ErrorLesson ZsPrefix = new(
        "ru.lesson.zs-prefix", SectionTitle,
        "Приставки на з/с",
        "Перед глухой согласной — «с», перед звонкой и гласной — «з».",
        "Приставки без-/бес-, раз-/рас-, из-/ис-, воз-/вос-, низ-/нис-, через-/черес- пишутся по звучанию: " +
        "перед глухой согласной (к, п, с, т, ф, х, ц, ч, ш, щ) — «с»: бесполезный, рассказ; перед звонкой " +
        "согласной и гласной — «з»: безвредный, разбить, изобразить.",
        [("безполезный", "бесполезный"), ("розсказ", "рассказ"), ("изпортить", "испортить")]);

    public static readonly ErrorLesson PrePri = new(
        "ru.lesson.pre-pri", SectionTitle,
        "Приставки пре- и при-",
        "«При-» — приближение, присоединение, неполнота; «пре-» — «очень» или «пере-».",
        "При- пишется в значении приближения (прийти), присоединения (пришить), близости (пригород), " +
        "неполного действия (приоткрыть). Пре- — в значении «очень» (прекрасный) и «пере-» " +
        "(преодолеть = переодолеть, прервать). Значение многих слов надо проверять по словарю: " +
        "президент, привилегия.",
        [("приодолеть", "преодолеть"), ("прекрепить", "прикрепить"), ("пребежать", "прибежать")]);

    public static readonly ErrorLesson TsiTsy = new(
        "ru.lesson.tsi-tsy", SectionTitle,
        "Ы и И после Ц",
        "В корне после «ц» пишется «и», в окончании и суффиксе -ын — «ы».",
        "В корне слова и в словах на -ция после «ц» пишется «и»: цифра, цирк, станция. В окончаниях и в " +
        "суффиксе -ын — «ы»: огурцы, лисицын. Исключения запоминают: цыган, на цыпочках, цыплёнок, цыц.",
        [("цыфра", "цифра"), ("огурци", "огурцы"), ("станцыя", "станция")]);

    public static readonly ErrorLesson YoAfterSibilant = new(
        "ru.lesson.yo-after-sibilant", SectionTitle,
        "О и Ё после шипящих",
        "Под ударением в корне — «ё», если есть проверка с «е»; иначе «о».",
        "В корне после ж, ч, ш, щ под ударением пишется «ё», если в однокоренном слове пишется «е»: " +
        "шёпот — шептать, жёлтый — желтеть, чёрный — чернеть. Если такой проверки нет — пишется «о»: " +
        "шорох, обжора. В окончаниях и суффиксах под ударением — «о»: плечо, ножом.",
        [("шол", "шёл"), ("жолтый", "жёлтый"), ("чорный", "чёрный")]);

    public static readonly ErrorLesson Capital = new(
        "ru.lesson.capital", SectionTitle,
        "Прописная буква",
        "С большой буквы пишутся начало предложения и имена собственные.",
        "Прописная буква нужна в начале предложения и в собственных именах: именах и фамилиях людей, " +
        "кличках, географических названиях (Москва, Волга), названиях организаций (первое слово). " +
        "Нарицательные слова в середине предложения пишутся со строчной.",
        [("москва", "Москва"), ("я живу в казани", "Я живу в Казани")]);

    public static readonly ErrorLesson Layout = new(
        "ru.lesson.keyboard-layout", SectionTitle,
        "Не та раскладка",
        "Текст набран при включённой не той раскладке клавиатуры.",
        "Если слово выглядит как набор латинских букв, а должно быть русским (или наоборот), скорее всего " +
        "была включена другая раскладка. Это не орфографическая ошибка: достаточно переключить язык " +
        "ввода и набрать слово заново или применить исправление.",
        [("ghbdtn", "привет"), ("пшерги", "github")]);

    public static readonly ErrorLesson MissedLetter = new(
        "ru.lesson.missed-letter", SectionTitle,
        "Пропущенная буква",
        "Буква пропущена — обычно при быстром наборе.",
        "Пропуск буквы чаще всего — опечатка. Если же буква не слышна при произношении (чувство, " +
        "лестница), проверьте её однокоренным словом — это правило непроизносимых согласных.",
        [("пивет", "привет"), ("сегоня", "сегодня")]);

    public static readonly ErrorLesson ExtraLetter = new(
        "ru.lesson.extra-letter", SectionTitle,
        "Лишняя буква",
        "В слове лишняя буква — обычно опечатка.",
        "Лишняя буква появляется при быстром наборе, когда палец задевает соседнюю клавишу или нажимает " +
        "одну дважды. Сравните слово с правильным написанием буква за буквой.",
        [("сно", "со"), ("превет", "привет")]);

    public static readonly ErrorLesson SwappedLetters = new(
        "ru.lesson.swapped-letters", SectionTitle,
        "Переставленные буквы",
        "Две соседние буквы набраны в обратном порядке.",
        "Перестановка соседних букв — типичная опечатка быстрого набора, а не незнание правила. " +
        "Помогает перечитывание текста перед отправкой.",
        [("пирвет", "привет"), ("тольоко", "только")]);

    public static readonly ErrorLesson NeighbourKey = new(
        "ru.lesson.neighbour-key", SectionTitle,
        "Соседняя клавиша",
        "Нажата соседняя клавиша клавиатуры.",
        "Если вместо нужной буквы стоит буква с соседней клавиши (в — а, о — л, н — г), это опечатка " +
        "набора. Правило здесь ни при чём, но такие ошибки легко пропустить при перечитывании.",
        [("пртвет", "привет"), ("спасибл", "спасибо")]);

    public static readonly ErrorLesson WrongLetter = new(
        "ru.lesson.wrong-letter", SectionTitle,
        "Неверная буква",
        "Одна буква в слове не та.",
        "Сравните слово со словарным написанием. Если сомнение в гласной — проверьте её ударением; " +
        "если в согласной — подберите форму, где после неё стоит гласная.",
        [("мега", "меха")]);

    public static readonly ErrorLesson Misspelled = new(
        "ru.lesson.misspelled", SectionTitle,
        "Слово написано с ошибками",
        "Несколько букв отличаются от словарного написания.",
        "Когда отличий несколько, слово стоит проверить целиком по словарю — откройте его во вкладке " +
        "«Словарь». Если это сленг, имя или термин, которых нет в словаре, добавьте слово в «Мой словарь», " +
        "и WriteLite перестанет его отмечать.",
        [("извените", "извините"), ("щас", "сейчас")]);

    public static readonly ErrorLesson CommaSubordinate = new(
        "ru.lesson.comma-subordinate", SectionTitle,
        "Запятая перед придаточной частью",
        "Придаточная часть отделяется запятой: «…, что», «…, когда», «…, который».",
        "Сложноподчинённое предложение состоит из главной и придаточной частей. Придаточная " +
        "присоединяется союзом или союзным словом — что, чтобы, когда, если, потому что, который, где, " +
        "куда, почему — и отделяется от главной запятой. Если придаточная стоит в середине, она " +
        "выделяется запятыми с двух сторон.",
        [("Я знаю что ты прав.", "Я знаю, что ты прав."), ("Позвони когда приедешь.", "Позвони, когда приедешь."),
         ("Дом который построил Джек.", "Дом, который построил Джек.")]);

    public static readonly ErrorLesson CommaAdversative = new(
        "ru.lesson.comma-adversative", SectionTitle,
        "Запятая перед «а», «но», «однако»",
        "Перед противительными союзами запятая ставится всегда.",
        "Союзы а, но, однако, зато, да (в значении «но») противопоставляют части предложения или " +
        "однородные члены, и перед ними ставится запятая: Не я, а он. Хотел, но не успел.",
        [("Хотел но не успел.", "Хотел, но не успел."), ("Не я а он.", "Не я, а он.")]);

    public static readonly ErrorLesson CommaIntroductory = new(
        "ru.lesson.comma-introductory", SectionTitle,
        "Вводные слова",
        "Вводные слова выделяются запятыми.",
        "Слова конечно, например, кажется, наверное, во-первых, по-моему, к сожалению выражают " +
        "отношение говорящего и не являются членами предложения. Их выделяют запятыми с двух сторон " +
        "(в начале предложения — одной запятой после).",
        [("Он конечно прав.", "Он, конечно, прав."), ("Например так.", "Например, так.")]);

    public static readonly ErrorLesson CommaGeneric = new(
        "ru.lesson.comma-boundary", SectionTitle,
        "Запятая на границе частей предложения",
        "Части сложного предложения и обособленные обороты отделяются запятой.",
        "Запятая ставится между частями сложного предложения (у каждой своя грамматическая основа), " +
        "перед и после деепричастного и причастного оборота после определяемого слова, при обращении и " +
        "между однородными членами без союза. Найдите в предложении подлежащее и сказуемое: если пар " +
        "больше одной, части нужно разделить.",
        [("Солнце село и стало темно.", "Солнце село, и стало темно."), ("Мама ты где?", "Мама, ты где?")]);

    public static readonly ErrorLesson EndMark = new(
        "ru.lesson.end-mark", SectionTitle,
        "Знак в конце предложения",
        "Законченное предложение завершается точкой, вопросительным или восклицательным знаком.",
        "Конец предложения отмечается точкой, а вопрос и восклицание — своими знаками. В коротких " +
        "сообщениях мессенджеров точку часто опускают, но в письме и документе она нужна.",
        [("Я приду завтра", "Я приду завтра.")]);

    public static IReadOnlyList<ErrorLesson> All { get; } =
    [
        UnstressedVowel, PairedConsonant, UnpronouncedConsonant, DoubleConsonant, ZhiShi, ChkChn,
        SoftSignAfterSibilant, TsyaTsya, SeparatingSign, ZsPrefix, PrePri, TsiTsy, YoAfterSibilant, Capital,
        CommaSubordinate, CommaAdversative, CommaIntroductory, CommaGeneric, EndMark,
        MissedLetter, ExtraLetter, SwappedLetters, NeighbourKey, WrongLetter, Misspelled, Layout,
    ];

    /// <summary>The lessons as a reference section, first on the reference page.</summary>
    public static RuleReferenceSection ReferenceSection { get; } =
        new(SectionTitle, All.Select(l => l.ToEntry()).ToArray());

    public static ErrorLesson? Find(string? id)
        => id is null ? null : All.FirstOrDefault(l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>True for findings this class explains — generic ones without a rule of their own.</summary>
    public static bool IsGeneric(TextIssue issue)
        => issue.RuleId is "ru.spelling.typo" or "ru.spelling.keyboard-layout" or "ru.spelling.real-word"
               or "ru.punctuation.model-comma" or "ru.punctuation.subordinate-clause-end"
           || issue.RuleId.StartsWith("WL-AI-DIFF-", StringComparison.Ordinal);

    /// <summary>The finding explained, or null when there is nothing better to say than it does.</summary>
    /// <param name="issue">The finding.</param>
    /// <param name="text">The text it was found in; needed for punctuation, optional for words.</param>
    public static ErrorCase? Explain(TextIssue issue, string? text)
    {
        if (!IsGeneric(issue)) return null;

        try
        {
            if (issue.RuleId == "ru.spelling.keyboard-layout" && !string.IsNullOrEmpty(issue.Replacement))
            {
                return new ErrorCase(Layout, issue.Original, issue.Replacement,
                    "Слово набрано в другой раскладке клавиатуры.");
            }

            if (issue.Category == IssueCategory.Orthography && !string.IsNullOrEmpty(issue.Replacement))
            {
                return ExplainWord(issue.Original, issue.Replacement);
            }

            if (issue.Category == IssueCategory.Punctuation)
            {
                return ExplainPunctuation(issue, text);
            }
        }
        catch (Exception)
        {
            // An explanation is never worth a failed card.
        }

        return null;
    }

    // ── Words ──────────────────────────────────────────────────────────────────────

    /// <summary>The lesson behind a one-word correction <paramref name="written"/> → <paramref name="correct"/>.</summary>
    public static ErrorCase? ExplainWord(string written, string correct)
    {
        written = written.Trim();
        correct = correct.Trim();
        if (written.Length == 0 || correct.Length == 0 || written.Contains(' ') || correct.Contains(' ')) return null;

        if (string.Equals(written, correct, StringComparison.Ordinal)) return null;
        if (string.Equals(written, correct, StringComparison.OrdinalIgnoreCase))
        {
            return char.IsUpper(correct[0]) && !char.IsUpper(written[0])
                ? Case(Capital, written, correct, "Это имя собственное — оно пишется с большой буквы.")
                : null;
        }

        var w = written.ToLowerInvariant();
        var c = correct.ToLowerInvariant();
        if (w.Replace('ё', 'е') == c.Replace('ё', 'е')) return null;

        // -тся / -ться is decided on the whole ending, before the letter-level diff.
        if (w.EndsWith("ться") && c.EndsWith("тся") && w[..^4] == c[..^3])
        {
            return Case(TsyaTsya, written, correct, "Глагол отвечает на вопрос «что делает?» — пишется «-тся», без «ь».");
        }

        if (w.EndsWith("тся") && c.EndsWith("ться") && w[..^3] == c[..^4])
        {
            return Case(TsyaTsya, written, correct, "Глагол отвечает на вопрос «что делать?» — пишется «-ться», с «ь».");
        }

        var prefix = 0;
        while (prefix < w.Length && prefix < c.Length && w[prefix] == c[prefix]) prefix++;
        var suffix = 0;
        while (suffix < w.Length - prefix && suffix < c.Length - prefix && w[^(suffix + 1)] == c[^(suffix + 1)]) suffix++;

        var gotten = w.Substring(prefix, w.Length - prefix - suffix);
        var wanted = c.Substring(prefix, c.Length - prefix - suffix);
        var before = prefix > 0 ? c[prefix - 1] : '\0';
        var after = prefix + wanted.Length < c.Length ? c[prefix + wanted.Length] : '\0';

        // One letter replaced by another.
        if (gotten.Length == 1 && wanted.Length == 1)
        {
            return ExplainSubstitution(written, correct, gotten[0], wanted[0], before, after, prefix, c);
        }

        // A letter missing from what was written.
        if (gotten.Length == 0 && wanted.Length == 1)
        {
            var letter = wanted[0];
            if (letter == 'ь')
            {
                if (after == '\0' && Sibilants.Contains(before))
                {
                    return Case(SoftSignAfterSibilant, written, correct,
                        $"После «{before}» на конце этого слова пишется «ь».");
                }

                if (Vowels.Contains(after))
                {
                    return Case(SeparatingSign, written, correct, "Перед гласной здесь нужен разделительный «ь».");
                }
            }

            if (letter == 'ъ')
            {
                return Case(SeparatingSign, written, correct, "После приставки на согласную перед «е, ё, ю, я» пишется «ъ».");
            }

            if (letter == before || letter == after)
            {
                return Case(DoubleConsonant, written, correct, $"Здесь пишется удвоенная «{letter}{letter}».");
            }

            if (IsUnpronounced(c, prefix))
            {
                return Case(UnpronouncedConsonant, written, correct,
                    $"Согласная «{letter}» не слышна, но пишется — проверьте однокоренным словом.");
            }

            return Case(MissedLetter, written, correct, $"Пропущена буква «{letter}».");
        }

        // A letter too many.
        if (gotten.Length == 1 && wanted.Length == 0)
        {
            var letter = gotten[0];
            var wb = prefix > 0 ? w[prefix - 1] : '\0';
            var wa = prefix + 1 < w.Length ? w[prefix + 1] : '\0';
            if (letter == 'ь' && $"{wb}{wa}" is "чк" or "чн" or "нч" or "нщ" or "рщ")
            {
                return Case(ChkChn, written, correct, $"В сочетании «{wb}{wa}» мягкий знак не пишется.");
            }

            if (letter == 'ь' && wa == '\0' && Sibilants.Contains(wb))
            {
                return Case(SoftSignAfterSibilant, written, correct,
                    $"После «{wb}» на конце этого слова «ь» не пишется (мужской род или краткое прилагательное).");
            }

            if (letter == wb || letter == wa)
            {
                return Case(DoubleConsonant, written, correct, $"Лишняя удвоенная буква: здесь одна «{letter}».");
            }

            if (!Vowels.Contains(letter) && wb is 'с' or 'з' && wa is 'н' or 'л')
            {
                return Case(UnpronouncedConsonant, written, correct,
                    $"Лишняя «{letter}»: в проверочном слове её тоже нет.");
            }

            return Case(ExtraLetter, written, correct, $"Лишняя буква «{letter}».");
        }

        // Two neighbours swapped.
        if (gotten.Length == 2 && wanted.Length == 2 && gotten[0] == wanted[1] && gotten[1] == wanted[0])
        {
            return Case(SwappedLetters, written, correct, $"Переставлены буквы: «{gotten}» вместо «{wanted}».");
        }

        // A soft sign written where the hard one belongs, with something else around it.
        if (gotten.Contains('ь') && wanted.Contains('ъ'))
        {
            return Case(SeparatingSign, written, correct, "После приставки на согласную пишется «ъ», а не «ь».");
        }

        // Several vowels replaced, nothing else: «малако» → «молоко».
        if (gotten.Length == wanted.Length && gotten.Length > 1)
        {
            var differing = Enumerable.Range(0, gotten.Length).Where(i => gotten[i] != wanted[i]).ToArray();
            if (differing.All(i => Vowels.Contains(gotten[i]) && Vowels.Contains(wanted[i])))
            {
                var letters = string.Join(", ", differing.Select(i => $"«{wanted[i]}»").Distinct());
                return Case(UnstressedVowel, written, correct,
                    $"Безударные гласные: нужно {letters}. Проверьте ударением однокоренных слов.");
            }
        }

        return Case(Misspelled, written, correct, $"Правильно — «{correct}». Сравните написание буква за буквой.");
    }

    private static ErrorCase ExplainSubstitution(
        string written, string correct, char got, char want, char before, char after, int at, string c)
    {
        // Sibilant rules first: they are rules, the general vowel lesson is only a method.
        if (before is 'ж' or 'ш' && got == 'ы' && want == 'и')
            return Case(ZhiShi, written, correct, $"«{before}и» пишется с буквой «и».");
        if (before is 'ч' or 'щ' && got == 'я' && want == 'а')
            return Case(ZhiShi, written, correct, $"«{before}а» пишется с буквой «а».");
        if (before is 'ч' or 'щ' && got == 'ю' && want == 'у')
            return Case(ZhiShi, written, correct, $"«{before}у» пишется с буквой «у».");
        if (before == 'ц' && got is 'ы' or 'и' && want is 'ы' or 'и')
            return Case(TsiTsy, written, correct, want == 'и'
                ? "В корне после «ц» пишется «и»."
                : "В окончании после «ц» пишется «ы».");
        if (Sibilants.Contains(before) && got is 'о' or 'ё' or 'е' && want is 'о' or 'ё')
            return Case(YoAfterSibilant, written, correct, want == 'ё'
                ? $"После «{before}» под ударением здесь пишется «ё» (есть проверка с «е»)."
                : $"После «{before}» здесь пишется «о».");

        if (got is 'ь' or 'ъ' && want is 'ь' or 'ъ')
            return Case(SeparatingSign, written, correct, want == 'ъ'
                ? "После приставки на согласную перед «е, ё, ю, я» пишется «ъ»."
                : "Внутри корня и перед окончанием пишется разделительный «ь».");

        // пре-/при-
        if (at == 2 && c.StartsWith("пр") && got is 'е' or 'и' && want is 'е' or 'и')
            return Case(PrePri, written, correct, want == 'е'
                ? "Здесь приставка «пре-» (значение «очень» или «пере-»)."
                : "Здесь приставка «при-» (приближение, присоединение, неполнота).");

        if (IsPair(got, want))
        {
            var zs = got is 'з' or 'с' && want is 'з' or 'с'
                     && ZsPrefixes.Any(p => c.StartsWith(p) && p.Length == at + 1);
            if (zs)
                return Case(ZsPrefix, written, correct, want == 'с'
                    ? "Перед глухой согласной приставка пишется через «с»."
                    : "Перед звонкой согласной или гласной приставка пишется через «з».");

            return Case(PairedConsonant, written, correct,
                $"Парная согласная: «{got}» вместо «{want}». Проверьте формой, где после неё гласная.");
        }

        if (Vowels.Contains(got) && Vowels.Contains(want))
        {
            return Case(UnstressedVowel, written, correct,
                $"Безударная гласная: нужна «{want}», а не «{got}». Проверьте ударением.");
        }

        if (AreNeighbourKeys(got, want))
        {
            return Case(NeighbourKey, written, correct, $"Опечатка: «{got}» и «{want}» — соседние клавиши.");
        }

        return Case(WrongLetter, written, correct, $"Неверная буква: «{got}» вместо «{want}».");
    }

    private static bool IsPair(char a, char b)
        => ConsonantPairs.Any(p => (p.Voiced == a && p.Voiceless == b) || (p.Voiced == b && p.Voiceless == a));

    /// <summary>True when the letter missing at <paramref name="at"/> sits in a silent cluster.</summary>
    private static bool IsUnpronounced(string correct, int at)
    {
        foreach (var cluster in SilentClusters)
        {
            for (var start = Math.Max(0, at - cluster.Length + 1); start <= at && start + cluster.Length <= correct.Length; start++)
            {
                if (string.CompareOrdinal(correct, start, cluster, 0, cluster.Length) == 0) return true;
            }
        }

        return false;
    }

    private static readonly string[] SilentClusters = ["стн", "стл", "здн", "вств", "лнц", "рдц", "нтск", "ндск"];

    private static bool AreNeighbourKeys(char a, char b)
    {
        for (var row = 0; row < KeyboardRows.Length; row++)
        {
            var ia = KeyboardRows[row].IndexOf(a);
            if (ia < 0) continue;
            for (var other = Math.Max(0, row - 1); other <= Math.Min(KeyboardRows.Length - 1, row + 1); other++)
            {
                var ib = KeyboardRows[other].IndexOf(b);
                if (ib >= 0 && Math.Abs(ia - ib) <= (other == row ? 1 : 1)) return true;
            }
        }

        return false;
    }

    // ── Punctuation ────────────────────────────────────────────────────────────────

    private static ErrorCase? ExplainPunctuation(TextIssue issue, string? text)
    {
        var mark = issue.Length == 0 ? issue.Replacement ?? string.Empty : string.Empty;
        var advisory = string.IsNullOrEmpty(issue.Replacement) && issue.Original.Trim().Length > 0;

        if (mark is "." or "!" or "?")
        {
            return new ErrorCase(EndMark, issue.Original, mark,
                "Законченное предложение завершается знаком препинания.");
        }

        if (mark != "," && !advisory) return null;

        var next = advisory ? FirstWord(issue.Original) : NextWords(text, issue.Start);
        var (written, correct) = text is null
            ? (issue.Original, issue.Replacement ?? string.Empty)
            : CorrectionCardText.DisplayPair(issue, text);

        if (next is { } n)
        {
            if (Subordinators.Contains(n.First) || n.Pair is "потому что" or "так как" or "для того" or "в то время")
            {
                return new ErrorCase(CommaSubordinate, written, correct,
                    $"«{n.First}» начинает придаточную часть — перед ней ставится запятая.");
            }

            if (Adversatives.Contains(n.First))
            {
                return new ErrorCase(CommaAdversative, written, correct,
                    $"Перед противительным союзом «{n.First}» ставится запятая.");
            }

            if (Introductory.Contains(n.First) || Introductory.Contains(n.Pair))
            {
                var word = Introductory.Contains(n.Pair) ? n.Pair : n.First;
                return new ErrorCase(CommaIntroductory, written, correct,
                    $"«{word}» — вводное слово, оно выделяется запятыми.");
            }
        }

        if (advisory) return null;

        return new ErrorCase(CommaGeneric, written, correct,
            "Здесь граница частей предложения или обособленного оборота — их разделяет запятая.");
    }

    private static (string First, string Pair)? FirstWord(string value)
    {
        var parts = value.Trim().ToLowerInvariant().Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? null : (parts[0], parts.Length > 1 ? parts[0] + " " + parts[1] : parts[0]);
    }

    private static (string First, string Pair)? NextWords(string? text, int at)
    {
        if (text is null || at < 0 || at > text.Length) return null;
        var end = Math.Min(text.Length, at + 60);
        return FirstWord(text[at..end].TrimStart(' ', ',', '—', '-'));
    }

    private static ErrorCase Case(ErrorLesson lesson, string written, string correct, string reason)
        => new(lesson, written, correct, reason);
}
