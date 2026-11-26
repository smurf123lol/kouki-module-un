using System.Text.Json.Nodes;
using Kouki.Kagedama.Contracts;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.Kagedama.Transport;
using Kouki.Mugura.Attributes;
using Kouki.Mugura.Commands;
using Kouki.Mugura.Handlers;
using Kouki.Shimi.Context;
using Kouki.Un;

namespace Kouki.Un.Commands;

/// <summary>
/// Служебная команда приёма фразы: повторяет путь HTTP-эндпоинта <c>POST /api/intake</c>,
/// чтобы MCP-инструмент <c>kouki_add_task</c> отдавал ту же форму ответа, что и HTTP.
/// </summary>
/// <param name="Text">Фраза человека.</param>
public sealed record IntakeCommand(string? Text = null, string? Source = null) : ICommand;

/// <summary>
/// Принимает фразу через <see cref="TaskIntakeService"/> и отдаёт ответ в HTTP-форме.
/// </summary>
/// <remarks>
/// Инструмент <c>kouki_add_task</c> до T142 был встроенным и сам собирал ответ через
/// <see cref="ApiMapping"/>; после выноса модуля он идёт этим путём, иначе форма ответа
/// MCP разъехалась бы с формой HTTP.
/// </remarks>
[Command(
    "intake",
    Description = "Принимает фразу в общий приём задач (служебная команда MCP-инструмента kouki_add_task).",
    Category = CommandCategory.Admin,
    RequiresConfirmation = false)]
[CommandSurface(CommandSurfaces.Mcp)]
public sealed class IntakeCommandHandler(TaskIntakeService intake) : ICommandHandler<IntakeCommand>
{
    /// <inheritdoc />
    public async Task<JsonNode> HandleAsync(
        IntakeCommand command,
        IExecutionContext? context = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        // Те же правила границы, что у API: лимит длины, явный источник из аргумента
        // (дашборд присылает dashboard) или источник по умолчанию хоста и режим тегов.
        string source = string.IsNullOrWhiteSpace(command.Source)
            ? intake.DefaultSource
            : command.Source!.Trim();
        if (!IntakeRequestPolicy.TryPrepare(
                command.Text,
                null,
                null,
                source,
                IntakeRequestPolicy.DefaultMaxTextLength,
                out IntakeSpec? spec,
                out IntakeRejection? rejection,
                intake.ResolveTagMode(source)))
        {
            return new JsonObject { ["error"] = rejection!.Message, ["answer"] = rejection.Message };
        }

        IntakeResult result;
        try
        {
            result = await intake
                .IntakeAsync(spec!.Text, spec.Source, cancellationToken, tags: spec.Tags)
                .ConfigureAwait(false);
        }
        catch (IntakeRejectionException ex)
        {
            return new JsonObject { ["error"] = ex.Message, ["answer"] = ex.Message };
        }

        if (ApiMapping.ToJson(ApiMapping.ToResponse(TaskIntakeAdapter.ToOutcome(result), intake.ConfidenceThreshold)) is not JsonObject payload)
        {
            return new JsonObject { ["outcome"] = result.Outcome };
        }

        // Идентификатор действия — не часть HTTP-ответа: удобство отладки для агента.
        payload["actionId"] = result.ActionId is null ? null : result.ActionId.Value.ToString();
        return payload;
    }
}
