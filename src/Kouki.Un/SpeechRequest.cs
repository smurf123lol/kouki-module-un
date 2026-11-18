namespace Kouki.Un;

/// <summary>
/// Запрос озвучивания: текст и, необязательно, голос.
/// </summary>
/// <param name="Text">Что произнести.</param>
/// <param name="Voice">Имя голоса; <c>null</c> — голос по умолчанию.</param>
/// <remarks>
/// Локальная копия DTO (T149 §2.2): станционный контракт <c>/api/speech</c> не меняется,
/// но сам тип больше не нужен в Contracts — он используется только модулем.
/// </remarks>
public sealed record SpeechRequest(string Text, string? Voice = null);
