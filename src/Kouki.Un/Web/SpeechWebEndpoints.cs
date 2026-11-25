using Kouki.Kagedama.Contracts;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.Shimi.ServiceAbstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace Kouki.Un.Web;

/// <summary>
/// Голосовые эндпоинты модуля: <c>POST /api/transcribe</c> (WAV → текст) и
/// <c>POST /api/speech</c> (текст → WAV).
/// </summary>
/// <remarks>
/// Перенесены из ядра 1:1 (T149): пути, коды и тексты ошибок — контракт станции,
/// менять их нельзя. Оба маршрута в группе с политикой <c>api</c>, как в исходном хосте;
/// <c>/api/*</c> закрыт токеном на уровне хоста (fail-closed).
/// </remarks>
public static class SpeechWebEndpoints
{
    /// <summary>Объявляет голосовые маршруты модуля.</summary>
    /// <param name="endpoints">Маршрутизатор хоста.</param>
    /// <returns>Тот же маршрутизатор для цепочки вызовов.</returns>
    public static IEndpointRouteBuilder MapSpeechApi(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        RouteGroupBuilder api = endpoints.MapGroup(string.Empty).RequireRateLimiting("api");
        api.MapPost("/api/transcribe", TranscribeAsync);
        api.MapPost("/api/speech", SynthesizeAsync);

        return endpoints;
    }

    /// <summary>
    /// Распознаёт речь: WAV на входе, текст на выходе.
    /// </summary>
    /// <param name="request">Тело запроса с WAV.</param>
    /// <param name="transcriber">Распознавание (заглушка, если сборка без sherpa).</param>
    /// <param name="settings">Лимиты хоста на голосовую запись.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    private static async Task<IResult> TranscribeAsync(
        HttpRequest request,
        ISpeechTranscriber transcriber,
        IModuleHostSettings settings,
        CancellationToken cancellationToken)
    {
        if (transcriber is UnavailableSpeechTranscriber)
        {
            return Results.Json(
                new { error = UnavailableSpeechTranscriber.Reason },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        WavRequestReader.ReadResult wav = await WavRequestReader.ReadAsync(request, settings, cancellationToken).ConfigureAwait(false);

        if (wav.Error is not null)
        {
            return wav.Error;
        }

        byte[] bytes = wav.Bytes;
        WavAudio audio = wav.Audio!;

        TranscriptionResult transcription = await transcriber.TranscribeAsync(
            new MemoryStream(bytes, writable: false),
            new AudioFormat(audio.SampleRate, audio.Channels, AudioEncoding.Wav),
            cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(transcription.Text))
        {
            return Results.Json(
                new { error = "Речь не распознана.", durationSec = audio.Duration.TotalSeconds },
                statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        return Results.Ok(new
        {
            transcript = transcription.Text,
            confidence = transcription.Confidence,
            durationSec = audio.Duration.TotalSeconds,
        });
    }

    /// <summary>
    /// Озвучивает текст: станция и бот забирают WAV 16 кГц моно и играют его.
    /// </summary>
    /// <param name="request">Текст для синтеза.</param>
    /// <param name="synthesizer">Голос (заглушка, если сборка без sherpa).</param>
    /// <param name="loggerFactory">Фабрика логгеров.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    private static async Task<IResult> SynthesizeAsync(
        SpeechRequest? request,
        ISpeechSynthesizer synthesizer,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Text))
        {
            return Results.BadRequest(new { error = "Поле 'text' обязательно." });
        }

        if (request.Voice is not null)
        {
            if (string.IsNullOrWhiteSpace(request.Voice))
            {
                return Results.BadRequest(new { error = "Поле 'voice' пустое: нечего выбирать." });
            }

            if (!SpeechVoiceResolver.TryValidateVoiceName(request.Voice, out string? voiceError))
            {
                return Results.BadRequest(new { error = voiceError });
            }
        }

        if (!synthesizer.IsConfigured)
        {
            return Results.Json(
                new { error = synthesizer.UnavailableReason ?? "Озвучивание не подключено." },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        try
        {
            SpeechSynthesisResult result = await synthesizer
                .SynthesizeAsync(request.Text, request.Voice, cancellationToken)
                .ConfigureAwait(false);

            return Results.File(result.Wav, "audio/wav", "speech.wav");
        }
        catch (ArgumentException ex)
        {
            loggerFactory.CreateLogger("Kouki.Un")
                .LogWarning("Ошибка выбора голоса для синтеза: {Error}", ex.Message);
            return Results.BadRequest(new { error = ex.Message });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Results.Json(
                new { error = $"Не удалось озвучить: {ex.Message}" },
                statusCode: StatusCodes.Status500InternalServerError);
        }
    }
}
