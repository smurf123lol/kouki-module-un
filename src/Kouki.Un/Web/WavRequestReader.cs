using Kouki.Kagedama.Contracts;
using Kouki.Kagedama.Contracts.Modules;
using Microsoft.AspNetCore.Http;

namespace Kouki.Un.Web;

/// <summary>
/// Общее чтение WAV из тела HTTP-запроса для <c>/api/transcribe</c> и <c>/api/voice</c>.
/// </summary>
internal static class WavRequestReader
{
    public sealed record ReadResult(IResult? Error, string? ErrorMessage, int? StatusCode, byte[] Bytes, WavAudio? Audio);

    public static async Task<ReadResult> ReadAsync(
        HttpRequest request,
        IModuleHostSettings settings,
        CancellationToken cancellationToken)
    {
        if (request.ContentLength is long declared && declared > settings.MaxVoiceBytes)
        {
            string msg = $"Запись больше {settings.MaxVoiceBytes} байт.";
            return new ReadResult(
                Results.Json(new { error = msg }, statusCode: StatusCodes.Status413PayloadTooLarge),
                msg,
                StatusCodes.Status413PayloadTooLarge,
                [],
                null);
        }

        using var buffer = new MemoryStream();
        byte[] chunk = new byte[81920];
        int read;

        while ((read = await request.Body.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > settings.MaxVoiceBytes)
            {
                string msg = $"Запись больше {settings.MaxVoiceBytes} байт.";
                return new ReadResult(
                    Results.Json(new { error = msg }, statusCode: StatusCodes.Status413PayloadTooLarge),
                    msg,
                    StatusCodes.Status413PayloadTooLarge,
                    [],
                    null);
            }

            buffer.Write(chunk, 0, read);
        }

        byte[] bytes = buffer.ToArray();

        if (bytes.Length == 0)
        {
            string msg = "Пустое тело запроса: ожидался WAV.";
            return new ReadResult(Results.BadRequest(new { error = msg }), msg, StatusCodes.Status400BadRequest, [], null);
        }

        if (!WavReader.TryParse(bytes, out WavAudio? audio, out string? wavError) || audio is null)
        {
            string msg = wavError ?? "Ошибка формата WAV.";
            return new ReadResult(
                Results.Json(new { error = msg }, statusCode: StatusCodes.Status415UnsupportedMediaType),
                msg,
                StatusCodes.Status415UnsupportedMediaType,
                bytes,
                null);
        }

        if (audio.Duration > TimeSpan.FromSeconds(settings.MaxVoiceSeconds))
        {
            string msg = $"Запись длиннее {settings.MaxVoiceSeconds} с.";
            return new ReadResult(
                Results.Json(new { error = msg }, statusCode: StatusCodes.Status413PayloadTooLarge),
                msg,
                StatusCodes.Status413PayloadTooLarge,
                bytes,
                audio);
        }

        return new ReadResult(null, null, null, bytes, audio);
    }
}
