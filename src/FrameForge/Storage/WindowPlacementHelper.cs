// Получение рабочих областей мониторов и применение положения окна WPF.
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace FrameForge;

/// <summary>Применяет и считывает положение главного окна WPF с учётом всех мониторов.</summary>
internal static class WindowPlacementHelper
{
    private const uint MonitorPrimaryFlag = 1;

    /// <summary>Восстанавливает размер, положение и состояние развёрнутости окна.</summary>
    public static void Apply(Window window, WindowPlacement? saved)
    {
        var workAreas = GetWorkAreas(window);
        var normalized = WindowPlacementResolver.Normalize(saved, workAreas, window.MinWidth, window.MinHeight);
        if (normalized == null)
            return;

        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = normalized.Left;
        window.Top = normalized.Top;
        window.Width = normalized.Width;
        window.Height = normalized.Height;

        if (!normalized.IsMaximized)
            return;

        EventHandler? onSourceInitialized = null;
        onSourceInitialized = (_, _) =>
        {
            window.SourceInitialized -= onSourceInitialized;
            window.WindowState = WindowState.Maximized;
        };
        window.SourceInitialized += onSourceInitialized;
    }

    /// <summary>Считывает текущее положение окна для сохранения в настройках.</summary>
    public static WindowPlacement? Capture(Window window, WindowState lastNonMinimizedState, WindowPlacement? fallback)
    {
        if (window.WindowState == WindowState.Normal)
        {
            if (!double.IsFinite(window.Left) || !double.IsFinite(window.Top) || window.Width <= 0 || window.Height <= 0)
                return fallback;

            return new WindowPlacement(window.Left, window.Top, window.Width, window.Height, false);
        }

        var bounds = window.RestoreBounds;
        if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
            return fallback;

        var isMaximized = window.WindowState == WindowState.Maximized ||
            (window.WindowState == WindowState.Minimized && lastNonMinimizedState == WindowState.Maximized);
        return new WindowPlacement(bounds.Left, bounds.Top, bounds.Width, bounds.Height, isMaximized);
    }

    /// <summary>Возвращает рабочие области всех мониторов в логических единицах WPF, начиная с основного.</summary>
    private static List<ScreenRect> GetWorkAreas(Visual visual)
    {
        var dpi = VisualTreeHelper.GetDpi(visual);
        var scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        var scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
        var areas = new List<ScreenRect>();

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr _, ref Rect _, IntPtr _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref info))
                return true;

            var rect = new ScreenRect(
                info.Work.Left / scaleX,
                info.Work.Top / scaleY,
                (info.Work.Right - info.Work.Left) / scaleX,
                (info.Work.Bottom - info.Work.Top) / scaleY);

            if ((info.Flags & MonitorPrimaryFlag) != 0)
                areas.Insert(0, rect);
            else
                areas.Add(rect);

            return true;
        }, IntPtr.Zero);

        if (areas.Count == 0)
        {
            var primary = SystemParameters.WorkArea;
            areas.Add(new ScreenRect(primary.Left, primary.Top, primary.Width, primary.Height));
        }

        return areas;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref Rect rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }
}
