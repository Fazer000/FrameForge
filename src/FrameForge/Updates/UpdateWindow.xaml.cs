// Диалог карточки релиза и загрузки установщика.
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;

namespace FrameForge;

/// <summary>Показывает описание нового релиза и управляет загрузкой установщика.</summary>
public partial class UpdateWindow : Window
{
    private readonly GitHubUpdateService updateService;
    private readonly ReleaseInfo release;
    private readonly Func<bool> isQueueRunning;
    private CancellationTokenSource? downloadCancellation;

    /// <summary>Путь к скачанному установщику после успешной загрузки.</summary>
    public string? DownloadedInstallerPath { get; private set; }

    /// <summary>Создаёт диалог обновления для указанного релиза.</summary>
    public UpdateWindow(
        GitHubUpdateService updateService,
        ReleaseInfo release,
        Version currentVersion,
        Func<bool> isQueueRunning)
    {
        InitializeComponent();
        this.updateService = updateService;
        this.release = release;
        this.isQueueRunning = isQueueRunning;

        var dateSuffix = release.PublishedAt is { } published
            ? $" · {published.ToLocalTime():dd.MM.yyyy}"
            : "";
        VersionsText.Text = $"Установлена: {UpdateVersion.Format(currentVersion)} → Новая: {UpdateVersion.Format(release.Version)}{dateSuffix}";
        ReleaseNotesBox.Text = string.IsNullOrWhiteSpace(release.Body)
            ? "Описание изменений не указано."
            : release.Body;

        if (string.IsNullOrWhiteSpace(release.InstallerUrl))
        {
            InstallButton.IsEnabled = false;
            HintText.Text = "В этом релизе нет файла FrameForge-Setup.exe. Скачайте обновление со страницы релиза.";
        }
    }

    /// <summary>Открывает страницу релиза на GitHub и закрывает окно.</summary>
    private void OpenRelease(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(release.ReleaseUrl) { UseShellExecute = true });
            DialogResult = false;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Не удалось открыть страницу релиза: " + ex.Message, Title);
        }
    }

    /// <summary>Запускает загрузку установщика обновления.</summary>
    private async void InstallUpdate(object sender, RoutedEventArgs e)
    {
        if (downloadCancellation != null)
            return;

        if (isQueueRunning())
        {
            MessageBox.Show(this, "Дождитесь завершения или остановите очередь обработки перед установкой обновления.", Title);
            return;
        }

        downloadCancellation = new CancellationTokenSource();
        InstallButton.IsEnabled = false;
        InstallButton.Content = "Загрузка…";
        CloseButton.Content = "Отмена";
        HintText.Visibility = Visibility.Collapsed;
        DownloadPanel.Visibility = Visibility.Visible;
        DownloadProgressBar.IsIndeterminate = true;
        DownloadPercentText.Text = "";

        var downloadRoot = Path.Combine(Path.GetTempPath(), "FrameForge", "Updates");
        var progress = new Progress<DownloadProgress>(ReportProgress);

        try
        {
            DownloadedInstallerPath = await updateService.DownloadInstallerAsync(
                release, downloadRoot, progress, downloadCancellation.Token);
            downloadCancellation.Dispose();
            downloadCancellation = null;
            DialogResult = true;
            Close();
        }
        catch (OperationCanceledException)
        {
            ResetDownloadState();
        }
        catch (Exception ex)
        {
            ResetDownloadState();
            MessageBox.Show(this, "Не удалось скачать обновление: " + ex.Message, Title);
        }
    }

    /// <summary>Обновляет полосу прогресса и объём загруженных данных.</summary>
    private void ReportProgress(DownloadProgress progress)
    {
        if (progress.Percent is { } percent)
        {
            DownloadProgressBar.IsIndeterminate = false;
            DownloadProgressBar.Value = percent;
            DownloadPercentText.Text = $"{Math.Floor(percent):0} % ({FormatMegabytes(progress.BytesReceived)} / {FormatMegabytes(progress.TotalBytes!.Value)} МБ)";
        }
        else
        {
            DownloadProgressBar.IsIndeterminate = true;
            DownloadPercentText.Text = $"{FormatMegabytes(progress.BytesReceived)} МБ";
        }
    }

    /// <summary>Отменяет активную загрузку или закрывает окно.</summary>
    private void CloseOrCancel(object sender, RoutedEventArgs e)
    {
        if (downloadCancellation != null)
        {
            downloadCancellation.Cancel();
            return;
        }

        DialogResult = false;
        Close();
    }

    /// <summary>Отменяет загрузку при закрытии окна крестиком.</summary>
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        downloadCancellation?.Cancel();
    }

    /// <summary>Возвращает элементы окна в исходное состояние после отмены или сбоя загрузки.</summary>
    private void ResetDownloadState()
    {
        downloadCancellation?.Dispose();
        downloadCancellation = null;
        DownloadPanel.Visibility = Visibility.Collapsed;
        HintText.Visibility = Visibility.Visible;
        InstallButton.IsEnabled = !string.IsNullOrWhiteSpace(release.InstallerUrl);
        InstallButton.Content = "Обновить";
        CloseButton.Content = "Позже";
    }

    /// <summary>Форматирует объём данных в мегабайтах.</summary>
    private static string FormatMegabytes(long bytes) =>
        (bytes / (1024.0 * 1024.0)).ToString("F1", CultureInfo.GetCultureInfo("ru-RU"));
}
