// Сканирование и безопасная очистка папки результатов, рабочих файлов AnimeLib и кэша обновлений.
using System.Globalization;
using System.Text.RegularExpressions;

namespace FrameForge;

/// <summary>Хранит статистику файлов одной категории очистки.</summary>
public sealed record CleanupCategorySummary(int ItemCount, long TotalBytes);

/// <summary>Хранит непересекающиеся категории файлов в папке результатов.</summary>
public sealed record OutputScanResult(
    CleanupCategorySummary Temporary,
    CleanupCategorySummary Completed);

/// <summary>Содержит итог выполнения очистки.</summary>
public sealed record CleanupExecutionResult(
    int DeletedFiles,
    int DeletedDirectories,
    long FreedBytes,
    IReadOnlyList<string> Errors);

/// <summary>Находит и удаляет рабочие файлы заданий, временные артефакты и кэш обновлений.</summary>
public static partial class CleanupService
{
    private static readonly HashSet<string> TemporaryFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "model-output.mkv",
        "reference.mkv",
        "enhanced.partial.mkv",
        "publish.mp4"
    };

    /// <summary>Проверяет, соответствует ли имя каталога формату папки задания Frame Forge.</summary>
    public static bool IsJobDirectoryName(string? name) =>
        !string.IsNullOrEmpty(name) && JobDirectoryPattern().IsMatch(name);

    /// <summary>Подсчитывает непересекающиеся объёмы временных файлов и готовых результатов в папке результатов.</summary>
    public static OutputScanResult ScanOutput(string? outputRoot)
    {
        if (!IsSafeExistingDirectory(outputRoot))
            return new OutputScanResult(new(0, 0), new(0, 0));

        int tempCount = 0, completedCount = 0;
        long tempBytes = 0, completedBytes = 0;

        foreach (var dir in EnumerateJobDirectories(outputRoot!))
        {
            if (!File.Exists(Path.Combine(dir, "enhanced.mkv")))
            {
                var (files, size) = MeasureDirectory(dir);
                tempCount += files;
                tempBytes += size;
                continue;
            }

            foreach (var file in SafeEnumerateFiles(dir))
            {
                var size = SafeFileLength(file);
                if (TemporaryFileNames.Contains(Path.GetFileName(file)))
                {
                    tempCount++;
                    tempBytes += size;
                }
                else
                {
                    completedCount++;
                    completedBytes += size;
                }
            }

            foreach (var subDir in SafeEnumerateDirectories(dir))
            {
                var (files, size) = MeasureDirectory(subDir);
                completedCount += files;
                completedBytes += size;
            }
        }

        return new OutputScanResult(new(tempCount, tempBytes), new(completedCount, completedBytes));
    }

    /// <summary>Подсчитывает количество и объём рабочих файлов заданий в .frameforge\jobs.</summary>
    public static CleanupCategorySummary ScanAnimeLibWork(string? libraryRoot)
    {
        var jobsRoot = GetAnimeLibJobsRoot(libraryRoot);
        if (!IsSafeExistingDirectory(jobsRoot))
            return new CleanupCategorySummary(0, 0);

        var count = 0;
        long bytes = 0;
        foreach (var dir in EnumerateJobDirectories(jobsRoot!))
        {
            var (files, size) = MeasureDirectory(dir);
            count += files;
            bytes += size;
        }

        return new CleanupCategorySummary(count, bytes);
    }

    /// <summary>Удаляет выбранные категории файлов из папки результатов.</summary>
    public static CleanupExecutionResult CleanOutput(string? outputRoot, bool deleteTemporary, bool deleteCompleted)
    {
        var state = new DeletionState();
        if ((!deleteTemporary && !deleteCompleted) || !IsSafeExistingDirectory(outputRoot))
            return state.ToResult();

        foreach (var dir in EnumerateJobDirectories(outputRoot!))
        {
            if (deleteTemporary && deleteCompleted)
            {
                DeleteDirectoryRecursive(dir, state);
                continue;
            }

            var hasEnhanced = File.Exists(Path.Combine(dir, "enhanced.mkv"));
            if (!hasEnhanced)
            {
                if (deleteTemporary)
                    DeleteDirectoryRecursive(dir, state);
                continue;
            }

            foreach (var file in SafeEnumerateFiles(dir))
            {
                var isTemp = TemporaryFileNames.Contains(Path.GetFileName(file));
                if ((isTemp && deleteTemporary) || (!isTemp && deleteCompleted))
                    DeleteFile(file, state);
            }

            if (deleteCompleted)
            {
                foreach (var subDir in SafeEnumerateDirectories(dir))
                    DeleteDirectoryRecursive(subDir, state);
            }

            TryDeleteIfEmpty(dir, state);
        }

        return state.ToResult();
    }

    /// <summary>Удаляет рабочие папки заданий из .frameforge\jobs, не затрагивая маркеры и оригиналы.</summary>
    public static CleanupExecutionResult CleanAnimeLibWork(string? libraryRoot)
    {
        var state = new DeletionState();
        var jobsRoot = GetAnimeLibJobsRoot(libraryRoot);
        if (!IsSafeExistingDirectory(jobsRoot))
            return state.ToResult();

        foreach (var dir in EnumerateJobDirectories(jobsRoot!))
            DeleteDirectoryRecursive(dir, state);

        return state.ToResult();
    }

    /// <summary>Удаляет скачанные установщики и временные файлы кэша обновлений.</summary>
    public static CleanupExecutionResult CleanUpdateCache(string? updateCacheRoot)
    {
        var state = new DeletionState();
        if (!IsSafeExistingDirectory(updateCacheRoot))
            return state.ToResult();

        foreach (var file in SafeEnumerateFiles(updateCacheRoot!))
            DeleteFile(file, state);

        foreach (var dir in SafeEnumerateDirectories(updateCacheRoot!))
            DeleteDirectoryRecursive(dir, state);

        return state.ToResult();
    }

    /// <summary>Форматирует размер в байтах в удобный для чтения вид.</summary>
    public static string FormatSize(long bytes)
    {
        var culture = CultureInfo.GetCultureInfo("ru-RU");
        if (bytes < 1024) return $"{bytes} Б";
        if (bytes < 1024 * 1024) return $"{(bytes / 1024.0).ToString("F1", culture)} КБ";
        if (bytes < 1024L * 1024 * 1024) return $"{(bytes / (1024.0 * 1024.0)).ToString("F1", culture)} МБ";
        return $"{(bytes / (1024.0 * 1024.0 * 1024.0)).ToString("F2", culture)} ГБ";
    }

    /// <summary>Возвращает путь к папке рабочих заданий AnimeLib.</summary>
    private static string? GetAnimeLibJobsRoot(string? libraryRoot) =>
        string.IsNullOrWhiteSpace(libraryRoot) ? null : Path.Combine(libraryRoot, ".frameforge", "jobs");

    /// <summary>Рекурсивно удаляет каталог и его содержимое без перехода по ссылкам.</summary>
    private static void DeleteDirectoryRecursive(string directory, DeletionState state)
    {
        if (IsReparsePoint(directory))
            return;

        foreach (var file in SafeEnumerateFiles(directory))
            DeleteFile(file, state);

        foreach (var subDir in SafeEnumerateDirectories(directory))
            DeleteDirectoryRecursive(subDir, state);

        try
        {
            Directory.Delete(directory, recursive: false);
            state.DeletedDirectories++;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            state.Errors.Add($"{directory}: {ex.Message}");
        }
    }

    /// <summary>Удаляет каталог, если в нём не осталось файлов и подпапок.</summary>
    private static void TryDeleteIfEmpty(string directory, DeletionState state)
    {
        try
        {
            if (Directory.EnumerateFileSystemEntries(directory).Any())
                return;

            Directory.Delete(directory, recursive: false);
            state.DeletedDirectories++;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Удаляет один файл и учитывает освобождённый объём.</summary>
    private static void DeleteFile(string path, DeletionState state)
    {
        var size = SafeFileLength(path);
        try
        {
            File.Delete(path);
            state.DeletedFiles++;
            state.FreedBytes += size;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            state.Errors.Add($"{path}: {ex.Message}");
        }
    }

    /// <summary>Возвращает безопасные подкаталоги, соответствующие формату папки задания.</summary>
    private static IEnumerable<string> EnumerateJobDirectories(string root) =>
        SafeEnumerateDirectories(root)
            .Where(dir => !IsReparsePoint(dir) && IsJobDirectoryName(Path.GetFileName(dir)));

    /// <summary>Рекурсивно подсчитывает количество файлов и суммарный размер каталога.</summary>
    private static (int Files, long Bytes) MeasureDirectory(string directory)
    {
        if (IsReparsePoint(directory))
            return (0, 0);

        var count = 0;
        long bytes = 0;
        foreach (var file in SafeEnumerateFiles(directory))
        {
            count++;
            bytes += SafeFileLength(file);
        }

        foreach (var subDir in SafeEnumerateDirectories(directory))
        {
            var (subFiles, subBytes) = MeasureDirectory(subDir);
            count += subFiles;
            bytes += subBytes;
        }

        return (count, bytes);
    }

    /// <summary>Проверяет, что каталог существует и не является перенаправлением.</summary>
    private static bool IsSafeExistingDirectory(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Directory.Exists(path) && !IsReparsePoint(path);

    /// <summary>Проверяет наличие атрибута ReparsePoint у пути.</summary>
    private static bool IsReparsePoint(string path)
    {
        try { return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>Безопасно перечисляет файлы в каталоге.</summary>
    private static IEnumerable<string> SafeEnumerateFiles(string directory)
    {
        try { return Directory.EnumerateFiles(directory).ToArray(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Безопасно перечисляет подкаталоги в каталоге.</summary>
    private static IEnumerable<string> SafeEnumerateDirectories(string directory)
    {
        try { return Directory.EnumerateDirectories(directory).ToArray(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Безопасно возвращает размер файла в байтах.</summary>
    private static long SafeFileLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>Регулярное выражение имени папки задания.</summary>
    [GeneratedRegex(@"^\d{8}-\d{6}-[0-9a-fA-F]{8}$", RegexOptions.CultureInvariant)]
    private static partial Regex JobDirectoryPattern();

    /// <summary>Накапливает статистику и ошибки в процессе удаления.</summary>
    private sealed class DeletionState
    {
        public int DeletedFiles;
        public int DeletedDirectories;
        public long FreedBytes;
        public List<string> Errors { get; } = [];

        /// <summary>Формирует итоговый отчёт очистки.</summary>
        public CleanupExecutionResult ToResult() =>
            new(DeletedFiles, DeletedDirectories, FreedBytes, Errors);
    }
}
