// Фильтрация списка серий AnimeLib по поисковому запросу.
namespace FrameForge;

/// <summary>Фильтрует серии библиотеки AnimeLib по названию.</summary>
public static class LibraryCatalogFilter
{
    /// <summary>Проверяет, соответствует ли серия всем словам поискового запроса.</summary>
    public static bool Matches(LibraryVideo video, string? query)
    {
        ArgumentNullException.ThrowIfNull(video);
        if (string.IsNullOrWhiteSpace(query))
            return true;

        var title = Normalize(video.Title);
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var term in terms)
        {
            if (!title.Contains(Normalize(term), StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }

    /// <summary>Возвращает серии, соответствующие поисковому запросу, в исходном порядке.</summary>
    public static List<LibraryVideo> Filter(IReadOnlyList<LibraryVideo> videos, string? query)
    {
        ArgumentNullException.ThrowIfNull(videos);
        if (string.IsNullOrWhiteSpace(query))
            return [.. videos];

        var result = new List<LibraryVideo>(videos.Count);
        foreach (var video in videos)
        {
            if (Matches(video, query))
                result.Add(video);
        }

        return result;
    }

    /// <summary>Приводит буквы ё и Ё к е и Е для устойчивого поиска.</summary>
    private static string Normalize(string text) =>
        text.Replace('ё', 'е').Replace('Ё', 'Е');
}
