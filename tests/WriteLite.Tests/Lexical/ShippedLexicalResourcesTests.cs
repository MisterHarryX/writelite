using System.IO;
using WriteLite.Services.Lexical;

namespace WriteLite.Tests.Lexical;

/// <summary>
/// What the release actually ships for the dictionary, and that it is enough.
/// </summary>
/// <remarks>
/// Phase 7 §58 measured 94 MB of duplication here: <c>writelight-lexical-open.json</c>
/// (53 MB) and <c>writelight-lexical-en.json</c> (41 MB) hold content that
/// <c>writelight-lexical.db</c> already carries in full, and
/// <see cref="OfflineLexicalKnowledgeService"/> opens the database first and returns before
/// it reads either of them.
///
/// Since Dec 2026 they are no longer shipped: <c>LexicalPackCatalogService</c> reads pack names
/// and licences (the CC-BY-SA-4.0 and CC-BY-4.0 attribution shown in the dictionary UI) from the
/// database too. These tests pin that arrangement.
/// </remarks>
[TestClass]
public sealed class ShippedLexicalResourcesTests
{
    private static string LexicalDirectory()
        => Path.Combine(AppContext.BaseDirectory, "resources", "lexical");

    [TestMethod]
    public void TheLexicalDatabaseIsShipped()
    {
        var path = Path.Combine(LexicalDirectory(), "writelight-lexical.db");

        Assert.IsTrue(File.Exists(path), path);
        Assert.IsGreaterThan(1_000_000L, new FileInfo(path).Length, "database is implausibly small");
    }

    [TestMethod]
    public void TheDuplicateJsonPacksAreNotShipped()
    {
        // 94 MB the dictionary never reads once the database opens (Dec 2026).
        foreach (var name in new[] { "writelight-lexical-open.json", "writelight-lexical-en.json" })
        {
            Assert.IsFalse(File.Exists(Path.Combine(LexicalDirectory(), name)), name);
        }
    }

    [TestMethod]
    public void TheCatalogListsTheDatabasePacksWithTheirLicences()
    {
        // The JSON packs used to be shipped only so this list could show what is installed and
        // under which licence; the database records the same manifest per language.
        var catalog = new LexicalPackCatalogService(LexicalDirectory(), Path.Combine(Path.GetTempPath(), "wl-no-user-packs"), Path.Combine(Path.GetTempPath(), "wl-no-engine"));
        var packs = catalog.Snapshot();

        var database = packs.Where(pack => pack.Path.EndsWith("writelight-lexical.db", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.IsTrue(database.Any(pack => pack.Language == "Русский"), "no Russian pack listed");
        Assert.IsTrue(database.Any(pack => pack.Language == "Английский"), "no English pack listed");
        Assert.IsTrue(database.All(pack => !string.IsNullOrWhiteSpace(pack.License)), "a pack is listed without its licence");
    }

    [TestMethod]
    public void TheRawSourceCorpusIsNotShipped()
    {
        // resources/lexical/source is build input for the packs, not a runtime resource.
        Assert.IsFalse(Directory.Exists(Path.Combine(LexicalDirectory(), "source")));
    }

    [TestMethod]
    public void TheDictionaryLoadsFromTheShippedFilesAndKnowsBothLanguages()
    {
        // Through the real service, from the real deployed directory — the check that the
        // packaging change did not leave the product with a 176-entry dictionary.
        var service = new OfflineLexicalKnowledgeService();
        service.LoadFromDirectory(LexicalDirectory());

        Assert.IsTrue(service.IsPackLoaded, service.LoadError ?? "pack not loaded");
        Assert.IsTrue(service.IsEnglishPackLoaded, "English lexical data is missing");
    }
}
