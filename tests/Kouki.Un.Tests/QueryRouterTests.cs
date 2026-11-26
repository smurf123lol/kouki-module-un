using System.Diagnostics;
using Kouki.Un.Routing;
using Xunit;

namespace Kouki.Tests;

public sealed class QueryRouterTests
{
    private readonly QueryRouter _router = new();

    [Theory]
    [InlineData("сколько будет 25 * 4?")]
    [InlineData("2 + 2")]
    [InlineData("100 / 5 = ")]
    [InlineData("привет, как дела?")]
    [InlineData("добрый день")]
    [InlineData("расскажи сказку про дракона")]
    [InlineData("спасибо большое")]
    public async Task RouteAsync_DirectQueries_ReturnsDirect(string query)
    {
        var route = await _router.RouteAsync(query);

        Assert.Equal(RouteSource.Direct, route.Source);
        Assert.True(route.Confidence >= 0.8);
    }

    [Theory]
    [InlineData("что я записал о проекте Kouki?", "проекте Kouki")]
    [InlineData("какой рецепт пиццы в заметках?", "рецепт пиццы")]
    [InlineData("что записано о сервере?", "сервере")]
    [InlineData("найди в заметках пароль от роутера", "пароль от роутера")]
    [InlineData("мои заметки про архитектуру", "архитектуру")]
    public async Task RouteAsync_NotesQueries_ReturnsNotesWithCleanQuery(string query, string expectedPart)
    {
        var route = await _router.RouteAsync(query);

        Assert.Equal(RouteSource.Notes, route.Source);
        Assert.NotNull(route.NotesQuery);
        Assert.Contains(expectedPart, route.NotesQuery, StringComparison.OrdinalIgnoreCase);
        Assert.Null(route.WebQuery);
    }

    [Theory]
    [InlineData("какой сегодня курс евро?")]
    [InlineData("какая погода в Москве?")]
    [InlineData("прогноз погоды на завтра")]
    [InlineData("когда премьера фильма Гладиатор 2?")]
    [InlineData("найди в интернете последние новости")]
    [InlineData("погугли курс биткоина")]
    [InlineData("кто такой Илон Маск?")]
    [InlineData("какая порода собак самая крупная?")]
    [InlineData("какой город самый большой в мире?")]
    [InlineData("какие страны входят в БРИКС?")]
    [InlineData("в каком океане Марианская впадина?")]
    public async Task RouteAsync_WebQueries_ReturnsWebWithCleanQuery(string query)
    {
        var route = await _router.RouteAsync(query);

        Assert.Equal(RouteSource.Web, route.Source);
        Assert.NotNull(route.WebQuery);
        Assert.False(string.IsNullOrWhiteSpace(route.WebQuery));
        Assert.Null(route.NotesQuery);
    }

    [Theory]
    [InlineData("сравни мои заметки по серверу с последней документацией в сети")]
    [InlineData("сопоставь заметки и интернет по проекту")]
    [InlineData("в заметках и в интернете найди информацию")]
    public async Task RouteAsync_HybridQueries_ReturnsHybrid(string query)
    {
        var route = await _router.RouteAsync(query);

        Assert.Equal(RouteSource.Hybrid, route.Source);
        Assert.NotNull(route.NotesQuery);
        Assert.NotNull(route.WebQuery);
    }

    [Fact]
    public async Task RouteAsync_Performance_Under20Ms()
    {
        // Warmup
        await _router.RouteAsync("тестовый вопрос");

        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 50; i++)
        {
            await _router.RouteAsync("что я записал о проекте Kouki в моих заметках?");
            await _router.RouteAsync("какая погода в Санкт-Петербурге?");
            await _router.RouteAsync("сколько будет 128 * 4?");
        }
        sw.Stop();

        var avgMs = sw.Elapsed.TotalMilliseconds / 150.0;
        Assert.True(avgMs < 20.0, $"Average latency {avgMs:F2} ms exceeds 20 ms limit");
    }
}
