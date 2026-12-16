// Главное окно Frame Forge.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
namespace FrameForge;

/// <summary>Отображает настройки и очередь обработки.</summary>
public partial class MainWindow : Window
{
    public ObservableCollection<QueueJob> Jobs { get; } = [];
    private CancellationTokenSource? cancellation;
    private bool ready, closeAfterStop;

    private static readonly HttpClient updateHttpClient = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly GitHubUpdateService updateService = new(updateHttpClient);
    private readonly DispatcherTimer updateCooldownTimer = new();
    private CancellationTokenSource? updateCheckCancellation;
    private ReleaseInfo? availableRelease;
    private Version currentAppVersion = new(0, 0, 0, 0);
    private DateTimeOffset? lastUpdateCheckUtc;
    private WindowState lastNonMinimizedState = WindowState.Normal;
    private bool checkingUpdates;

    private readonly WorkspaceStore store;
    private readonly string toolsDirectory = Path.Combine(FindRoot(), "tools");
    private WorkspaceState state;
    private readonly ProcessingQueue queue = new(new Video2XProcessor(), LibraryIntegration.PublishAsync);
    /// <summary>Отображает настройки и очередь обработки.</summary>
    public MainWindow()
    {
        InitializeComponent();
        var version = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        VersionText.Text = version?.Split('+', 2)[0] ?? "";
        currentAppVersion = UpdateVersion.ParseOrZero(VersionText.Text);
        updateCooldownTimer.Tick += (_, _) => OnUpdateCooldownElapsed();
        store = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FrameForge"));
        try { state = store.Load(); }
        catch (Exception ex) { MessageBox.Show(ex.Message); state = new(); Application.Current.Shutdown(); return; }
        foreach (var job in state.Jobs) Jobs.Add(job);
        DataContext = this;
        var settings = state.Settings;
        lastUpdateCheckUtc = settings.LastUpdateCheckUtc;
        WindowPlacementHelper.Apply(this, settings.WindowPlacement);
        lastNonMinimizedState = settings.WindowPlacement?.IsMaximized == true ? WindowState.Maximized : WindowState.Normal;
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized)
                lastNonMinimizedState = WindowState;
        };
        OutputPath.Text = settings.OutputPath;
        LibraryPath.Text = settings.LibraryPath;
        if (string.IsNullOrEmpty(LibraryPath.Text)) try
            { using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "animelib-desktop", "offline-settings.json"))); LibraryPath.Text = config.RootElement.GetProperty("downloadsPath").GetString(); }
            catch (Exception ex) when (ex is IOException or JsonException) { }
        var defaultProfile = ProcessingProfile.All[Math.Clamp(settings.ProfileIndex, 0, ProcessingProfile.All.Length - 1)];
        var encodingCrf = settings.EncodingCrf is 16 or 20 ? settings.EncodingCrf : 22;
        NewJobSettings.LoadValues(defaultProfile, settings.Width, settings.Height, encodingCrf,
            settings.FullVideo, settings.KeepTemporary);
        ready = true; Log("Очередь: " + store.DirectoryPath + ". Прерванные задания повторяются с начала вручную.");
    }
    /// <summary>Находит корневую папку решения.</summary>
    private static string FindRoot() { for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent) if (File.Exists(Path.Combine(d.FullName, "frame-forge.sln"))) return d.FullName; return AppContext.BaseDirectory; }
    /// <summary>Находит исполняемый файл инструмента.</summary>
    private static string Discover(string current, string root, string name)
    {
        var folder = name == "video2x.exe" ? "video2x" : "ffmpeg";
        var bundled = Path.Combine(AppContext.BaseDirectory, "tools", folder, name);
        if (File.Exists(bundled)) return bundled;
        if (File.Exists(current)) return current;
        return Directory.Exists(root)
            ? Directory.EnumerateFiles(root, name, SearchOption.AllDirectories).FirstOrDefault() ?? ""
            : "";
    }
    /// <summary>Сохраняет настройки и задания окна.</summary>
    private void Save()
    {
        state.Settings = new()
        {
            OutputPath = OutputPath.Text,
            Video2X = state.Settings.Video2X,
            FFmpeg = state.Settings.FFmpeg,
            FFprobe = state.Settings.FFprobe,
            LibraryPath = LibraryPath.Text,
            ProfileIndex = Array.IndexOf(ProcessingProfile.All, NewJobSettings.Profile),
            Width = int.TryParse(NewJobSettings.WidthText, out var w) ? w : 1920,
            Height = int.TryParse(NewJobSettings.HeightText, out var h) ? h : 1080,
            FullVideo = NewJobSettings.FullVideo,
            EncodingCrf = NewJobSettings.EncodingCrf,
            KeepTemporary = NewJobSettings.KeepTemporaryFiles,
            LastUpdateCheckUtc = lastUpdateCheckUtc,
            WindowPlacement = WindowPlacementHelper.Capture(this, lastNonMinimizedState, state.Settings.WindowPlacement)
        };
        state.Jobs = Jobs.ToList(); store.Save(state);
    }
    /// <summary>Собирает параметры нового задания.</summary>
    private ProcessingRequest Request(string input, LibraryVideo? library = null)
    {
        var (w, h) = NewJobSettings.ReadSize();
        var full = library != null || NewJobSettings.FullVideo;
        var (start, duration) = NewJobSettings.ReadRange(full);
        var settings = state.Settings;
        var video2x = Discover(settings.Video2X, toolsDirectory, "video2x.exe");
        var ffmpeg = Discover(settings.FFmpeg, toolsDirectory, "ffmpeg.exe");
        var ffprobe = Discover(settings.FFprobe, toolsDirectory, "ffprobe.exe");
        (string Name, string Path)[] tools = [("video2x.exe", video2x), ("ffmpeg.exe", ffmpeg), ("ffprobe.exe", ffprobe)];
        var missing = tools.Where(tool => !File.Exists(tool.Path)).Select(tool => tool.Name).ToArray();
        if (missing.Length > 0)
            throw new FileNotFoundException($"Не найдены файлы «{string.Join(", ", missing)}». Распакуйте инструменты в папку {toolsDirectory}.");

        return new(input, OutputPath.Text, video2x, ffmpeg, ffprobe, NewJobSettings.Profile, w, h, start, duration, full, NewJobSettings.KeepTemporaryFiles, library, NewJobSettings.EncodingCrf);
    }
    /// <summary>Добавляет выбранные файлы в очередь.</summary>
    private async void AddFiles(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Filter = "Видео|*.mp4;*.mkv;*.avi;*.mov;*.webm;*.ts;*.m4v;*.bin|Все файлы|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;

        var files = dialog.FileNames;
        try
        {
            await WhileLoadingAsync(() =>
            {
                var template = Request(files[0]);
                Enqueue(files.Select(file => template with { Input = file }));
                return Task.FromResult(true);
            });
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message); }
    }
    /// <summary>Добавляет выбранные серии AnimeLib.</summary>
    private async void AddLibrary(object sender, RoutedEventArgs e)
    {
        try
        {
            var directory = LibraryPath.Text;
            var savedProbe = state.Settings.FFprobe;
            var videos = await WhileLoadingAsync(() => Task.Run(() =>
            {
                var ffprobe = Discover(savedProbe, toolsDirectory, "ffprobe.exe");
                return LibraryIntegration.ReadCatalogAsync(directory, ffprobe);
            }));
            var dialog = new LibraryPickerWindow(videos) { Owner = this };
            if (dialog.ShowDialog() != true) return;
            var chosen = dialog.SelectedVideos;
            await WhileLoadingAsync(async () =>
            {
                var template = Request(chosen[0].SourcePath, chosen[0]);
                var requests = await Task.Run(() => chosen.Select(video =>
                {
                    if (video.ExistingBackupPath != null)
                        throw new IOException("Серия уже заменена или требует восстановления: " + video.Title);
                    var hash = LibraryIntegration.Hash(video.SourcePath);
                    return template with { Input = video.SourcePath, Library = video with { OriginalHash = hash } };
                }).ToArray());
                Enqueue(requests);
                return true;
            });
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Библиотека AnimeLib"); }
    }

    /// <summary>Блокирует окно до окончания загрузки файлов.</summary>
    private async Task<T> WhileLoadingAsync<T>(Func<Task<T>> load)
    {
        WorkspacePanel.IsEnabled = false;
        LoadingOverlay.Visibility = Visibility.Visible;
        try
        {
            await Dispatcher.Yield(DispatcherPriority.Background);
            return await load();
        }
        finally
        {
            LoadingOverlay.Visibility = Visibility.Collapsed;
            WorkspacePanel.IsEnabled = true;
        }
    }

    /// <summary>Добавляет и сохраняет новую группу заданий.</summary>
    private void Enqueue(IEnumerable<ProcessingRequest> requests)
    {
        var added = requests.Select(request => new QueueJob { Request = request }).ToArray();
        foreach (var job in added) Jobs.Add(job);
        try { Save(); }
        catch
        {
            foreach (var job in added) Jobs.Remove(job);
            throw;
        }
    }
    /// <summary>Запускает очередь и обновляет окно.</summary>
    private async void Run(object sender, RoutedEventArgs e)
    {
        if (cancellation != null) return;
        if (!Jobs.Any(job => job.Status == "Ожидает"))
        {
            StatusText.Text = "Нет ожидающих заданий";
            return;
        }

        cancellation = new();
        RunButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        var started = new HashSet<QueueJob>();
        var clock = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) => ShowQueueMetrics(started, clock.Elapsed, estimate: !cancellation.IsCancellationRequested);
        ShowQueueMetrics(started, clock.Elapsed, estimate: true);
        timer.Start();
        var finished = false;
        try
        {
            Save();
            await queue.RunAsync(Jobs, Save, job =>
            {
                started.Add(job);
                LogBox.Clear();
                StatusText.Text = job.Name;
            }, Log, (job, value) => Dispatcher.InvokeAsync(() =>
            {
                if (job.Status == "Обработка") job.Progress = Math.Min(value, 99);
            }), cancellation.Token);
            finished = !cancellation.IsCancellationRequested;
            StatusText.Text = finished ? "Очередь завершена" : "Очередь остановлена. Ожидающие задания сохранены.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Очередь остановлена";
            MessageBox.Show(this, ex.Message, "Очередь остановлена");
        }
        finally
        {
            timer.Stop();
            clock.Stop();
            ShowQueueMetrics(started, clock.Elapsed, estimate: finished);
            cancellation.Dispose();
            cancellation = null;
            RunButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
            if (closeAfterStop) Close();
        }
    }

    /// <summary>Обновляет показатели текущего запуска очереди.</summary>
    private void ShowQueueMetrics(IEnumerable<QueueJob> started, TimeSpan elapsed, bool estimate)
    {
        var metrics = QueueRunProgress.Calculate(started, Jobs, elapsed);
        Progress.Value = metrics.Percent;
        QueuePercentText.Text = $"{Math.Floor(metrics.Percent):0} %";
        QueueElapsedText.Text = QueueRunProgress.FormatDuration(elapsed);
        QueueRemainingText.Text = estimate && metrics.Remaining is { } time
            ? QueueRunProgress.FormatDuration(time)
            : "—";
    }

    /// <summary>Открывает параметры выбранного задания.</summary>
    private void EditJob(object sender, RoutedEventArgs e)
    {
        if (JobsGrid.SelectedItems.Count != 1 || JobsGrid.SelectedItem is not QueueJob { CanEditSettings: true } job)
            return;

        var dialog = new JobSettingsWindow(job, request =>
        {
            if (!job.CanEditSettings)
                throw new InvalidOperationException("Задание уже запущено. Закройте окно параметров.");

            var previous = job.Request;
            job.Request = request;
            try { Save(); }
            catch
            {
                job.Request = previous;
                throw;
            }
        }) { Owner = this };
        dialog.ShowDialog();
    }

    /// <summary>Возвращает выбранные незавершённые задания в очередь.</summary>
    private void Retry(object sender, RoutedEventArgs e)
    {
        var selected = JobsGrid.SelectedItems.Cast<QueueJob>()
            .Where(job => job.Status is "Ошибка" or "Отменено" or "Прервано")
            .Select(job => (Job: job, job.Status, job.Progress)).ToArray();
        if (selected.Length == 0) return;

        foreach (var item in selected)
        {
            item.Job.Status = "Ожидает";
            item.Job.Progress = 0;
        }

        try { Save(); }
        catch (Exception ex)
        {
            foreach (var item in selected)
            {
                item.Job.Status = item.Status;
                item.Job.Progress = item.Progress;
            }
            MessageBox.Show(this, "Не удалось повторить задания: " + ex.Message);
        }
    }
    /// <summary>Убирает выбранные задания из очереди.</summary>
    private void Remove(object sender, RoutedEventArgs e)
    {
        var selected = JobsGrid.SelectedItems.Cast<QueueJob>()
            .Where(job => job.Status != "Обработка")
            .Select(job => (Job: job, Index: Jobs.IndexOf(job)))
            .OrderByDescending(item => item.Index).ToArray();
        if (selected.Length == 0) return;

        foreach (var item in selected)
            Jobs.RemoveAt(item.Index);

        try { Save(); }
        catch (Exception ex)
        {
            foreach (var item in selected.Reverse())
            {
                Jobs.Insert(item.Index, item.Job);
                JobsGrid.SelectedItems.Add(item.Job);
            }
            MessageBox.Show(this, ex.Message, "Не удалось убрать задания");
        }
    }
    /// <summary>Показывает журнал выбранного задания.</summary>
    private void JobSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!ready) return;
        var job = JobsGrid.SelectedItems.Count == 1 ? JobsGrid.SelectedItem as QueueJob : null;
        EditJobButton.DataContext = job;
        if (cancellation != null || job == null) return;
        LogBox.Text = job.Error;
        if (string.IsNullOrEmpty(job.ResultPath)) return;
        var file = Path.Combine(job.ResultPath, "processing.log");
        if (File.Exists(file)) try { var text = File.ReadAllText(file); LogBox.Text += "\n" + text[^Math.Min(text.Length, 50_000)..]; } catch (IOException) { }
    }
    /// <summary>Выбирает папку результатов.</summary>
    private void ChooseOutput(object s, RoutedEventArgs e) { var d = new OpenFolderDialog(); if (d.ShowDialog() == true) OutputPath.Text = d.FolderName; }
    /// <summary>Открывает диалог очистки папки результатов обработки.</summary>
    private void OpenOutputCleanup(object s, RoutedEventArgs e)
    {
        if (cancellation != null)
        {
            MessageBox.Show(this, "Дождитесь завершения или остановите очередь обработки перед очисткой.", "Очистка папки результатов");
            return;
        }

        var dialog = CleanupWindow.ForOutput(OutputPath.Text);
        dialog.Owner = this;
        if (dialog.ShowDialog() != true || dialog.Result is not { } result)
            return;

        ReportCleanupResult("Очистка папки результатов", result);
    }
    /// <summary>Выбирает папку библиотеки.</summary>
    private void ChooseLibrary(object s, RoutedEventArgs e) { var d = new OpenFolderDialog(); if (d.ShowDialog() == true) LibraryPath.Text = d.FolderName; }
    /// <summary>Открывает диалог очистки рабочих файлов заданий AnimeLib.</summary>
    private void OpenLibraryCleanup(object s, RoutedEventArgs e)
    {
        if (cancellation != null)
        {
            MessageBox.Show(this, "Дождитесь завершения или остановите очередь обработки перед очисткой.", "Очистка библиотеки AnimeLib");
            return;
        }

        var dialog = CleanupWindow.ForAnimeLib(LibraryPath.Text);
        dialog.Owner = this;
        if (dialog.ShowDialog() != true || dialog.Result is not { } result)
            return;

        ReportCleanupResult("Очистка библиотеки AnimeLib", result);
    }
    /// <summary>Записывает итог очистки в журнал и показывает ошибки при наличии.</summary>
    private void ReportCleanupResult(string title, CleanupExecutionResult result)
    {
        Log($"{title}: удалено файлов {result.DeletedFiles}, освобождено {CleanupService.FormatSize(result.FreedBytes)}.");
        if (result.Errors.Count > 0)
            MessageBox.Show(this, "Некоторые файлы не удалось удалить:\n" + string.Join("\n", result.Errors.Take(5)), title);
    }
    /// <summary>Запрашивает остановку очереди.</summary>
    private void Cancel(object s, RoutedEventArgs e) { cancellation?.Cancel(); CancelButton.IsEnabled = false; }
    /// <summary>Добавляет строку в журнал окна.</summary>
    private void Log(string line) => Dispatcher.InvokeAsync(() => { if (LogBox.Text.Length > 100_000) LogBox.Text = LogBox.Text[^50_000..]; LogBox.AppendText(line + Environment.NewLine); LogBox.ScrollToEnd(); });
    /// <summary>Открывает папку результатов.</summary>
    private void OpenResults(object s, RoutedEventArgs e) { try { var path = JobsGrid.SelectedItem is QueueJob { ResultPath.Length: > 0 } job ? job.ResultPath : OutputPath.Text; Directory.CreateDirectory(path); Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { path }, UseShellExecute = true }); } catch (Exception ex) { MessageBox.Show(ex.Message); } }
    /// <summary>Очищает старый кэш обновлений и запускает фоновую проверку обновлений.</summary>
    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        var updateCacheRoot = Path.Combine(Path.GetTempPath(), "FrameForge", "Updates");
        await Task.Run(() => CleanupService.CleanUpdateCache(updateCacheRoot));
        await CheckForUpdatesAsync(isManual: false);
    }

    /// <summary>Выполняет ручную проверку обновлений по кнопке.</summary>
    private async void CheckUpdates(object sender, RoutedEventArgs e) =>
        await CheckForUpdatesAsync(isManual: true);

    /// <summary>Проверяет наличие нового релиза на GitHub и обновляет индикатор у версии.</summary>
    private async Task CheckForUpdatesAsync(bool isManual)
    {
        if (checkingUpdates) return;
        checkingUpdates = true;
        updateCooldownTimer.Stop();
        updateCheckCancellation?.Cancel();
        updateCheckCancellation?.Dispose();
        updateCheckCancellation = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(updateCheckCancellation.Token, timeout.Token);

        ShowUpdateChecking();

        try
        {
            var result = await updateService.CheckForUpdateAsync(VersionText.Text, linked.Token);
            if (result.IsUpdateAvailable && result.Release != null)
            {
                availableRelease = result.Release;
                ShowUpdateAvailable(result.Release);
                return;
            }

            availableRelease = null;
            lastUpdateCheckUtc = DateTimeOffset.UtcNow;
            try { Save(); } catch (IOException) { }
            ShowUpToDate();
            ArmUpdateCooldownTimer();
        }
        catch (OperationCanceledException) when (updateCheckCancellation.IsCancellationRequested)
        {
            ShowCheckUpdateButton(hasError: false);
        }
        catch (Exception ex)
        {
            ShowCheckUpdateButton(hasError: isManual);
            if (isManual)
                Log("Не удалось проверить обновления: " + ex.Message);
        }
        finally
        {
            StopUpdateSpin();
            checkingUpdates = false;
        }
    }

    /// <summary>Открывает карточку релиза и запускает установщик после загрузки.</summary>
    private void OpenUpdateDialog(object sender, RoutedEventArgs e)
    {
        if (availableRelease == null) return;

        var dialog = new UpdateWindow(updateService, availableRelease, currentAppVersion, () => cancellation != null)
        {
            Owner = this
        };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.DownloadedInstallerPath))
            return;

        if (cancellation != null)
        {
            MessageBox.Show(this, "Дождитесь завершения или остановите очередь обработки перед установкой обновления.", "Обновление Frame Forge");
            return;
        }

        try
        {
            Save();
            Process.Start(GitHubUpdateService.CreateInstallerStartInfo(dialog.DownloadedInstallerPath));
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Не удалось запустить установщик: " + ex.Message, "Обновление Frame Forge");
        }
    }

    /// <summary>Показывает индикатор активной проверки обновлений.</summary>
    private void ShowUpdateChecking()
    {
        CheckUpdateButton.Visibility = Visibility.Visible;
        CheckUpdateButton.IsEnabled = false;
        UpToDateIcon.Visibility = Visibility.Collapsed;
        UpdateAvailableButton.Visibility = Visibility.Collapsed;
        UpdateErrorIcon.Visibility = Visibility.Collapsed;
        CheckUpdateSpin.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty,
            new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900)) { RepeatBehavior = RepeatBehavior.Forever });
    }

    /// <summary>Останавливает вращение иконки проверки обновлений.</summary>
    private void StopUpdateSpin()
    {
        CheckUpdateSpin.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty, null);
        CheckUpdateSpin.Angle = 0;
        CheckUpdateButton.IsEnabled = true;
    }

    /// <summary>Отображает кнопку перехода к доступному обновлению.</summary>
    private void ShowUpdateAvailable(ReleaseInfo release)
    {
        CheckUpdateButton.Visibility = Visibility.Collapsed;
        UpToDateIcon.Visibility = Visibility.Collapsed;
        UpdateErrorIcon.Visibility = Visibility.Collapsed;
        UpdateVersionText.Text = UpdateVersion.Format(release.Version);
        UpdateAvailableButton.Visibility = Visibility.Visible;
    }

    /// <summary>Заменяет кнопку проверки на значок актуальной версии.</summary>
    private void ShowUpToDate()
    {
        CheckUpdateButton.Visibility = Visibility.Collapsed;
        UpdateAvailableButton.Visibility = Visibility.Collapsed;
        UpdateErrorIcon.Visibility = Visibility.Collapsed;
        UpToDateIcon.Visibility = Visibility.Visible;
    }

    /// <summary>Показывает кнопку ручной проверки обновлений.</summary>
    private void ShowCheckUpdateButton(bool hasError)
    {
        UpToDateIcon.Visibility = Visibility.Collapsed;
        UpdateAvailableButton.Visibility = Visibility.Collapsed;
        CheckUpdateButton.Visibility = Visibility.Visible;
        UpdateErrorIcon.Visibility = hasError ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Запускает таймер возврата кнопки проверки через 6 часов.</summary>
    private void ArmUpdateCooldownTimer()
    {
        updateCooldownTimer.Stop();
        var remaining = UpdateVersion.RemainingCooldown(lastUpdateCheckUtc, DateTimeOffset.UtcNow);
        if (remaining is null)
        {
            ShowCheckUpdateButton(hasError: false);
            return;
        }

        updateCooldownTimer.Interval = remaining.Value;
        updateCooldownTimer.Start();
    }

    /// <summary>Возвращает кнопку проверки после окончания шестичасовой паузы.</summary>
    private void OnUpdateCooldownElapsed()
    {
        updateCooldownTimer.Stop();
        if (availableRelease == null && !checkingUpdates)
            ShowCheckUpdateButton(hasError: false);
    }

    /// <summary>Останавливает обработку перед закрытием.</summary>
    private void OnClosing(object? s, CancelEventArgs e)
    {
        if (!ready) return;
        if (LoadingOverlay.Visibility == Visibility.Visible) { e.Cancel = true; return; }
        if (cancellation != null) { e.Cancel = true; closeAfterStop = true; Cancel(this, new()); StatusText.Text = "Останавливаем процесс и сохраняем очередь…"; return; }
        try { Save(); } catch (Exception ex) { e.Cancel = true; closeAfterStop = false; MessageBox.Show("Не удалось сохранить очередь: " + ex.Message); return; }
        updateCooldownTimer.Stop();
        updateCheckCancellation?.Cancel();
        updateCheckCancellation?.Dispose();
    }
}
