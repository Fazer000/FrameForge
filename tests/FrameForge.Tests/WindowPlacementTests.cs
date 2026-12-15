// Автоматические проверки сохранения и нормализации положения окна.
using Xunit;

namespace FrameForge.Tests;

/// <summary>Проверяет корректировку положения окна под доступные экраны и сохранение в настройках.</summary>
public sealed class WindowPlacementTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("forge-window-").FullName;

    /// <summary>Проверяет сохранение корректного положения и флага развёрнутости на основном мониторе.</summary>
    [Fact]
    public void KeepsValidPlacementInsidePrimaryScreen()
    {
        ScreenRect[] screens = [new(0, 0, 1920, 1040)];
        var saved = new WindowPlacement(120, 80, 1240, 900, true);

        var actual = WindowPlacementResolver.Normalize(saved, screens, 1050, 760);

        Assert.Equal(saved, actual);
    }

    /// <summary>Проверяет выбор второго монитора, включая отрицательные координаты.</summary>
    [Fact]
    public void PreservesPlacementOnSecondaryMonitor()
    {
        ScreenRect[] screens = [new(0, 0, 1920, 1040), new(-1920, 0, 1920, 1040)];
        var saved = new WindowPlacement(-1700, 50, 1240, 900, false);

        var actual = WindowPlacementResolver.Normalize(saved, screens, 1050, 760);

        Assert.Equal(saved, actual);
    }

    /// <summary>Проверяет возврат на основной экран при отключённом мониторе.</summary>
    [Fact]
    public void FallsBackToPrimaryScreenWhenOffscreen()
    {
        ScreenRect[] screens = [new(0, 0, 1920, 1040)];
        var saved = new WindowPlacement(2500, 100, 1240, 900, false);

        var actual = WindowPlacementResolver.Normalize(saved, screens, 1050, 760);

        Assert.Equal(new WindowPlacement(680, 100, 1240, 900, false), actual);
    }

    /// <summary>Проверяет ограничение размеров по минимуму и границам экрана.</summary>
    [Fact]
    public void ClampsDimensionsToMinAndScreenBounds()
    {
        ScreenRect[] smallScreen = [new(0, 0, 1000, 700)];
        var oversized = new WindowPlacement(-50, -30, 1600, 1200, false);

        var clampedOversized = WindowPlacementResolver.Normalize(oversized, smallScreen, 1050, 760);
        Assert.Equal(new WindowPlacement(0, 0, 1000, 700, false), clampedOversized);

        ScreenRect[] fullHd = [new(0, 0, 1920, 1040)];
        var undersized = new WindowPlacement(100, 100, 400, 300, false);

        var clampedUndersized = WindowPlacementResolver.Normalize(undersized, fullHd, 1050, 760);
        Assert.Equal(new WindowPlacement(100, 100, 1050, 760, false), clampedUndersized);
    }

    /// <summary>Проверяет отклонение некорректных координат, размеров и пустого списка экранов.</summary>
    [Fact]
    public void ReturnsNullForInvalidInputs()
    {
        ScreenRect[] screens = [new(0, 0, 1920, 1040)];

        Assert.Null(WindowPlacementResolver.Normalize(null, screens, 1050, 760));
        Assert.Null(WindowPlacementResolver.Normalize(new(0, 0, 1200, 800, false), [], 1050, 760));
        Assert.Null(WindowPlacementResolver.Normalize(new(double.NaN, 0, 1200, 800, false), screens, 1050, 760));
        Assert.Null(WindowPlacementResolver.Normalize(new(0, double.PositiveInfinity, 1200, 800, false), screens, 1050, 760));
        Assert.Null(WindowPlacementResolver.Normalize(new(0, 0, 0, 800, false), screens, 1050, 760));
        Assert.Null(WindowPlacementResolver.Normalize(new(0, 0, 1200, -10, false), screens, 1050, 760));
        Assert.Null(WindowPlacementResolver.Normalize(new(0, 0, 1200, 800, false), [new(0, 0, 0, 0)], 1050, 760));
    }

    /// <summary>Проверяет сохранение и загрузку положения окна через WorkspaceStore.</summary>
    [Fact]
    public void PersistsWindowPlacementInWorkspaceStore()
    {
        var store = new WorkspaceStore(directory);
        var placement = new WindowPlacement(140, 90, 1360, 880, true);
        store.Save(new WorkspaceState
        {
            Settings = new UserSettings { WindowPlacement = placement }
        });

        var loaded = store.Load();
        Assert.Equal(placement, loaded.Settings.WindowPlacement);
    }

    /// <summary>Удаляет временный каталог теста.</summary>
    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }
}
