namespace Kouki.Un.Routing;

/// <summary>
/// Результат классификации и маршрутизации вопроса.
/// </summary>
/// <param name="Source">Определённый источник.</param>
/// <param name="NotesQuery">Очищенный поисковый запрос для заметок (если применимо).</param>
/// <param name="WebQuery">Очищенный поисковый запрос для веб-поиска (если применимо).</param>
/// <param name="Confidence">Уверенность маршрутизации (0.0 .. 1.0).</param>
public sealed record QueryRoute(
    RouteSource Source,
    string? NotesQuery = null,
    string? WebQuery = null,
    double Confidence = 1.0);
