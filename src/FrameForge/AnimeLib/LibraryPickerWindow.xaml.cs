// Окно выбора серий из библиотеки AnimeLib с фильтрацией по названию.
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace FrameForge;

/// <summary>Отображает список серий AnimeLib с поиском по названию.</summary>
public partial class LibraryPickerWindow : Window
{
    private readonly ICollectionView episodesView;

    /// <summary>Возвращает выбранные пользователем серии.</summary>
    public List<LibraryVideo> SelectedVideos { get; private set; } = [];

    /// <summary>Создаёт окно выбора серий для указанного каталога.</summary>
    public LibraryPickerWindow(IReadOnlyList<LibraryVideo> videos)
    {
        InitializeComponent();
        episodesView = CollectionViewSource.GetDefaultView(videos);
        episodesView.Filter = item => item is LibraryVideo video && LibraryCatalogFilter.Matches(video, SearchBox.Text);
        EpisodesList.ItemsSource = episodesView;
        UpdateEmptyState();
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => SearchBox.Focus();

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        var hasText = !string.IsNullOrEmpty(SearchBox.Text);
        SearchPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        ClearSearchButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        episodesView.Refresh();
        UpdateEmptyState();
        AddButton.IsEnabled = EpisodesList.SelectedItems.Count > 0;
    }

    private void SearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;

        if (!string.IsNullOrEmpty(SearchBox.Text))
        {
            SearchBox.Clear();
            e.Handled = true;
        }
        else
        {
            DialogResult = false;
            Close();
        }
    }

    private void ClearSearch(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        AddButton.IsEnabled = EpisodesList.SelectedItems.Count > 0;

    private void ConfirmSelection(object sender, RoutedEventArgs e)
    {
        var chosen = EpisodesList.SelectedItems.Cast<LibraryVideo>().ToList();
        if (chosen.Count == 0)
            return;

        SelectedVideos = chosen;
        DialogResult = true;
    }

    private void UpdateEmptyState() =>
        EmptyStateText.Visibility = episodesView.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
}
