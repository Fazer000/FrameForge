// Модели данных для проверки и загрузки обновлений.
namespace FrameForge;

/// <summary>Описывает релиз приложения на GitHub.</summary>
public sealed record ReleaseInfo(
    Version Version,
    string Tag,
    string Name,
    string Body,
    string ReleaseUrl,
    string? InstallerUrl,
    string? InstallerFileName,
    long? InstallerSize,
    DateTimeOffset? PublishedAt);

/// <summary>Содержит результат проверки наличия обновлений.</summary>
public sealed record UpdateCheckResult(
    bool IsUpdateAvailable,
    ReleaseInfo? Release,
    Version CurrentVersion);

/// <summary>Передаёт прогресс загрузки файла установщика.</summary>
public sealed record DownloadProgress(long BytesReceived, long? TotalBytes)
{
    /// <summary>Возвращает процент загрузки или null при неизвестном размере.</summary>
    public double? Percent => TotalBytes is > 0
        ? Math.Clamp(BytesReceived * 100.0 / TotalBytes.Value, 0, 100)
        : null;
}
