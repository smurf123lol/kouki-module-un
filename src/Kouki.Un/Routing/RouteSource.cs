namespace Kouki.Un.Routing;

/// <summary>
/// Целевой источник поиска для ответа на вопрос.
/// </summary>
public enum RouteSource
{
    /// <summary>Прямой ответ без обращения к внешним источникам (приветствия, вычисления, рассуждения).</summary>
    Direct,

    /// <summary>Поиск по личной базе заметок Obsidian.</summary>
    Notes,

    /// <summary>Поиск в сети через агрегатор SearXNG.</summary>
    Web,

    /// <summary>Гибридный поиск: сопоставление личных заметок с внешней сетью.</summary>
    Hybrid
}
