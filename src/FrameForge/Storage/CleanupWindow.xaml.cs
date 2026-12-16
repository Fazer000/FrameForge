// Единый диалог очистки папки результатов и рабочих файлов AnimeLib.
using System.Windows;

namespace FrameForge;

/// <summary>Показывает объём файлов выбранного каталога и выполняет очистку в едином стиле.</summary>
public partial class CleanupWindow : Window
{
    private readonly bool isAnimeLibMode;
    private readonly string targetRoot;
    private CleanupCategorySummary primarySummary = new(0, 0);
    private CleanupCategorySummary secondarySummary = new(0, 0);
    private bool busy;

    /// <summary>Возвращает итог выполненной очистки.</summary>
    public CleanupExecutionResult? Result { get; private set; }

    /// <summary>Инициализирует диалог очистки в выбранном режиме.</summary>
    private CleanupWindow(bool isAnimeLibMode, string targetRoot)
    {
        InitializeComponent();
        this.isAnimeLibMode = isAnimeLibMode;
        this.targetRoot = targetRoot;

        if (isAnimeLibMode)
        {
            Title = "Очистка библиотеки AnimeLib";
            HeadingText.Text = "Очистка библиотеки AnimeLib";
            SubtitleText.Text = "Маркеры улучшенных серий (FF) и оригиналы не затрагиваются.";
            PrimaryCheck.Content = "Рабочие файлы заданий";
            PrimaryHintText.Text = @"Папки заданий внутри .frameforge\jobs";
            SecondaryOptionRow.Visibility = Visibility.Collapsed;
        }
        else
        {
            Title = "Очистка папки результатов";
            HeadingText.Text = "Очистка папки результатов";
            SubtitleText.Text = "Выберите категории для удаления. Посторонние файлы и папки пользователя не затрагиваются.";
            PrimaryCheck.Content = "Временные и незавершённые файлы";
            PrimaryHintText.Text = "Промежуточные файлы и прерванные задания";
            SecondaryCheck.Content = "Готовые результаты";
            SecondaryHintText.Text = "Улучшенные видео enhanced.mkv, журналы и отчёты";
        }
    }

    /// <summary>Создаёт диалог очистки для папки результатов обработки.</summary>
    public static CleanupWindow ForOutput(string outputRoot) => new(false, outputRoot);

    /// <summary>Создаёт диалог очистки для рабочих файлов библиотеки AnimeLib.</summary>
    public static CleanupWindow ForAnimeLib(string libraryRoot) => new(true, libraryRoot);

    /// <summary>Запускает фоновый подсчёт объёма файлов при открытии окна.</summary>
    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        busy = true;
        try
        {
            if (isAnimeLibMode)
            {
                primarySummary = await Task.Run(() => CleanupService.ScanAnimeLibWork(targetRoot));
                secondarySummary = new(0, 0);
            }
            else
            {
                var scan = await Task.Run(() => CleanupService.ScanOutput(targetRoot));
                primarySummary = scan.Temporary;
                secondarySummary = scan.Completed;
            }

            PopulateSummary();
            LoadingPanel.Visibility = Visibility.Collapsed;
            OptionsPanel.Visibility = Visibility.Visible;
        }
        finally
        {
            busy = false;
            UpdateTotal();
        }
    }

    /// <summary>Заполняет размеры и доступность флажков по результатам сканирования.</summary>
    private void PopulateSummary()
    {
        PrimarySizeText.Text = CleanupService.FormatSize(primarySummary.TotalBytes);
        PrimaryCheck.IsEnabled = primarySummary.ItemCount > 0;
        PrimaryCheck.IsChecked = primarySummary.ItemCount > 0;

        if (!isAnimeLibMode)
        {
            SecondarySizeText.Text = CleanupService.FormatSize(secondarySummary.TotalBytes);
            SecondaryCheck.IsEnabled = secondarySummary.ItemCount > 0;
            SecondaryCheck.IsChecked = false;
        }
    }

    /// <summary>Пересчитывает итоговый объём при изменении выбора.</summary>
    private void OptionChanged(object sender, RoutedEventArgs e) => UpdateTotal();

    /// <summary>Обновляет текст освобождаемого объёма и доступность кнопки очистки.</summary>
    private void UpdateTotal()
    {
        long bytes = 0;
        var hasItems = false;

        if (PrimaryCheck.IsChecked == true && primarySummary.ItemCount > 0)
        {
            bytes += primarySummary.TotalBytes;
            hasItems = true;
        }
        if (!isAnimeLibMode && SecondaryCheck.IsChecked == true && secondarySummary.ItemCount > 0)
        {
            bytes += secondarySummary.TotalBytes;
            hasItems = true;
        }

        TotalText.Text = hasItems
            ? $"Будет освобождено: {CleanupService.FormatSize(bytes)}"
            : "Нет файлов для удаления";
        CleanButton.IsEnabled = !busy && hasItems;
    }

    /// <summary>Выполняет удаление выбранных категорий файлов.</summary>
    private async void ExecuteCleanup(object sender, RoutedEventArgs e)
    {
        if (busy) return;

        var deletePrimary = PrimaryCheck.IsChecked == true;
        var deleteSecondary = !isAnimeLibMode && SecondaryCheck.IsChecked == true;
        if (!deletePrimary && !deleteSecondary) return;

        busy = true;
        OptionsPanel.Visibility = Visibility.Collapsed;
        ProgressText.Text = "Удаление выбранных файлов…";
        LoadingPanel.Visibility = Visibility.Visible;
        CleanButton.IsEnabled = false;
        CancelButton.IsEnabled = false;

        try
        {
            Result = isAnimeLibMode
                ? await Task.Run(() => CleanupService.CleanAnimeLibWork(targetRoot))
                : await Task.Run(() => CleanupService.CleanOutput(targetRoot, deletePrimary, deleteSecondary));
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Ошибка очистки: " + ex.Message, Title);
            DialogResult = false;
            Close();
        }
    }
}
