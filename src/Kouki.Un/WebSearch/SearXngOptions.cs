namespace Kouki.Un.WebSearch;

/// <summary>
/// Настройки подключения к локальному инстансу SearXNG.
/// </summary>
public sealed class SearXngOptions
{
    /// <summary>
    /// Базовый URL сервиса SearXNG (например, http://127.0.0.1:8888).
    /// </summary>
    public string BaseUrl { get; set; } = "http://127.0.0.1:8888";

    /// <summary>
    /// Таймаут запроса поиска в секундах.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 10;

    /// <summary>
    /// Максимальное количество результатов поиска по умолчанию.
    /// </summary>
    public int MaxResults { get; set; } = 5;

    /// <summary>
    /// Язык поиска (по умолчанию "ru").
    /// </summary>
    public string DefaultLanguage { get; set; } = "ru";
}
