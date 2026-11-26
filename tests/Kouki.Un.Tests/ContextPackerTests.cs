using Kouki.Un.Context;
using Xunit;

namespace Kouki.Tests;

public sealed class ContextPackerTests
{
    [Fact]
    public void Pack_NoFacts_ReturnsOriginalQuestion()
    {
        var result = ContextPacker.Pack("Сколько минут варить яйца?");
        Assert.Equal("Сколько минут варить яйца?", result);
    }

    [Fact]
    public void Pack_EmptyLists_ReturnsOriginalQuestion()
    {
        var result = ContextPacker.Pack(
            "Что нового?",
            notes: Array.Empty<NoteFact>(),
            web: Array.Empty<WebFact>());

        Assert.Equal("Что нового?", result);
    }

    [Fact]
    public void Pack_WithNotes_FormatsPromptWithAttribution()
    {
        var notes = new[]
        {
            new NoteFact("Проекты/Kouki.md", "Ядро Kouki разнесено с модулями."),
        };

        var packed = ContextPacker.Pack("Какая архитектура?", notes: notes);

        Assert.Contains("[Заметка: Проекты/Kouki.md]", packed);
        Assert.Contains("Ядро Kouki разнесено с модулями.", packed);
        Assert.Contains("Вопрос: Какая архитектура?", packed);
        Assert.Contains("Ответ:", packed);
    }

    [Fact]
    public void Pack_WithWeb_FormatsPromptWithAttribution()
    {
        var web = new[]
        {
            new WebFact("Курс ЦБ РФ", "https://cbr.ru", "Курс евро составляет 105 рублей."),
        };

        var packed = ContextPacker.Pack("Какой курс евро?", web: web);

        Assert.Contains("[Веб: https://cbr.ru]", packed);
        Assert.Contains("Курс ЦБ РФ", packed);
        Assert.Contains("Курс евро составляет 105 рублей.", packed);
        Assert.Contains("Вопрос: Какой курс евро?", packed);
        Assert.Contains("Ответ:", packed);
    }

    [Fact]
    public void Pack_Hybrid_ContainsBothSources()
    {
        var notes = new[]
        {
            new NoteFact("Заметки/Сервер.md", "Параметры порта :5300."),
        };
        var web = new[]
        {
            new WebFact("SearXNG Docs", "https://searxng.org", "Порт по умолчанию 8080."),
        };

        var packed = ContextPacker.Pack("Сравни порты", notes: notes, web: web);

        Assert.Contains("[Заметка: Заметки/Сервер.md]", packed);
        Assert.Contains("[Веб: https://searxng.org]", packed);
        Assert.Contains("Вопрос: Сравни порты", packed);
    }

    [Fact]
    public void Pack_StrictTokenLimit_TruncatesLongContent()
    {
        var hugeText = new string('A', 5000);
        var notes = new[]
        {
            new NoteFact("Large1.md", hugeText),
            new NoteFact("Large2.md", hugeText),
        };

        var maxCharacters = 2000;
        var packed = ContextPacker.Pack("Вопрос?", notes: notes, maxCharacters: maxCharacters);

        Assert.True(packed.Length <= maxCharacters + 100, $"Packed length {packed.Length} exceeded limit");
        Assert.Contains("Вопрос: Вопрос?", packed);
        Assert.Contains("…", packed);
    }
}
