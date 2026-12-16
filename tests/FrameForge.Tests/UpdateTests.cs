// Автоматические проверки модуля автообновления.
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Xunit;

namespace FrameForge.Tests;

/// <summary>Проверяет разбор версий, паузу проверки, работу с GitHub API и загрузку установщика.</summary>
public sealed class UpdateTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("forge-updates-").FullName;

    /// <summary>Проверяет разбор строк версий с префиксом v, метаданными и некорректными значениями.</summary>
    [Theory]
    [InlineData("v1.2.3", true, "1.2.3")]
    [InlineData("V2.0", true, "2.0.0")]
    [InlineData(" 1.4.0+abc123 ", true, "1.4.0")]
    [InlineData("1.5.2-beta.1", true, "1.5.2")]
    [InlineData("1.2.3.4", true, "1.2.3.4")]
    [InlineData("", false, "0.0.0")]
    [InlineData("   ", false, "0.0.0")]
    [InlineData("release", false, "0.0.0")]
    public void ParsesVersionStrings(string raw, bool expectedOk, string expectedFormatted)
    {
        var ok = UpdateVersion.TryParse(raw, out var version);

        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedFormatted, UpdateVersion.Format(version));
        Assert.Equal(expectedFormatted, UpdateVersion.Format(UpdateVersion.ParseOrZero(raw)));
    }

    /// <summary>Проверяет сравнение версий с разным числом компонентов.</summary>
    [Theory]
    [InlineData("1.0.1", "1.0.0", true)]
    [InlineData("1.0.0.1", "1.0.0", true)]
    [InlineData("1.0.0", "1.0", false)]
    [InlineData("1.0.0.0", "1.0.0", false)]
    [InlineData("1.0.0", "1.2.0", false)]
    public void ComparesVersionsCorrectly(string candidate, string current, bool expectedNewer)
    {
        var actual = UpdateVersion.IsNewer(UpdateVersion.ParseOrZero(candidate), UpdateVersion.ParseOrZero(current));

        Assert.Equal(expectedNewer, actual);
    }

    /// <summary>Проверяет шестичасовую паузу между показами кнопки проверки.</summary>
    [Fact]
    public void CalculatesSixHourCooldown()
    {
        var now = new DateTimeOffset(2026, 12, 15, 18, 0, 0, TimeSpan.Zero);

        Assert.False(UpdateVersion.IsCheckCooldownActive(null, now));
        Assert.Null(UpdateVersion.RemainingCooldown(null, now));

        var twoHoursAgo = now.AddHours(-2);
        Assert.True(UpdateVersion.IsCheckCooldownActive(twoHoursAgo, now));
        Assert.Equal(TimeSpan.FromHours(4), UpdateVersion.RemainingCooldown(twoHoursAgo, now));

        Assert.False(UpdateVersion.IsCheckCooldownActive(now.AddHours(-6), now));
        Assert.False(UpdateVersion.IsCheckCooldownActive(now.AddHours(-8), now));
        Assert.False(UpdateVersion.IsCheckCooldownActive(now.AddMinutes(5), now));
    }

    /// <summary>Проверяет вычисление процента загрузки.</summary>
    [Fact]
    public void ComputesDownloadProgressPercent()
    {
        Assert.Equal(50.0, new DownloadProgress(50, 100).Percent);
        Assert.Equal(100.0, new DownloadProgress(150, 100).Percent);
        Assert.Null(new DownloadProgress(50, null).Percent);
        Assert.Null(new DownloadProgress(50, 0).Percent);
    }

    /// <summary>Проверяет обнаружение нового релиза и разбор ассета FrameForge-Setup.exe.</summary>
    [Fact]
    public async Task DetectsNewerReleaseFromGitHub()
    {
        HttpRequestMessage? captured = null;
        var json = """
        {
          "tag_name": "v1.2.0",
          "name": "Frame Forge 1.2.0",
          "body": "Добавлено автообновление.",
          "html_url": "https://github.com/Fazer000/FrameForge/releases/tag/v1.2.0",
          "published_at": "2026-12-15T12:00:00Z",
          "draft": false,
          "prerelease": false,
          "assets": [
            {
              "name": "FrameForge-portable.zip",
              "browser_download_url": "https://github.com/Fazer000/FrameForge/releases/download/v1.2.0/FrameForge-portable.zip",
              "size": 1000
            },
            {
              "name": "frameforge-setup.exe",
              "browser_download_url": "https://github.com/Fazer000/FrameForge/releases/download/v1.2.0/FrameForge-Setup.exe",
              "size": 65000000
            }
          ]
        }
        """;

        using var client = new HttpClient(new StubHandler(request =>
        {
            captured = request;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }));

        var service = new GitHubUpdateService(client);
        var result = await service.CheckForUpdateAsync("1.0.0");

        Assert.NotNull(captured);
        Assert.Equal("https://api.github.com/repos/Fazer000/FrameForge/releases/latest", captured!.RequestUri!.ToString());
        Assert.Contains(captured.Headers.Accept, h => h.MediaType == "application/vnd.github+json");
        Assert.True(result.IsUpdateAvailable);
        Assert.NotNull(result.Release);
        Assert.Equal("1.2.0", UpdateVersion.Format(result.Release!.Version));
        Assert.Equal("Frame Forge 1.2.0", result.Release.Name);
        Assert.Equal("Добавлено автообновление.", result.Release.Body);
        Assert.Equal("https://github.com/Fazer000/FrameForge/releases/tag/v1.2.0", result.Release.ReleaseUrl);
        Assert.Equal("https://github.com/Fazer000/FrameForge/releases/download/v1.2.0/FrameForge-Setup.exe", result.Release.InstallerUrl);
        Assert.Equal(65000000, result.Release.InstallerSize);
        Assert.NotNull(result.Release.PublishedAt);
        Assert.Equal("https://github.com/Fazer000/FrameForge/releases", service.ReleasesPageUrl);
    }

    /// <summary>Проверяет, что при совпадении версий обновление не предлагается.</summary>
    [Fact]
    public async Task ReportsUpToDateWhenVersionsMatch()
    {
        var json = """
        {
          "tag_name": "v1.0.0",
          "name": "",
          "body": "",
          "html_url": "https://github.com/Fazer000/FrameForge/releases/tag/v1.0.0",
          "assets": []
        }
        """;

        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        }));

        var service = new GitHubUpdateService(client);
        var result = await service.CheckForUpdateAsync("1.0.0");

        Assert.False(result.IsUpdateAvailable);
        Assert.NotNull(result.Release);
        Assert.Equal("Frame Forge 1.0.0", result.Release!.Name);
        Assert.Null(result.Release.InstallerUrl);
    }

    /// <summary>Проверяет игнорирование черновиков, предрелизов и некорректных JSON-ответов.</summary>
    [Theory]
    [InlineData("""{"tag_name":"v2.0.0","html_url":"https://github.com/Fazer000/FrameForge/releases/tag/v2.0.0","draft":true}""")]
    [InlineData("""{"tag_name":"v2.0.0","html_url":"https://github.com/Fazer000/FrameForge/releases/tag/v2.0.0","prerelease":true}""")]
    [InlineData("""{"tag_name":"invalid","html_url":"https://github.com/Fazer000/FrameForge/releases/tag/v2.0.0"}""")]
    [InlineData("""{"tag_name":"v2.0.0","html_url":"http://insecure.example/release"}""")]
    [InlineData("""[]""")]
    public void IgnoresInvalidOrUnstableReleases(string json)
    {
        using var document = JsonDocument.Parse(json);
        Assert.Null(GitHubUpdateService.ParseRelease(document.RootElement));
    }

    /// <summary>Проверяет потоковую загрузку установщика и отчёт о прогрессе.</summary>
    [Fact]
    public async Task DownloadsInstallerAndReportsProgress()
    {
        var payload = new byte[128 * 1024];
        Random.Shared.NextBytes(payload);
        var reports = new List<DownloadProgress>();

        using var client = new HttpClient(new StubHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
            response.Content.Headers.ContentLength = payload.Length;
            return response;
        }));

        var service = new GitHubUpdateService(client);
        var release = new ReleaseInfo(
            new Version(1, 2, 0),
            "v1.2.0",
            "Frame Forge 1.2.0",
            "",
            "https://github.com/Fazer000/FrameForge/releases/tag/v1.2.0",
            "https://github.com/Fazer000/FrameForge/releases/download/v1.2.0/FrameForge-Setup.exe",
            GitHubUpdateService.InstallerAssetName,
            payload.Length,
            null);

        var path = await service.DownloadInstallerAsync(release, directory, new SyncProgress(reports.Add));

        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".part"));
        Assert.Equal(payload, await File.ReadAllBytesAsync(path));
        Assert.True(reports.Count >= 2);
        Assert.Equal(payload.Length, reports[^1].BytesReceived);
        Assert.Equal(100.0, reports[^1].Percent);
    }

    /// <summary>Проверяет ошибку загрузки при отсутствии безопасной ссылки установщика и очистку при сбое.</summary>
    [Fact]
    public async Task RejectsMissingInstallerUrlAndCleansPartialFileOnFailure()
    {
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        var service = new GitHubUpdateService(client);

        var withoutInstaller = new ReleaseInfo(
            new Version(1, 2, 0), "v1.2.0", "1.2.0", "",
            "https://github.com/Fazer000/FrameForge/releases/tag/v1.2.0",
            null, null, null, null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DownloadInstallerAsync(withoutInstaller, directory));

        var failingRelease = withoutInstaller with
        {
            InstallerUrl = "https://github.com/Fazer000/FrameForge/releases/download/v1.2.0/FrameForge-Setup.exe",
            InstallerFileName = GitHubUpdateService.InstallerAssetName
        };
        await Assert.ThrowsAsync<HttpRequestException>(() => service.DownloadInstallerAsync(failingRelease, directory));
        Assert.False(File.Exists(Path.Combine(directory, "1.2.0", "FrameForge-Setup.exe.part")));
    }

    /// <summary>Проверяет параметры тихого запуска установщика Inno Setup.</summary>
    [Fact]
    public void CreatesSilentInstallerStartInfo()
    {
        var startInfo = GitHubUpdateService.CreateInstallerStartInfo(@"C:\Temp\FrameForge-Setup.exe");

        Assert.Equal(@"C:\Temp\FrameForge-Setup.exe", startInfo.FileName);
        Assert.Equal("/SILENT /CLOSEAPPLICATIONS /NORESTART", startInfo.Arguments);
        Assert.True(startInfo.UseShellExecute);
        Assert.Throws<ArgumentException>(() => GitHubUpdateService.CreateInstallerStartInfo(" "));
    }

    /// <summary>Проверяет сохранение и чтение времени последней проверки обновлений.</summary>
    [Fact]
    public void PersistsLastUpdateCheckTimestamp()
    {
        var store = new WorkspaceStore(directory);
        var checkedAt = new DateTimeOffset(2026, 12, 15, 14, 30, 0, TimeSpan.Zero);
        store.Save(new WorkspaceState
        {
            Settings = new UserSettings { LastUpdateCheckUtc = checkedAt }
        });

        var loaded = store.Load();
        Assert.Equal(checkedAt, loaded.Settings.LastUpdateCheckUtc);
    }

    /// <summary>Удаляет временный каталог теста.</summary>
    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    /// <summary>Подменяет HTTP-ответы в модульных тестах.</summary>
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        /// <summary>Возвращает подготовленный ответ для входящего запроса.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    /// <summary>Синхронно передаёт уведомления о прогрессе загрузки в тестах.</summary>
    private sealed class SyncProgress(Action<DownloadProgress> callback) : IProgress<DownloadProgress>
    {
        /// <summary>Передаёт очередное значение прогресса.</summary>
        public void Report(DownloadProgress value) => callback(value);
    }
}
