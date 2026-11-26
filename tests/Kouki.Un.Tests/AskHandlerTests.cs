using System.Text.Json.Nodes;
using Kouki.Kagedama.Contracts;
using Kouki.Mugura.Dispatcher;
using Kouki.Un.Commands;
using Kouki.Un.Routing;
using Kouki.Un.WebSearch;
using Kouki.Shimi.Context;
using Kouki.Shimi.ServiceAbstractions;
using Xunit;

namespace Kouki.Tests;

// Модуль вопросов: тесты команды ask с RAG обогащением (T166) и заглушками
public sealed class AskHandlerTests
{
    private static BaseExecutionContext Context() =>
        new("questions-test", new StubFileSystem(), new StubTerminal(), new InMemoryStateStore());

    private sealed class MockAnswerer(Func<string, Answer> answerFunc) : IAnswerer
    {
        public bool IsConfigured => true;
        public string? UnavailableReason => null;
        public string Signature => "mock:test-model";

        public Task<Answer> AnswerAsync(string question, CancellationToken cancellationToken = default)
            => Task.FromResult(answerFunc(question));

        public Task<Answer> AnswerAsync(string question, AnswerContext context, CancellationToken cancellationToken = default)
            => Task.FromResult(answerFunc(question));
    }

    private sealed class MockSearXngClient(Func<string, IReadOnlyList<SearXngResult>> searchFunc) : ISearXngClient
    {
        public Task<IReadOnlyList<SearXngResult>> SearchAsync(
            string query,
            int? limit = null,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(searchFunc(query));
        }
    }

    private sealed class MockRouter(Func<string, JsonNode?, JsonNode> routeFunc) : IRouter
    {
        public Task<JsonNode> RouteAsync(
            string commandName,
            JsonNode? argument,
            IExecutionContext? context = null,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(routeFunc(commandName, argument));
        }
    }

    [Fact]
    public async Task Ask_without_answerer_returns_stub_answer()
    {
        AskHandler handler = new(answerer: null);

        JsonNode result = await handler.HandleAsync(new AskCommand { Text = "Сколько варить яйцо?" }, Context());

        Assert.Equal(AskHandler.StubAnswer, result["answer"]!.GetValue<string>());
        Assert.True(result["stub"]!.GetValue<bool>());
        Assert.Equal("Сколько варить яйцо?", result["question"]!.GetValue<string>());
    }

    [Fact]
    public async Task Ask_direct_route_passes_raw_question_to_answerer()
    {
        string? passedPrompt = null;
        var answerer = new MockAnswerer(p =>
        {
            passedPrompt = p;
            return new Answer("100", "mock:test", 12);
        });

        var handler = new AskHandler(answerer: answerer);
        var result = await handler.HandleAsync(new AskCommand { Text = "сколько будет 25 * 4?" }, Context());

        Assert.Equal("direct", result["route"]!.GetValue<string>());
        Assert.Equal(0, result["notesCount"]!.GetValue<int>());
        Assert.Equal(0, result["webCount"]!.GetValue<int>());
        Assert.Equal("100", result["answer"]!.GetValue<string>());
        Assert.Equal("сколько будет 25 * 4?", passedPrompt);
    }

    [Fact]
    public async Task Ask_notes_route_enriches_context_from_obsidian_search()
    {
        string? passedPrompt = null;
        var answerer = new MockAnswerer(p =>
        {
            passedPrompt = p;
            return new Answer("Пельмени варятся 7 минут.", "mock:test", 25);
        });

        var router = new MockRouter((cmd, arg) =>
        {
            Assert.Equal("obsidian_search", cmd);
            return new JsonObject
            {
                ["count"] = 1,
                ["hits"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["path"] = "Кулинария/Пельмени.md",
                        ["snippet"] = "Варить в кипящей воде 7 минут после всплытия."
                    }
                }
            };
        });

        var handler = new AskHandler(answerer: answerer, internalRouter: router);
        var result = await handler.HandleAsync(new AskCommand { Text = "что у меня в заметках про пельмени?" }, Context());

        Assert.Equal("notes", result["route"]!.GetValue<string>());
        Assert.Equal(1, result["notesCount"]!.GetValue<int>());
        Assert.Equal(0, result["webCount"]!.GetValue<int>());
        Assert.NotNull(passedPrompt);
        Assert.Contains("[Заметка: Кулинария/Пельмени.md]", passedPrompt);
        Assert.Contains("Варить в кипящей воде 7 минут", passedPrompt);
    }

    [Fact]
    public async Task Ask_web_route_enriches_context_from_searxng()
    {
        string? passedPrompt = null;
        var answerer = new MockAnswerer(p =>
        {
            passedPrompt = p;
            return new Answer("Курс евро сегодня 105 руб.", "mock:test", 30);
        });

        var searxng = new MockSearXngClient(q =>
        {
            return new[]
            {
                new SearXngResult("Курс валют ЦБ РФ", "https://cbr.ru", "Официальный курс евро 105.2 рубля.")
            };
        });

        var handler = new AskHandler(answerer: answerer, searxng: searxng);
        var result = await handler.HandleAsync(new AskCommand { Text = "какой сегодня курс евро?" }, Context());

        Assert.Equal("web", result["route"]!.GetValue<string>());
        Assert.Equal(0, result["notesCount"]!.GetValue<int>());
        Assert.Equal(1, result["webCount"]!.GetValue<int>());
        Assert.NotNull(passedPrompt);
        Assert.Contains("[Веб: https://cbr.ru]", passedPrompt);
        Assert.Contains("Курс валют ЦБ РФ", passedPrompt);
    }

    [Fact]
    public async Task Ask_web_search_failure_applies_fail_soft_warning()
    {
        var answerer = new MockAnswerer(_ => new Answer("Ответ по общей памяти.", "mock:test", 20));

        var searxng = new MockSearXngClient(_ => throw new SearXngException("Connection refused"));

        var handler = new AskHandler(answerer: answerer, searxng: searxng);
        var result = await handler.HandleAsync(new AskCommand { Text = "какая погода в Москве?" }, Context());

        Assert.Equal("web", result["route"]!.GetValue<string>());
        Assert.NotNull(result["webWarning"]);
        Assert.Contains(AskHandler.WebUnavailableWarning, result["answer"]!.GetValue<string>());
    }

    private sealed class StubFileSystem : IFileSystem
    {
        public Task<byte[]> ReadBytesAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(Array.Empty<byte>());
        public Task WriteBytesAsync(string path, byte[] content, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<string> GetTreeAsync(string path, bool showFiles = false, CancellationToken cancellationToken = default) => Task.FromResult(string.Empty);
    }

    private sealed class StubTerminal : ITerminal
    {
        public Task<string> RunCommandAsync(string command, string? workingDirectory = null, CancellationToken cancellationToken = default) => Task.FromResult(string.Empty);
    }
}
