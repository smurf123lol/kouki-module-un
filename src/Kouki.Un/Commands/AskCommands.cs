using System.Text.Json.Nodes;
using Kouki.Kagedama.Contracts;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.Mugura.Attributes;
using Kouki.Mugura.Commands;
using Kouki.Mugura.Dispatcher;
using Kouki.Mugura.Handlers;
using Kouki.Un.Context;
using Kouki.Un.Routing;
using Kouki.Un.WebSearch;
using Kouki.Shimi.Context;
using Kouki.Shimi.ServiceAbstractions;

namespace Kouki.Un.Commands;

/// <summary>
/// Вопрос ассистенту.
/// </summary>
/// <param name="Text">Текст вопроса.</param>
/// <param name="TaskId">Задача-запись, созданная приёмом: в неё же попадёт ответ.</param>
/// <param name="ContinueDialogue">Признак продолжения диалога: учитывать предыдущий вопрос и ответ.</param>
/// <param name="Source">Источник запроса (station, telegram и т.д.) для ключа памяти диалога.</param>
public record AskCommand(
    string? Text = null,
    string? TaskId = null,
    bool ContinueDialogue = false,
    string? Source = null) : ICommand;

/// <summary>
/// Отвечает на вопрос через <see cref="IAnswerer"/> с детерминированным RAG обогащением (T166).
/// Маршрутизирует вопрос по источникам (Direct, Notes, Web, Hybrid), собирает контекст фактов
/// и выполняет ровно один вызов генеративной модели.
/// </summary>
/// <param name="answerer">Ответчик; может отсутствовать в контейнере.</param>
/// <param name="router">Маршрутизатор вопросов по источникам фактов.</param>
/// <param name="searxng">Клиент локального веб-поиска SearXNG.</param>
/// <param name="internalRouter">Диспетчер для вызова межмодульных команд (obsidian_search).</param>
[Command(
    "ask",
    Description = "Отвечает на вопрос",
    Category = CommandCategory.Navigation,
    Example = "Сколько минут варить пельмени?",
    PhrasesFile = "Phrases/ask.txt")]
[CommandSurface(CommandSurfaces.Public | CommandSurfaces.Api)]
public sealed class AskHandler(
    IAnswerer? answerer = null,
    IQueryRouter? router = null,
    ISearXngClient? searxng = null,
    IRouter? internalRouter = null) : ICommandHandler<AskCommand>
{
    /// <summary>Текст заглушки: он же попадает в задачу как ответ, если модели нет.</summary>
    public const string StubAnswer =
        "Отвечать на вопросы я пока не умею: вопрос сохранён и попал в разбор. " +
        "Ответы появятся, когда подключим модель.";

    public const string WebUnavailableWarning =
        "Не удалось получить свежие данные из сети, отвечаю по имеющимся знаниям.";

    /// <inheritdoc />
    public async Task<JsonNode> HandleAsync(
        AskCommand command,
        IExecutionContext? context = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var payload = new JsonObject
        {
            ["question"] = command.Text,
        };

        if (command.TaskId is not null)
        {
            payload["taskId"] = command.TaskId;
        }

        bool dialogueFound = false;
        AnswerContext answerContext = AnswerContext.Empty;

        if (command.ContinueDialogue && !string.IsNullOrWhiteSpace(command.Source) && context?.StateStore is not null)
        {
            string stateKey = $"dialogue:last:{command.Source.Trim()}";
            var lastTurn = await context.StateStore.GetAsync<LastDialogueTurn>(stateKey, cancellationToken).ConfigureAwait(false);
            if (lastTurn is not null && DateTimeOffset.UtcNow - lastTurn.At <= LastDialogueTurn.Ttl)
            {
                dialogueFound = true;
                answerContext = new AnswerContext(lastTurn.Question, lastTurn.Answer);
            }
        }

        payload["dialogueContinue"] = command.ContinueDialogue;
        payload["dialogueFound"] = dialogueFound;

        var question = command.Text?.Trim();
        if (string.IsNullOrEmpty(question) || answerer is null || !answerer.IsConfigured)
        {
            payload["answer"] = StubAnswer;
            payload["stub"] = true;

            var reason = answerer?.UnavailableReason;
            if (!string.IsNullOrWhiteSpace(reason))
            {
                payload["stubReason"] = reason;
            }

            return payload;
        }

        // RAG Контур: классификация и сбор фактов
        var activeRouter = router ?? new QueryRouter();
        var route = await activeRouter.RouteAsync(question, cancellationToken).ConfigureAwait(false);
        payload["route"] = route.Source.ToString().ToLowerInvariant();

        List<NoteFact> noteFacts = [];
        List<WebFact> webFacts = [];
        bool webWarning = false;

        // 1. Поиск по заметкам (Notes или Hybrid)
        if (route.Source is RouteSource.Notes or RouteSource.Hybrid && internalRouter is not null)
        {
            var notesQuery = route.NotesQuery ?? question;
            try
            {
                var searchArg = new JsonObject
                {
                    ["query"] = notesQuery,
                    ["mode"] = "hybrid",
                    ["limit"] = 5
                };

                var searchResult = await internalRouter.RouteAsync(
                    "obsidian_search",
                    searchArg,
                    context,
                    cancellationToken).ConfigureAwait(false);

                if (searchResult["hits"] is JsonArray hits)
                {
                    foreach (var h in hits)
                    {
                        if (h is JsonObject hitObj)
                        {
                            var path = (string?)hitObj["path"] ?? "";
                            var snippet = (string?)hitObj["snippet"] ?? "";
                            if (!string.IsNullOrWhiteSpace(path) && !string.IsNullOrWhiteSpace(snippet))
                            {
                                noteFacts.Add(new NoteFact(path, snippet));
                            }
                        }
                    }
                }
            }
            catch
            {
                // Fail-soft: при ошибке поиска по заметкам продолжаем без заметок
            }
        }

        // 2. Поиск в сети через SearXNG (Web или Hybrid)
        if (route.Source is RouteSource.Web or RouteSource.Hybrid && searxng is not null)
        {
            var webQuery = route.WebQuery ?? question;
            try
            {
                var searchHits = await searxng.SearchAsync(webQuery, limit: 5, cancellationToken).ConfigureAwait(false);
                foreach (var hit in searchHits)
                {
                    webFacts.Add(new WebFact(hit.Title, hit.Url, hit.Content));
                }
            }
            catch
            {
                // Fail-soft: при ошибке SearXNG предупреждаем и отвечаем по имеющимся знаниям
                webWarning = true;
                payload["webWarning"] = WebUnavailableWarning;
            }
        }

        payload["notesCount"] = noteFacts.Count;
        payload["webCount"] = webFacts.Count;

        // 3. Детерминированная упаковка контекста
        var promptForAnswerer = ContextPacker.Pack(question, noteFacts, webFacts);

        try
        {
            var answer = await answerer.AnswerAsync(promptForAnswerer, answerContext, cancellationToken).ConfigureAwait(false);

            var finalText = answer.Text;
            if (webWarning && !finalText.Contains(WebUnavailableWarning))
            {
                finalText = $"{WebUnavailableWarning}\n\n{finalText}";
            }

            payload["answer"] = finalText;
            payload["stub"] = false;
            payload["answerer"] = answer.Signature;
            payload["answerMs"] = answer.ElapsedMs;

            if (!string.IsNullOrWhiteSpace(command.Source) && context?.StateStore is not null)
            {
                string stateKey = $"dialogue:last:{command.Source.Trim()}";
                var turn = new LastDialogueTurn(question, finalText, DateTimeOffset.UtcNow);
                await context.StateStore.SetAsync(stateKey, turn, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (AnswererException ex)
        {
            // Отказ модели — это не пустой ответ: вопрос остаётся в задаче, а человек
            // видит, почему ответа нет. Текст исключения уже человекочитаемый.
            payload["answer"] = $"Ответить не получилось: {ex.Message}";
            payload["stub"] = false;
            payload["error"] = ex.Message;
        }

        return payload;
    }
}
