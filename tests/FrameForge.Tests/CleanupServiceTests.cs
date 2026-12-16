// Автоматические проверки сканирования и очистки папки результатов, AnimeLib и кэша обновлений.
using Xunit;

namespace FrameForge.Tests;

/// <summary>Проверяет подсчёт и безопасное удаление файлов в CleanupService.</summary>
public sealed class CleanupServiceTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("forge-cleanup-").FullName;

    /// <summary>Проверяет распознавание формата имён папок заданий Frame Forge.</summary>
    [Theory]
    [InlineData("20261216-180510-a1b2c3d4", true)]
    [InlineData("20261216-180510-ABCDEF12", true)]
    [InlineData("20261216-180510-1234567", false)]
    [InlineData("20261216-180510-zzzzzzzz", false)]
    [InlineData("MyCustomFolder", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void ValidatesJobDirectoryNames(string? name, bool expected) =>
        Assert.Equal(expected, CleanupService.IsJobDirectoryName(name));

    /// <summary>Проверяет форматирование размеров файлов.</summary>
    [Fact]
    public void FormatsSizesInRussianUnits()
    {
        Assert.Equal("512 Б", CleanupService.FormatSize(512));
        Assert.Contains("КБ", CleanupService.FormatSize(2048));
        Assert.Contains("МБ", CleanupService.FormatSize(5 * 1024 * 1024));
        Assert.Contains("ГБ", CleanupService.FormatSize(2L * 1024 * 1024 * 1024));
    }

    /// <summary>Проверяет раздельный подсчёт временных файлов и готовых результатов без пересечения.</summary>
    [Fact]
    public void ScansOutputAndAnimeLibWithoutOverlap()
    {
        var (outputRoot, libraryRoot, _) = CreateFixture();

        var output = CleanupService.ScanOutput(outputRoot);
        var animeLib = CleanupService.ScanAnimeLibWork(libraryRoot);

        // Временные: model-output.mkv (400) + незавершённая папка (250) = 650.
        Assert.Equal(3, output.Temporary.ItemCount);
        Assert.Equal(650, output.Temporary.TotalBytes);

        // Готовые: enhanced.mkv (1000) + processing.log (50) = 1050. Посторонняя UserFolder (999) не учитывается.
        Assert.Equal(2, output.Completed.ItemCount);
        Assert.Equal(1050, output.Completed.TotalBytes);

        // Рабочие AnimeLib: processing.log (100) + publish.mp4 (200) = 300. Маркеры в корне .frameforge не учитываются.
        Assert.Equal(2, animeLib.ItemCount);
        Assert.Equal(300, animeLib.TotalBytes);
    }

    /// <summary>Проверяет очистку только временных файлов с сохранением готовых enhanced.mkv и чужих папок.</summary>
    [Fact]
    public void CleansOutputTemporaryWhilePreservingCompletedAndForeignFolders()
    {
        var (outputRoot, _, _) = CreateFixture();

        var result = CleanupService.CleanOutput(outputRoot, deleteTemporary: true, deleteCompleted: false);

        Assert.Empty(result.Errors);
        Assert.Equal(3, result.DeletedFiles);
        Assert.Equal(650, result.FreedBytes);

        var completedDir = Path.Combine(outputRoot, "20261216-100000-11111111");
        Assert.True(File.Exists(Path.Combine(completedDir, "enhanced.mkv")));
        Assert.True(File.Exists(Path.Combine(completedDir, "processing.log")));
        Assert.False(File.Exists(Path.Combine(completedDir, "model-output.mkv")));
        Assert.False(Directory.Exists(Path.Combine(outputRoot, "20261216-110000-22222222")));
        Assert.True(File.Exists(Path.Combine(outputRoot, "UserFolder", "keep.txt")));
    }

    /// <summary>Проверяет очистку только готовых результатов и совместную очистку обеих категорий.</summary>
    [Fact]
    public void CleansOutputCompletedAndBothCategories()
    {
        var (outputRoot, _, _) = CreateFixture();

        var completedOnly = CleanupService.CleanOutput(outputRoot, deleteTemporary: false, deleteCompleted: true);
        Assert.Empty(completedOnly.Errors);
        Assert.Equal(2, completedOnly.DeletedFiles);
        Assert.Equal(1050, completedOnly.FreedBytes);
        Assert.True(File.Exists(Path.Combine(outputRoot, "20261216-100000-11111111", "model-output.mkv")));
        Assert.True(Directory.Exists(Path.Combine(outputRoot, "20261216-110000-22222222")));

        var remaining = CleanupService.CleanOutput(outputRoot, deleteTemporary: true, deleteCompleted: true);
        Assert.Empty(remaining.Errors);
        Assert.Equal(3, remaining.DeletedFiles);
        Assert.Equal(650, remaining.FreedBytes);
        Assert.False(Directory.Exists(Path.Combine(outputRoot, "20261216-100000-11111111")));
        Assert.False(Directory.Exists(Path.Combine(outputRoot, "20261216-110000-22222222")));
        Assert.True(File.Exists(Path.Combine(outputRoot, "UserFolder", "keep.txt")));
    }

    /// <summary>Проверяет очистку .frameforge\jobs без затрагивания маркеров и оригиналов, а также очистку кэша обновлений.</summary>
    [Fact]
    public void CleansAnimeLibWorkAndUpdateCache()
    {
        var (_, libraryRoot, cacheRoot) = CreateFixture();

        var animeLibResult = CleanupService.CleanAnimeLibWork(libraryRoot);
        Assert.Empty(animeLibResult.Errors);
        Assert.Equal(2, animeLibResult.DeletedFiles);
        Assert.Equal(300, animeLibResult.FreedBytes);
        Assert.True(File.Exists(Path.Combine(libraryRoot, ".frameforge", "ep1.mp4.frameforge.json")));
        Assert.True(File.Exists(Path.Combine(libraryRoot, ".frameforge", "ep1.mp4.frameforge-original")));
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(libraryRoot, ".frameforge", "jobs")));

        var cacheResult = CleanupService.CleanUpdateCache(cacheRoot);
        Assert.Empty(cacheResult.Errors);
        Assert.Equal(2, cacheResult.DeletedFiles);
        Assert.Equal(600, cacheResult.FreedBytes);
        Assert.Empty(Directory.EnumerateFileSystemEntries(cacheRoot));
    }

    /// <summary>Проверяет корректную работу при отсутствующих или пустых путях.</summary>
    [Fact]
    public void HandlesMissingAndEmptyDirectoriesGracefully()
    {
        var missing = Path.Combine(directory, "does-not-exist");

        var output = CleanupService.ScanOutput(missing);
        Assert.Equal(0, output.Temporary.ItemCount);
        Assert.Equal(0, output.Completed.ItemCount);
        Assert.Equal(0, CleanupService.ScanAnimeLibWork("").ItemCount);

        Assert.Equal(0, CleanupService.CleanOutput(missing, true, true).DeletedFiles);
        Assert.Equal(0, CleanupService.CleanOutput(missing, false, false).DeletedFiles);
        Assert.Equal(0, CleanupService.CleanAnimeLibWork(null).DeletedFiles);
        Assert.Equal(0, CleanupService.CleanUpdateCache(missing).DeletedFiles);
    }

    /// <summary>Удаляет временный каталог теста.</summary>
    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    private (string OutputRoot, string LibraryRoot, string CacheRoot) CreateFixture()
    {
        var outputRoot = Path.Combine(directory, "output");
        var libraryRoot = Path.Combine(directory, "library");
        var cacheRoot = Path.Combine(directory, "updates");

        WriteBytes(Path.Combine(libraryRoot, ".frameforge", "ep1.mp4.frameforge.json"), 80);
        WriteBytes(Path.Combine(libraryRoot, ".frameforge", "ep1.mp4.frameforge-original"), 500);
        WriteBytes(Path.Combine(libraryRoot, ".frameforge", "jobs", "20261216-090000-aaaaaaaa", "processing.log"), 100);
        WriteBytes(Path.Combine(libraryRoot, ".frameforge", "jobs", "20261216-090000-aaaaaaaa", "publish.mp4"), 200);

        WriteBytes(Path.Combine(outputRoot, "20261216-100000-11111111", "enhanced.mkv"), 1000);
        WriteBytes(Path.Combine(outputRoot, "20261216-100000-11111111", "processing.log"), 50);
        WriteBytes(Path.Combine(outputRoot, "20261216-100000-11111111", "model-output.mkv"), 400);

        WriteBytes(Path.Combine(outputRoot, "20261216-110000-22222222", "enhanced.partial.mkv"), 200);
        WriteBytes(Path.Combine(outputRoot, "20261216-110000-22222222", "processing.log"), 50);

        WriteBytes(Path.Combine(outputRoot, "UserFolder", "keep.txt"), 999);

        WriteBytes(Path.Combine(cacheRoot, "1.2.0", "FrameForge-Setup.exe"), 500);
        WriteBytes(Path.Combine(cacheRoot, "leftover.part"), 100);

        return (outputRoot, libraryRoot, cacheRoot);
    }

    private static void WriteBytes(string path, int length)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[length]);
    }
}
