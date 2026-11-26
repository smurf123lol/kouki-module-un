using System.Diagnostics;
using Kouki.Kagedama.Contracts;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.Kagedama.Transport;
using Kouki.Shimi.ServiceAbstractions;
using Kouki.Yasabi;
using Kouki.Yasabi.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace Kouki.Un.Web;

/// <summary>
/// Эндпоинты приёма, классификации и голосового приёма модуля «Ун»:
/// <c>POST /api/intake</c>, <c>POST /api/classify</c>, <c>POST /api/voice</c>.
/// </summary>
public static class IntakeVoiceWebEndpoints
{
    /// <summary>Регистрирует HTTP-эндпоинты приёма фраз, классификации и голосового входа.</summary>
    public static IEndpointRouteBuilder MapIntakeVoiceApi(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        RouteGroupBuilder api = endpoints.MapGroup(string.Empty).RequireRateLimiting("api");
        api.MapPost("/api/intake", IntakeAsync);
        api.MapPost("/api/classify", ClassifyAsync);
        api.MapPost("/api/voice", VoiceAsync);

        return endpoints;
    }

    private static async Task<IResult> IntakeAsync(
        IntakeRequest request,
        [FromServices] TaskIntakeService intake,
        [FromServices] IModuleHostSettings settings,
        CancellationToken cancellationToken)
    {
        if (!IntakeRequestPolicy.TryResolveSource(
                request?.Source,
                intake.DefaultSource,
                out string source,
                out IntakeRejection? sourceRejection))
        {
            return Results.BadRequest(new { code = sourceRejection!.Code, error = sourceRejection.Message });
        }

        if (!IntakeRequestPolicy.TryPrepare(
                request?.Text,
                source,
                request?.Intent,
                intake.DefaultSource,
                settings.MaxTextLength,
                out IntakeSpec? spec,
                out IntakeRejection? rejection,
                intake.ResolveTagMode(source),
                request?.Dialogue))
        {
            return Results.BadRequest(new { code = rejection!.Code, error = rejection.Message });
        }

        IntakeResult result;
        try
        {
            result = await intake.IntakeAsync(
                spec!.Text,
                spec.Source,
                cancellationToken,
                intentHint: spec.IntentHint,
                tags: spec.Tags,
                continueDialogue: spec.ContinueDialogue).ConfigureAwait(false);
        }
        catch (IntakeRejectionException ex)
        {
            return Results.BadRequest(new { code = ex.Code, error = ex.Message });
        }

        return Results.Ok(ApiMapping.ToResponse(TaskIntakeAdapter.ToOutcome(result), intake.ConfidenceThreshold));
    }

    private static async Task<IResult> ClassifyAsync(
        ClassifyRequest body,
        [FromServices] IClassifierCatalog catalog,
        [FromServices] IRequestLog requestLog,
        [FromServices] IModuleHostSettings settings,
        [FromServices] ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        const string source = "api";

        async Task RecordTelemetryAsync(int httpStatus, string outcome, string? error)
        {
            if (!settings.RequestLogEnabled)
            {
                return;
            }

            try
            {
                var entry = new RequestLogEntry(
                    Id: Guid.NewGuid(),
                    CreatedAt: DateTimeOffset.UtcNow,
                    Endpoint: RequestEndpoints.Classify,
                    Source: source,
                    HttpStatus: httpStatus,
                    Outcome: outcome,
                    DurationMs: sw.ElapsedMilliseconds,
                    Error: error);

                await requestLog.RecordAsync(entry, settings.RequestLogMaxRows, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("Kouki.Kagedama.Api").LogWarning(ex, "Не удалось записать журнал запросов телеметрии.");
            }
        }

        if (body is null || string.IsNullOrWhiteSpace(body.Text))
        {
            const string err = "Пустой текст: нечего классифицировать.";
            await RecordTelemetryAsync(StatusCodes.Status400BadRequest, RequestOutcomes.Rejected, err).ConfigureAwait(false);
            return Results.BadRequest(new { error = err });
        }

        if (body.Text.Length > settings.MaxTextLength)
        {
            string err = $"Текст длиннее {settings.MaxTextLength} символов.";
            await RecordTelemetryAsync(StatusCodes.Status400BadRequest, RequestOutcomes.Rejected, err).ConfigureAwait(false);
            return Results.BadRequest(new { error = err });
        }

        IReadOnlyList<ClassifierVerdict> verdicts = await catalog.ClassifyAsync(
            body.Text.Trim(),
            body.Classifiers,
            settings.ConfidenceThreshold,
            cancellationToken).ConfigureAwait(false);

        await RecordTelemetryAsync(StatusCodes.Status200OK, RequestOutcomes.Ok, null).ConfigureAwait(false);

        return Results.Ok(new
        {
            text = body.Text.Trim(),
            threshold = settings.ConfidenceThreshold,
            classifiers = catalog.Names,
            results = verdicts,
        });
    }

    private static async Task<IResult> VoiceAsync(
        HttpRequest request,
        [FromServices] VoiceIntakeService voice,
        [FromServices] ISpeechTranscriber transcriber,
        [FromServices] IRequestLog requestLog,
        [FromServices] IClassificationJournal journal,
        [FromServices] IModuleHostSettings settings,
        [FromServices] ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();

        string source = IntakeRequestPolicy.TryResolveSource(request.Query["source"], TaskSources.Station, out string resolvedSrc, out _)
            ? resolvedSrc
            : TaskSources.Station;

        async Task RecordTelemetryAsync(
            int httpStatus,
            string outcome,
            string? error,
            long? audioBytes = null,
            double? audioDurationSec = null,
            string? intent = null,
            Guid? taskId = null,
            Guid? classificationId = null)
        {
            if (!settings.RequestLogEnabled)
            {
                return;
            }

            try
            {
                var entry = new RequestLogEntry(
                    Id: Guid.NewGuid(),
                    CreatedAt: DateTimeOffset.UtcNow,
                    Endpoint: RequestEndpoints.Voice,
                    Source: source,
                    HttpStatus: httpStatus,
                    Outcome: outcome,
                    DurationMs: sw.ElapsedMilliseconds,
                    Intent: intent,
                    TaskId: taskId,
                    ClassificationId: classificationId,
                    AudioBytes: audioBytes,
                    AudioDurationSec: audioDurationSec,
                    Error: error);

                await requestLog.RecordAsync(entry, settings.RequestLogMaxRows, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("Kouki.Kagedama.Api").LogWarning(ex, "Не удалось записать журнал запросов телеметрии.");
            }
        }

        if (SpeechAvailability.UnavailableReasonOf(transcriber) is string unavailableReason)
        {
            await RecordTelemetryAsync(StatusCodes.Status503ServiceUnavailable, RequestOutcomes.Error, unavailableReason).ConfigureAwait(false);
            return Results.Json(new { error = unavailableReason }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        WavRequestReader.ReadResult wav = await WavRequestReader.ReadAsync(request, settings, cancellationToken).ConfigureAwait(false);
        if (wav.Error is not null)
        {
            await RecordTelemetryAsync(
                wav.StatusCode ?? StatusCodes.Status400BadRequest,
                RequestOutcomes.Rejected,
                wav.ErrorMessage,
                wav.Bytes.Length,
                wav.Audio?.Duration.TotalSeconds).ConfigureAwait(false);
            return wav.Error;
        }

        byte[] bytes = wav.Bytes;
        WavAudio audio = wav.Audio!;

        if (!IntakeRequestPolicy.TryResolveSource(request.Query["source"], TaskSources.Station, out source, out IntakeRejection? sourceRejection))
        {
            await RecordTelemetryAsync(
                StatusCodes.Status400BadRequest,
                RequestOutcomes.Rejected,
                sourceRejection!.Message,
                bytes.Length,
                audio.Duration.TotalSeconds).ConfigureAwait(false);
            return Results.BadRequest(new { code = sourceRejection.Code, error = sourceRejection.Message });
        }

        if (!IntakeRequestPolicy.TryResolveIntentHint(request.Query["intent"], out string? intentHint, out IntakeRejection? intentRejection))
        {
            await RecordTelemetryAsync(
                StatusCodes.Status400BadRequest,
                RequestOutcomes.Rejected,
                intentRejection!.Message,
                bytes.Length,
                audio.Duration.TotalSeconds).ConfigureAwait(false);
            return Results.BadRequest(new { code = intentRejection.Code, error = intentRejection.Message });
        }

        if (!IntakeRequestPolicy.TryResolveDialogueContinue(request.Query["dialogue"], out bool continueDialogue, out IntakeRejection? dialogueRejection))
        {
            await RecordTelemetryAsync(
                StatusCodes.Status400BadRequest,
                RequestOutcomes.Rejected,
                dialogueRejection!.Message,
                bytes.Length,
                audio.Duration.TotalSeconds).ConfigureAwait(false);
            return Results.BadRequest(new { code = dialogueRejection.Code, error = dialogueRejection.Message });
        }

        VoiceIntakeResult result;
        try
        {
            result = await voice.AcceptAsync(
                bytes,
                source,
                new AudioFormat(audio.SampleRate, audio.Channels, AudioEncoding.Wav),
                cancellationToken,
                intentHint,
                continueDialogue).ConfigureAwait(false);
        }
        catch (IntakeRejectionException ex)
        {
            await RecordTelemetryAsync(
                StatusCodes.Status400BadRequest,
                RequestOutcomes.Rejected,
                ex.Message,
                bytes.Length,
                audio.Duration.TotalSeconds).ConfigureAwait(false);
            return Results.BadRequest(new { code = ex.Code, error = ex.Message });
        }

        if (result.Intake is null)
        {
            await RecordTelemetryAsync(
                StatusCodes.Status422UnprocessableEntity,
                RequestOutcomes.Rejected,
                result.Error,
                bytes.Length,
                audio.Duration.TotalSeconds).ConfigureAwait(false);
            return Results.Json(
                new
                {
                    error = result.Error,
                    transcript = result.Transcription?.Text,
                    confidence = result.Transcription?.Confidence,
                    durationSec = audio.Duration.TotalSeconds,
                },
                statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        long durationMs = sw.ElapsedMilliseconds;
        long audioBytes = bytes.Length;
        double audioDurationSec = audio.Duration.TotalSeconds;
        Guid? classificationId = result.Intake.Route.Intent.JournalId;
        Guid? taskId = result.Intake.Task?.Id;
        string? intent = result.Intake.Route.Intent.Intent;

        await RecordTelemetryAsync(
            StatusCodes.Status200OK,
            RequestOutcomes.Ok,
            null,
            audioBytes,
            audioDurationSec,
            intent,
            taskId,
            classificationId).ConfigureAwait(false);

        if (classificationId is { } classId && classId != Guid.Empty)
        {
            try
            {
                await journal.AnnotateMetricsAsync(classId, audioBytes, audioDurationSec, durationMs, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("Kouki.Kagedama.Api").LogWarning(ex, "Не удалось обновить метрики в classifications.");
            }
        }

        var response = new VoiceResponse(
            result.Transcription?.Text,
            result.Transcription?.Confidence,
            audio.Duration.TotalSeconds,
            result.AudioPath,
            ApiMapping.ToResponse(result.Intake, settings.ConfidenceThreshold));

        return Results.Ok(response);
    }
}
