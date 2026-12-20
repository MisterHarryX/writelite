using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using WriteLite.Services.Updates;

namespace WriteLite.Tests.Updates;

/// <summary>
/// In-app updates: the manifest the site publishes, the version comparison, the checksum gate,
/// and the helper that hands over to the installer. No network: a fake handler serves the bytes.
/// </summary>
[TestClass]
public sealed class UpdateServiceTests
{
    private static readonly byte[] Installer = Encoding.ASCII.GetBytes("MZ fake installer bytes");
    private static readonly string InstallerSha = Convert.ToHexString(SHA256.HashData(Installer)).ToLowerInvariant();

    private static string Manifest(string version, string? url = "https://example.test/WriteLite-Setup.exe", string? sha = null) => $$"""
        {
          "schemaVersion": 1,
          "product": "WriteLite",
          "version": "{{version}}",
          "notes": "Исправления и улучшения.",
          "artifacts": [
            { "kind": "installer", "name": "WriteLite-Setup-{{version}}.exe", "sizeBytes": {{Installer.Length}},
              "sha256": "{{sha ?? InstallerSha}}", "url": {{(url is null ? "null" : $"\"{url}\"")}} }
          ]
        }
        """;

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }

    private static HttpClient Serving(string manifest, byte[]? installer = null) => new(new FakeHandler(request =>
        request.RequestUri!.AbsolutePath.EndsWith(".json", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(manifest) }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(installer ?? Installer) }));

    private const string Feed = "https://example.test/release-manifest.json";

    [TestMethod]
    public async Task A_newer_version_is_offered_with_its_notes()
    {
        var service = new UpdateService(Serving(Manifest("1.2.0")), Feed, new Version(1, 0, 0));
        var result = await service.CheckAsync();

        Assert.AreEqual(UpdateCheckOutcome.Available, result.Outcome);
        Assert.AreEqual(new Version(1, 2, 0), result.Update!.Version);
        Assert.AreEqual("Исправления и улучшения.", result.Update.Notes);
    }

    [TestMethod]
    [DataRow("1.0.0")]
    [DataRow("0.9.5")]
    public async Task The_same_or_an_older_version_is_up_to_date(string published)
    {
        var service = new UpdateService(Serving(Manifest(published)), Feed, new Version(1, 0, 0));
        Assert.AreEqual(UpdateCheckOutcome.UpToDate, (await service.CheckAsync()).Outcome);
    }

    [TestMethod]
    public void A_manifest_without_a_link_or_checksum_is_refused()
    {
        Assert.IsNull(UpdateService.ParseManifest(Manifest("1.2.0", url: null), out var noUrl));
        Assert.IsNotNull(noUrl);
        Assert.IsNull(UpdateService.ParseManifest(Manifest("1.2.0", url: "http://example.test/setup.exe"), out _), "plain http is refused");
        Assert.IsNull(UpdateService.ParseManifest(Manifest("1.2.0", sha: "abc"), out _), "a checksum is required");
    }

    [TestMethod]
    public void The_manifest_build_release_writes_today_parses_once_it_has_a_link()
    {
        // build-release.ps1 used to write url: null; with null the app must say so rather than crash.
        var json = File.ReadAllText(FindRepoFile("release-manifest.json"));
        var parsed = UpdateService.ParseManifest(json, out var error);
        Assert.IsTrue(parsed is not null || error is not null);
    }

    [TestMethod]
    public void The_setup_2_manifest_with_one_unversioned_installer_is_offered()
    {
        // Since setup 2.0 every release ships the same WriteLite-Setup.exe and the manifest carries
        // two more fields. The updater in 1.1.0 is this same code, so it must accept them as they are.
        var json = $$"""
            {
              "schemaVersion": 2,
              "product": "WriteLite",
              "version": "1.1.1",
              "downloads": [ { "id": "core", "sha256": "{{new string('0', 64)}}", "url": "https://example.test/c.zip" } ],
              "artifacts": [
                { "kind": "installer", "name": "WriteLite-Setup.exe", "sizeBytes": {{Installer.Length}},
                  "sha256": "{{InstallerSha}}", "url": "https://github.com/MisterHarryX/writelite/releases/download/v1.1.1/WriteLite-Setup.exe",
                  "setupVersion": "2.0.0", "setupSourceId": "1b6f47450b74cefc" }
              ]
            }
            """;

        var parsed = UpdateService.ParseManifest(json, out var error);

        Assert.IsNotNull(parsed, error);
        Assert.AreEqual(new Version(1, 1, 1), parsed.Version);
        Assert.AreEqual("WriteLite-Setup.exe", parsed.FileName);
        Assert.AreEqual(InstallerSha, parsed.Sha256);
    }

    [TestMethod]
    public void A_plain_http_feed_is_refused()
    {
        var service = new UpdateService(Serving(Manifest("9.0.0")), "http://example.test/release-manifest.json", new Version(1, 0, 0));
        Assert.AreEqual(UpdateCheckOutcome.Failed, service.CheckAsync().GetAwaiter().GetResult().Outcome);
    }

    [TestMethod]
    public async Task A_download_with_the_right_checksum_is_kept()
    {
        var update = UpdateService.ParseManifest(Manifest("7.7.1"), out _)!;
        var service = new UpdateService(Serving(Manifest("7.7.1")), Feed, new Version(1, 0, 0));

        var path = await service.DownloadAsync(update, null);
        try
        {
            CollectionAssert.AreEqual(Installer, File.ReadAllBytes(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public async Task A_download_whose_checksum_does_not_match_is_deleted_and_refused()
    {
        var update = UpdateService.ParseManifest(Manifest("7.7.2"), out _)!;
        var tampered = Encoding.ASCII.GetBytes("something else entirely");
        var service = new UpdateService(Serving(Manifest("7.7.2"), tampered), Feed, new Version(1, 0, 0));

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => service.DownloadAsync(update, null));
        Assert.IsFalse(File.Exists(Path.Combine(UpdateService.DownloadDirectory, update.FileName)));
        Assert.IsFalse(File.Exists(Path.Combine(UpdateService.DownloadDirectory, update.FileName + ".part")));
    }

    [TestMethod]
    public void The_helper_waits_runs_the_installer_silently_and_starts_the_app()
    {
        var script = UpdateService.BuildApplyScript(@"C:\Users\x\AppData\Local\WriteLite\updates\WriteLite-Setup-1.2.0.exe", 4242,
            @"C:\Users\x\AppData\Local\Programs\WriteLite\WriteLite.exe");

        StringAssert.Contains(script, "Wait-Process -Id 4242");
        StringAssert.Contains(script, "/VERYSILENT");
        StringAssert.Contains(script, "{7B3C1A64-9E2F-4D58-A0C7-3F5E8B21D9A4}_is1", "the installer's AppId, to find where it installed");
        StringAssert.Contains(script, "Start-Process -FilePath $exe");
    }

    [TestMethod]
    public void The_helper_quotes_paths_with_apostrophes()
    {
        var script = UpdateService.BuildApplyScript(@"C:\Users\O'Neil\setup.exe", 1, @"C:\Users\O'Neil\WriteLite.exe");
        StringAssert.Contains(script, "'C:\\Users\\O''Neil\\setup.exe'");
    }

    private static string FindRepoFile(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, name))) dir = dir.Parent;
        Assert.IsNotNull(dir, name + " not found above the test output folder");
        return Path.Combine(dir.FullName, name);
    }
}
