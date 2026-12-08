using System.IO;
using WriteLite.Services.Translation;

namespace WriteLite.Tests.FieldActions;

/// <summary>
/// The translation pipeline around the offline models: protection of technical fragments, the
/// user glossary, list markers and the guarantee that nothing the user wrote is lost.
/// </summary>
/// <remarks>
/// Most of these run against a stub translator that "translates" by upper-casing Cyrillic, so
/// they assert the pipeline's contract — what reaches the model and what comes back — without
/// depending on what a model happens to say. The last two run the shipped models when present.
/// </remarks>
[TestClass]
public sealed class TranslationServiceTests
{
    private sealed class EchoTranslator : ITextTranslator
    {
        public List<string> Seen { get; } = [];
        public Func<string, string> Transform { get; init; } = s => s.ToUpperInvariant();

        public bool Supports(string from, string to) => true;

        public Task<string> TranslateAsync(string text, string from, string to, CancellationToken cancellationToken = default)
        {
            Seen.Add(text);
            return Task.FromResult(Transform(text));
        }
    }

    private static TranslationGlossary TempGlossary()
        => new(Path.Combine(Path.GetTempPath(), "wl-glossary-test-" + Guid.NewGuid() + ".json"));

    [TestMethod]
    public async Task TechnicalFragments_NeverReachTheModel_AndComeBackVerbatim()
    {
        var model = new EchoTranslator();
        var service = new TranslationService(model, TempGlossary());
        const string text = "Откройте https://example.com/a?b=1, напишите на ivan.petrov@mail.ru, вызовите getUserName() и откройте C:\\Users\\me\\report.docx.";

        var result = await service.TranslateAsync(text, "ru", "en");

        var sent = model.Seen.Single();
        StringAssert.DoesNotMatch(sent, new System.Text.RegularExpressions.Regex("example|petrov|getUserName|report"));
        StringAssert.Contains(result.Text, "https://example.com/a?b=1");
        StringAssert.Contains(result.Text, "ivan.petrov@mail.ru");
        StringAssert.Contains(result.Text, "getUserName()");
        StringAssert.Contains(result.Text, "C:\\Users\\me\\report.docx");
        Assert.AreEqual(4, result.Protected);
    }

    [TestMethod]
    public async Task Glossary_FixesATerm_AndKeepsANameAsIs()
    {
        var glossary = TempGlossary();
        glossary.Upsert(new GlossaryEntry("WriteLite", ""));
        glossary.Upsert(new GlossaryEntry("заявка", "request", "ru-en"));
        var model = new EchoTranslator();
        var service = new TranslationService(model, glossary);

        var result = await service.TranslateAsync("Мы обсудили заявку в WriteLite.", "ru", "en");

        StringAssert.Contains(result.Text, "request");
        StringAssert.Contains(result.Text, "WriteLite");
        Assert.IsFalse(model.Seen.Single().Contains("заявк", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task Glossary_DirectionIsRespected()
    {
        var glossary = TempGlossary();
        glossary.Upsert(new GlossaryEntry("заявка", "request", "ru-en"));
        var model = new EchoTranslator();
        var service = new TranslationService(model, glossary);

        await service.TranslateAsync("заявка", "en", "ru");

        Assert.AreEqual("заявка", model.Seen.Single(), "a ru→en entry must not apply to en→ru");
    }

    [TestMethod]
    public void Glossary_PersistsAcrossInstances()
    {
        var path = Path.Combine(Path.GetTempPath(), "wl-glossary-test-" + Guid.NewGuid() + ".json");
        new TranslationGlossary(path).Upsert(new GlossaryEntry("ВКР", "thesis"));
        var reloaded = new TranslationGlossary(path).Entries;
        File.Delete(path);

        Assert.AreEqual(1, reloaded.Count);
        Assert.AreEqual("thesis", reloaded[0].Target);
    }

    [TestMethod]
    public async Task ListMarkers_StayOutsideTheModel()
    {
        var model = new EchoTranslator();
        var service = new TranslationService(model, TempGlossary());

        var result = await service.TranslateAsync("- купить хлеб\n2. позвонить маме", "ru", "en");

        CollectionAssert.AreEqual(new[] { "купить хлеб", "позвонить маме" }, model.Seen);
        Assert.AreEqual("- КУПИТЬ ХЛЕБ\n2. ПОЗВОНИТЬ МАМЕ", result.Text);
    }

    [TestMethod]
    public async Task APeriodTheModelAdded_ToAnUnpunctuatedLine_IsRemoved()
    {
        var model = new EchoTranslator { Transform = s => "buy bread." };
        var service = new TranslationService(model, TempGlossary());

        var result = await service.TranslateAsync("- купить хлеб", "ru", "en");

        Assert.AreEqual("- buy bread", result.Text);
    }

    [TestMethod]
    public async Task AStandInTheModelDropped_IsStillDelivered()
    {
        var model = new EchoTranslator { Transform = _ => "Open the link." };
        var service = new TranslationService(model, TempGlossary());

        var result = await service.TranslateAsync("Откройте https://example.com", "ru", "en");

        StringAssert.Contains(result.Text, "https://example.com", "the user's link must never be lost");
    }

    private static string? ModelRoot()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "models", "writelite-translate");
        if (Directory.Exists(root)) return root;
        var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "models", "writelite-translate"));
        return Directory.Exists(repo) ? repo : null;
    }

    [TestMethod]
    public async Task ShippedModels_KeepLinksAndCodeIntact()
    {
        var root = ModelRoot();
        if (root is null) Assert.Inconclusive("translation models not present");
        using var translator = new MarianTranslator(root);
        var service = new TranslationService(translator, TempGlossary());

        var ru = await service.TranslateAsync("Вызовите функцию getUserName() и откройте https://writelite.app/docs.", "ru", "en");
        StringAssert.Contains(ru.Text, "getUserName()");
        StringAssert.Contains(ru.Text, "https://writelite.app/docs");

        var en = await service.TranslateAsync("Open https://writelite.app/docs and read the guide.", "en", "ru");
        StringAssert.Contains(en.Text, "https://writelite.app/docs");
    }

    [TestMethod]
    public async Task ShippedModels_TranslateALongSentenceWithoutLosingItsEnd()
    {
        var root = ModelRoot();
        if (root is null) Assert.Inconclusive("translation models not present");
        using var translator = new MarianTranslator(root);

        var clauses = Enumerable.Range(1, 14).Select(i => $"в пункте {i} мы проверили отчёт").ToList();
        var sentence = "Сначала " + string.Join(", ", clauses) + ", а в конце подписали договор.";
        var result = await translator.TranslateAsync(sentence, "ru", "en");

        StringAssert.Contains(result, "contract", "the end of a long sentence must not be cut off: " + result);
    }
}
