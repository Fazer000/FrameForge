// Автоматические проверки фильтрации серий AnimeLib.
using Xunit;

namespace FrameForge.Tests;

/// <summary>Проверяет поиск по названию серий в каталоге AnimeLib.</summary>
public sealed class LibraryCatalogFilterTests
{
    private static readonly LibraryVideo[] Catalog =
    [
        new(@"C:\lib", "1.mp4", "Я побрился. Затем привёл домой старшеклассницу · серия 1 · 1440p (FF)", ""),
        new(@"C:\lib", "6.mp4", "Я побрился. Затем привёл домой старшеклассницу · серия 6 · 1440p (FF)", ""),
        new(@"C:\lib", "7.mp4", "Я влюбился в тебя, когда ты бежала в лунной ночи · серия 5 · 1080p", "")
    ];

    /// <summary>Проверяет возврат полного списка при пустом запросе.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ReturnsAllVideosWhenQueryIsEmpty(string? query)
    {
        var filtered = LibraryCatalogFilter.Filter(Catalog, query);

        Assert.Equal(Catalog, filtered);
    }

    /// <summary>Проверяет регистронезависимый поиск по нескольким словам и учёт буквы ё.</summary>
    [Fact]
    public void MatchesMultipleTermsCaseInsensitiveAndNormalizesYo()
    {
        var byYo = LibraryCatalogFilter.Filter(Catalog, "ПРИВЕЛ 6");
        Assert.Single(byYo);
        Assert.Equal("6.mp4", byYo[0].FileName);

        var byMoon = LibraryCatalogFilter.Filter(Catalog, "лунной 1080p");
        Assert.Single(byMoon);
        Assert.Equal("7.mp4", byMoon[0].FileName);

        var noMatch = LibraryCatalogFilter.Filter(Catalog, "привел 1080p");
        Assert.Empty(noMatch);
    }

    /// <summary>Проверяет защиту от null-аргументов.</summary>
    [Fact]
    public void ThrowsOnNullArguments()
    {
        Assert.Throws<ArgumentNullException>(() => LibraryCatalogFilter.Matches(null!, "test"));
        Assert.Throws<ArgumentNullException>(() => LibraryCatalogFilter.Filter(null!, "test"));
    }
}
