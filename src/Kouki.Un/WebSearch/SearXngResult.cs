namespace Kouki.Un.WebSearch;

/// <summary>
/// Элемент выдачи поиска SearXNG.
/// </summary>
/// <param name="Title">Заголовок страницы или результата.</param>
/// <param name="Url">URL источника.</param>
/// <param name="Content">Текстовый сниппет / выжимка факта.</param>
/// <param name="Engine">Поисковый движок, вернувший результат (google, duckduckgo, wikipedia и т.д.).</param>
/// <param name="Score">Оценка релевантности (если предоставлена движком).</param>
public sealed record SearXngResult(
    string Title,
    string Url,
    string Content,
    string? Engine = null,
    double? Score = null);
