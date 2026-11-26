namespace Kouki.Un.Routing;

/// <summary>
/// Маршрутизатор вопросов по источникам фактов.
/// </summary>
public interface IQueryRouter
{
    /// <summary>
    /// Анализирует вопрос и определяет источники для обогащения контекста.
    /// </summary>
    /// <param name="question">Исходный вопрос пользователя.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Маршрут с очищенными подзапросами.</returns>
    Task<QueryRoute> RouteAsync(string question, CancellationToken cancellationToken = default);
}
