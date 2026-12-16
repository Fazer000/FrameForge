// Хранение и нормализация положения и размера главного окна.
namespace FrameForge;

/// <summary>Хранит положение, размер и состояние развёрнутости окна.</summary>
public sealed record WindowPlacement(
    double Left,
    double Top,
    double Width,
    double Height,
    bool IsMaximized);

/// <summary>Описывает рабочую область монитора в логических единицах.</summary>
public readonly record struct ScreenRect(
    double Left,
    double Top,
    double Width,
    double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
}

/// <summary>Проверяет и корректирует сохранённое положение окна под доступные экраны.</summary>
public static class WindowPlacementResolver
{
    private const double MinVisibleWidth = 100;
    private const double MinVisibleHeight = 60;

    /// <summary>Возвращает скорректированное положение окна или null, если данные некорректны.</summary>
    public static WindowPlacement? Normalize(
        WindowPlacement? saved,
        IReadOnlyList<ScreenRect> workAreas,
        double minWidth,
        double minHeight)
    {
        if (saved == null || workAreas == null || workAreas.Count == 0)
            return null;

        if (!IsValid(saved))
            return null;

        var screen = SelectScreen(saved, workAreas);
        if (screen.Width <= 0 || screen.Height <= 0)
            return null;

        var effectiveMinWidth = Math.Min(Math.Max(0, minWidth), screen.Width);
        var effectiveMinHeight = Math.Min(Math.Max(0, minHeight), screen.Height);
        var width = Math.Clamp(saved.Width, effectiveMinWidth, screen.Width);
        var height = Math.Clamp(saved.Height, effectiveMinHeight, screen.Height);

        var maxLeft = screen.Right - width;
        var maxTop = screen.Bottom - height;
        var left = Math.Clamp(saved.Left, screen.Left, maxLeft);
        var top = Math.Clamp(saved.Top, screen.Top, maxTop);

        return new WindowPlacement(left, top, width, height, saved.IsMaximized);
    }

    /// <summary>Проверяет корректность координат и размеров окна.</summary>
    private static bool IsValid(WindowPlacement placement) =>
        double.IsFinite(placement.Left) &&
        double.IsFinite(placement.Top) &&
        double.IsFinite(placement.Width) &&
        double.IsFinite(placement.Height) &&
        placement.Width > 0 &&
        placement.Height > 0;

    /// <summary>Выбирает монитор с наибольшей площадью пересечения или основной экран.</summary>
    private static ScreenRect SelectScreen(WindowPlacement saved, IReadOnlyList<ScreenRect> workAreas)
    {
        var savedRight = saved.Left + saved.Width;
        var savedBottom = saved.Top + saved.Height;
        var bestScreen = workAreas[0];
        var bestArea = 0.0;

        foreach (var screen in workAreas)
        {
            if (screen.Width <= 0 || screen.Height <= 0)
                continue;

            var overlapWidth = Math.Min(savedRight, screen.Right) - Math.Max(saved.Left, screen.Left);
            var overlapHeight = Math.Min(savedBottom, screen.Bottom) - Math.Max(saved.Top, screen.Top);
            if (overlapWidth < MinVisibleWidth || overlapHeight < MinVisibleHeight)
                continue;

            var area = overlapWidth * overlapHeight;
            if (area > bestArea)
            {
                bestArea = area;
                bestScreen = screen;
            }
        }

        return bestScreen;
    }
}
