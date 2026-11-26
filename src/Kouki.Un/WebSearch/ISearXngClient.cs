namespace Kouki.Un.WebSearch;

/// <summary>
/// Клиент поиска через локальный агрегатор SearXNG.
/// </summary>
public interface ISearXngClient
{
    /// <summary>
    /// Выполняет веб-поиск по запросу и возвращает релевантные сниппеты.
    /// </summary>
    /// <param name="query">Поисковый запрос.</param>
    /// <param name="limit">Максимальное число возвращаемых результатов.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Список сниппетов.</returns>
    Task<IReadOnlyList<SearXngResult>> SearchAsync(
        string query,
        int? limit = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Ошибка взаимодействия с сервисом SearXNG.
/// </summary>
public class SearXngException : Exception
{
    public SearXngException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}
