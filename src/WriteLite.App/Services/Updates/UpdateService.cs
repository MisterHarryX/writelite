using System.IO;
using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WriteLite.Services.Updates;

/// <summary>A release newer than the running one, as the site's manifest describes it.</summary>
public sealed record UpdateInfo(Version Version, string InstallerUrl, string Sha256, long SizeBytes, string? Notes, string FileName);

/// <summary>What «Проверить обновления» found.</summary>
public sealed record UpdateCheckResult(UpdateCheckOutcome Outcome, UpdateInfo? Update, string? Error)
{
    public static UpdateCheckResult UpToDate { get; } = new(UpdateCheckOutcome.UpToDate, null, null);

    public static UpdateCheckResult Available(UpdateInfo info) => new(UpdateCheckOutcome.Available, info, null);

    public static UpdateCheckResult Failed(string message) => new(UpdateCheckOutcome.Failed, null, message);
}

public enum UpdateCheckOutcome
{
    UpToDate,
    Available,
    Failed,
}

/// <summary>
/// In-app updates: read the release manifest from the site, download the installer, check it,
/// and hand over to it.
/// </summary>
/// <remarks>
/// <para><b>One source of truth.</b> The site's download page already reads
/// <c>release-manifest.json</c> — version, size, SHA-256, installer link — which
/// <c>build/build-release.ps1</c> writes. The app reads the same file, so publishing a release
/// for the site publishes it for the app; there is no second feed to forget.</para>
///
/// <para><b>Why the installer and not a file copy.</b> The Inno Setup installer already knows
/// where WriteLite was installed (it reuses the previous folder), closes the running copy, needs
/// no administrator rights (per-user install) and leaves user data in %LOCALAPPDATA% alone. A
/// home-made copier would have to re-learn all of that. The update runs it silently and starts
/// WriteLite again afterwards.</para>
///
/// <para><b>Safety.</b> HTTPS only, for the manifest and the installer. The installer's SHA-256
/// must be in the manifest and must match the downloaded file, or nothing is run.</para>
/// </remarks>
public sealed class UpdateService
{
    /// <summary>The manifest the site publishes next to its download page.</summary>
    /// <remarks>
    /// Deliberately the old vercel.app host, not writelite.ru: every build already installed polls
    /// this address, and the site keeps serving the manifest there unredirected (next.config.ts).
    /// Moving it would buy nothing and would tie updates to the custom domain staying paid.
    /// </remarks>
    public const string DefaultFeedUrl = "https://writelite-web.vercel.app/release-manifest.json";

    private readonly HttpClient _http;
    private readonly string _feedUrl;
    private readonly Version _current;

    public UpdateService(HttpClient? http = null, string? feedUrl = null, Version? currentVersion = null)
    {
        _http = http ?? CreateClient();
        _feedUrl = string.IsNullOrWhiteSpace(feedUrl) ? DefaultFeedUrl : feedUrl.Trim();
        _current = currentVersion ?? CurrentVersion;
    }

    /// <summary>The running version, as major.minor.build.</summary>
    public static Version CurrentVersion
    {
        get
        {
            var v = typeof(UpdateService).Assembly.GetName().Version ?? new Version(1, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    /// <summary>Where downloaded installers are kept until they have run.</summary>
    public static string DownloadDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WriteLite", "updates");

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        if (!IsHttps(_feedUrl)) return UpdateCheckResult.Failed("Адрес обновлений должен начинаться с https://.");

        string json;
        try
        {
            using var response = await _http.GetAsync(_feedUrl, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return UpdateCheckResult.Failed($"Сервер обновлений ответил {(int)response.StatusCode}.");
            }

            json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            CompatibilityLogger.Technical("update-check-failed", exception);
            return UpdateCheckResult.Failed("Не удалось связаться с сервером обновлений. Проверьте подключение к интернету.");
        }

        var info = ParseManifest(json, out var error);
        if (info is null) return UpdateCheckResult.Failed(error ?? "Файл обновлений повреждён.");

        CompatibilityLogger.Technical("update-check", $"current={_current} latest={info.Version}");
        return info.Version > _current ? UpdateCheckResult.Available(info) : UpdateCheckResult.UpToDate;
    }

    /// <summary>
    /// Reads <c>release-manifest.json</c> (schema 1, as written by build-release.ps1). Null, with
    /// the reason, when anything needed to install safely is missing.
    /// </summary>
    internal static UpdateInfo? ParseManifest(string json, out string? error)
    {
        error = null;
        try
        {
            using var document = JsonDocument.Parse(json.TrimStart('\uFEFF'));
            var root = document.RootElement;

            if (!root.TryGetProperty("version", out var versionElement)
                || !Version.TryParse(versionElement.GetString(), out var version))
            {
                error = "В файле обновлений нет номера версии.";
                return null;
            }

            if (!root.TryGetProperty("artifacts", out var artifacts) || artifacts.ValueKind != JsonValueKind.Array)
            {
                error = "В файле обновлений нет установщика.";
                return null;
            }

            foreach (var artifact in artifacts.EnumerateArray())
            {
                if (!artifact.TryGetProperty("kind", out var kind) || kind.GetString() != "installer") continue;

                var url = artifact.TryGetProperty("url", out var u) ? u.GetString() : null;
                var sha = artifact.TryGetProperty("sha256", out var s) ? s.GetString() : null;
                var name = artifact.TryGetProperty("name", out var n) ? n.GetString() : null;
                var size = artifact.TryGetProperty("sizeBytes", out var z) && z.TryGetInt64(out var bytes) ? bytes : 0;

                if (string.IsNullOrWhiteSpace(url) || !IsHttps(url))
                {
                    error = "Ссылка на установщик отсутствует или не защищена (нужен https://).";
                    return null;
                }

                if (sha is null || sha.Length != 64 || !sha.All(Uri.IsHexDigit))
                {
                    error = "В файле обновлений нет контрольной суммы установщика.";
                    return null;
                }

                var fileName = Path.GetFileName(string.IsNullOrWhiteSpace(name) ? new Uri(url).AbsolutePath : name);
                if (!fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    error = "Установщик должен быть файлом .exe.";
                    return null;
                }

                var notes = root.TryGetProperty("notes", out var notesElement) && notesElement.ValueKind == JsonValueKind.String
                    ? notesElement.GetString()
                    : null;

                return new UpdateInfo(Normalise(version), url!, sha.ToLowerInvariant(), size, notes, fileName);
            }

            error = "В файле обновлений нет установщика.";
            return null;
        }
        catch (JsonException)
        {
            error = "Файл обновлений повреждён.";
            return null;
        }
    }

    /// <summary>
    /// Downloads the installer and verifies its SHA-256. Returns the local path; throws
    /// <see cref="InvalidDataException"/> when the checksum does not match (the file is deleted).
    /// </summary>
    public async Task<string> DownloadAsync(UpdateInfo update, IProgress<double>? progress, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(DownloadDirectory);
        var target = Path.Combine(DownloadDirectory, update.FileName);
        var partial = target + ".part";

        // Already downloaded and intact: nothing to fetch again.
        if (File.Exists(target) && await HashOfAsync(target, cancellationToken).ConfigureAwait(false) == update.Sha256)
        {
            progress?.Report(1);
            return target;
        }

        using (var response = await _http.GetAsync(update.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? update.SizeBytes;

            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var destination = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
            var buffer = new byte[1 << 16];
            long read = 0;
            int count;
            while ((count = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                read += count;
                if (total > 0) progress?.Report(Math.Min(1, (double)read / total));
            }
        }

        if (await HashOfAsync(partial, cancellationToken).ConfigureAwait(false) != update.Sha256)
        {
            TryDelete(partial);
            CompatibilityLogger.Technical("update-download-rejected", "reason=checksum");
            throw new InvalidDataException("Контрольная сумма скачанного установщика не совпала. Обновление не установлено.");
        }

        TryDelete(target);
        File.Move(partial, target);
        progress?.Report(1);
        CompatibilityLogger.Technical("update-downloaded", $"version={update.Version}");
        return target;
    }

    /// <summary>
    /// Starts a hidden helper that waits for this process to exit, runs the installer silently
    /// and starts WriteLite again. The caller then shuts the app down.
    /// </summary>
    public static void LaunchInstallerAndRestart(string installerPath, int processId, string currentExecutable)
    {
        var script = BuildApplyScript(installerPath, processId, currentExecutable);
        var scriptPath = Path.Combine(DownloadDirectory, "apply-update.ps1");
        Directory.CreateDirectory(DownloadDirectory);
        File.WriteAllText(scriptPath, script, new UTF8Encoding(true));

        Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        });

        CompatibilityLogger.Technical("update-apply-started", $"installer={Path.GetFileName(installerPath)}");
    }

    /// <summary>The helper script. Separate so it can be read in a test.</summary>
    internal static string BuildApplyScript(string installerPath, int processId, string currentExecutable)
    {
        static string Quote(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

        return $$"""
            # WriteLite update helper: wait for the app, run the installer silently, start the app.
            $ErrorActionPreference = 'Continue'
            try { Wait-Process -Id {{processId}} -Timeout 60 -ErrorAction SilentlyContinue } catch { }
            $installer = {{Quote(installerPath)}}
            $proc = Start-Process -FilePath $installer -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/CLOSEAPPLICATIONS','/SP-' -PassThru -Wait
            # Where the installer put WriteLite (it reuses the previous folder); fall back to the old path.
            $exe = {{Quote(currentExecutable)}}
            $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{7B3C1A64-9E2F-4D58-A0C7-3F5E8B21D9A4}_is1'
            try {
                $location = (Get-ItemProperty -Path $key -Name InstallLocation -ErrorAction Stop).InstallLocation
                if ($location) { $candidate = Join-Path $location 'WriteLite.exe'; if (Test-Path $candidate) { $exe = $candidate } }
            } catch { }
            if ($proc.ExitCode -eq 0) { Remove-Item -LiteralPath $installer -ErrorAction SilentlyContinue }
            Start-Process -FilePath $exe
            """;
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"WriteLite/{CurrentVersion}");
        return client;
    }

    private static bool IsHttps(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    private static Version Normalise(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    private static async Task<string> HashOfAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
        }
    }
}
