// Разбор, сравнение версий и расчёт паузы между проверками обновлений.
namespace FrameForge;

/// <summary>Сравнивает версии приложения и рассчитывает интервал повторной проверки.</summary>
public static class UpdateVersion
{
    /// <summary>Интервал скрытия кнопки проверки после подтверждения актуальной версии.</summary>
    public static readonly TimeSpan CheckCooldown = TimeSpan.FromHours(6);

    /// <summary>Пытается разобрать строку версии с необязательным префиксом v и метаданными.</summary>
    public static bool TryParse(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var text = raw.Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
            text = text[1..];

        var separatorIndex = text.IndexOfAny(['-', '+']);
        if (separatorIndex >= 0)
            text = text[..separatorIndex];

        if (!Version.TryParse(text, out var parsed))
            return false;

        version = Normalize(parsed);
        return true;
    }

    /// <summary>Разбирает строку версии или возвращает 0.0.0 при некорректном значении.</summary>
    public static Version ParseOrZero(string? raw) =>
        TryParse(raw, out var version) ? version : new Version(0, 0, 0, 0);

    /// <summary>Проверяет, является ли версия кандидата новее текущей.</summary>
    public static bool IsNewer(Version candidate, Version current) =>
        Normalize(candidate) > Normalize(current);

    /// <summary>Форматирует версию для отображения пользователю.</summary>
    public static string Format(Version version)
    {
        var normalized = Normalize(version);
        return normalized.Revision > 0
            ? $"{normalized.Major}.{normalized.Minor}.{normalized.Build}.{normalized.Revision}"
            : $"{normalized.Major}.{normalized.Minor}.{normalized.Build}";
    }

    /// <summary>Проверяет, активна ли шестичасовая пауза после последней проверки.</summary>
    public static bool IsCheckCooldownActive(DateTimeOffset? lastCheckUtc, DateTimeOffset nowUtc) =>
        RemainingCooldown(lastCheckUtc, nowUtc) is not null;

    /// <summary>Возвращает остаток времени до повторного показа кнопки проверки.</summary>
    public static TimeSpan? RemainingCooldown(DateTimeOffset? lastCheckUtc, DateTimeOffset nowUtc)
    {
        if (lastCheckUtc is not { } last)
            return null;

        var elapsed = nowUtc - last;
        if (elapsed < TimeSpan.Zero || elapsed >= CheckCooldown)
            return null;

        return CheckCooldown - elapsed;
    }

    /// <summary>Приводит версию к четырём неотрицательным компонентам.</summary>
    private static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));
}
