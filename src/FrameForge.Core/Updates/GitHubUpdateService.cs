// Проверка последнего релиза GitHub и загрузка установщика.
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;

namespace FrameForge;

/// <summary>Проверяет последний релиз на GitHub и загружает установщик.</summary>
public sealed class GitHubUpdateService
{
    public const string DefaultOwner = "Fazer000";
    public const string DefaultRepository = "FrameForge";
    public const string InstallerAssetName = "FrameForge-Setup.exe";

    private readonly HttpClient httpClient;
    private readonly string owner;
    private readonly string repository;

    /// <summary>Создаёт сервис обновлений для указанного репозитория GitHub.</summary>
    public GitHubUpdateService(
        HttpClient httpClient,
        string owner = DefaultOwner,
        string repository = DefaultRepository)
    {
        this.httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        this.owner = string.IsNullOrWhiteSpace(owner) ? DefaultOwner : owner;
        this.repository = string.IsNullOrWhiteSpace(repository) ? DefaultRepository : repository;
    }

    /// <summary>Возвращает адрес API последнего стабильного релиза.</summary>
    public string LatestReleaseApiUrl =>
        $"https://api.github.com/repos/{owner}/{repository}/releases/latest";

    /// <summary>Возвращает веб-адрес страницы релизов репозитория.</summary>
    public string ReleasesPageUrl =>
        $"https://github.com/{owner}/{repository}/releases";

    /// <summary>Проверяет наличие новой версии в последнем стабильном релизе GitHub.</summary>
    public async Task<UpdateCheckResult> CheckForUpdateAsync(
        string? currentVersionText,
        CancellationToken cancellationToken = default)
    {
        var current = UpdateVersion.ParseOrZero(currentVersionText);
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("FrameForge", UpdateVersion.Format(current)));

        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var release = ParseRelease(document.RootElement);
        if (release == null)
            return new UpdateCheckResult(false, null, current);

        var isNewer = UpdateVersion.IsNewer(release.Version, current);
        return new UpdateCheckResult(isNewer, release, current);
    }

    /// <summary>Скачивает установщик релиза в указанную папку и возвращает путь к файлу.</summary>
    public async Task<string> DownloadInstallerAsync(
        ReleaseInfo release,
        string destinationDirectory,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);
        if (string.IsNullOrWhiteSpace(release.InstallerUrl) || !IsHttpsUrl(release.InstallerUrl))
            throw new InvalidOperationException("В релизе не найден установщик FrameForge-Setup.exe.");

        var versionDirectory = Path.Combine(destinationDirectory, UpdateVersion.Format(release.Version));
        Directory.CreateDirectory(versionDirectory);

        var fileName = string.IsNullOrWhiteSpace(release.InstallerFileName)
            ? InstallerAssetName
            : Path.GetFileName(release.InstallerFileName);
        var targetPath = Path.Combine(versionDirectory, fileName);
        var tempPath = targetPath + ".part";

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, release.InstallerUrl);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("FrameForge", UpdateVersion.Format(release.Version)));

            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength ?? release.InstallerSize;
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using (var destination = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long received = 0;
                progress?.Report(new DownloadProgress(0, totalBytes));

                while (true)
                {
                    var read = await source.ReadAsync(buffer, cancellationToken);
                    if (read == 0)
                        break;

                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    received += read;
                    progress?.Report(new DownloadProgress(received, totalBytes));
                }
            }

            File.Move(tempPath, targetPath, overwrite: true);
            return targetPath;
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    /// <summary>Создаёт параметры тихого запуска установщика Inno Setup.</summary>
    public static ProcessStartInfo CreateInstallerStartInfo(string installerPath)
    {
        if (string.IsNullOrWhiteSpace(installerPath))
            throw new ArgumentException("Путь к установщику не указан.", nameof(installerPath));

        return new ProcessStartInfo(installerPath)
        {
            Arguments = "/SILENT /CLOSEAPPLICATIONS /NORESTART",
            UseShellExecute = true
        };
    }

    /// <summary>Разбирает JSON ответа GitHub Releases API в модель релиза.</summary>
    public static ReleaseInfo? ParseRelease(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;

        if (GetBoolean(root, "draft") || GetBoolean(root, "prerelease"))
            return null;

        var tag = GetString(root, "tag_name");
        if (!UpdateVersion.TryParse(tag, out var version))
            return null;

        var htmlUrl = GetString(root, "html_url");
        if (!IsHttpsUrl(htmlUrl))
            return null;

        var name = GetString(root, "name");
        if (string.IsNullOrWhiteSpace(name))
            name = $"Frame Forge {UpdateVersion.Format(version)}";

        var body = GetString(root, "body")?.Trim() ?? "";
        DateTimeOffset? publishedAt = null;
        if (DateTimeOffset.TryParse(GetString(root, "published_at"), out var parsedDate))
            publishedAt = parsedDate;

        string? installerUrl = null;
        string? installerName = null;
        long? installerSize = null;

        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var assetName = GetString(asset, "name");
                if (!string.Equals(assetName, InstallerAssetName, StringComparison.OrdinalIgnoreCase))
                    continue;

                var downloadUrl = GetString(asset, "browser_download_url");
                if (!IsHttpsUrl(downloadUrl))
                    continue;

                installerUrl = downloadUrl;
                installerName = assetName;
                if (asset.TryGetProperty("size", out var sizeElement) && sizeElement.TryGetInt64(out var size) && size > 0)
                    installerSize = size;
                break;
            }
        }

        return new ReleaseInfo(version, tag!, name, body, htmlUrl!, installerUrl, installerName, installerSize, publishedAt);
    }

    /// <summary>Проверяет, что строка является абсолютным HTTPS-адресом.</summary>
    private static bool IsHttpsUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    /// <summary>Читает строковое свойство JSON-объекта.</summary>
    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>Читает логическое свойство JSON-объекта.</summary>
    private static bool GetBoolean(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False && value.GetBoolean();

    /// <summary>Удаляет временный файл при его наличии, игнорируя ошибки ввода-вывода.</summary>
    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
    }
}
