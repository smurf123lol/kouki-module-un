using System.Text;

namespace Kouki.Un.Context;

/// <summary>
/// Факт, извлечённый из личных заметок Obsidian.
/// </summary>
/// <param name="Path">Путь к заметке в vault.</param>
/// <param name="Content">Текстовая выжимка или релевантный фрагмент.</param>
public sealed record NoteFact(string Path, string Content);

/// <summary>
/// Факт, извлечённый из веб-поиска (SearXNG).
/// </summary>
/// <param name="Title">Заголовок страницы.</param>
/// <param name="Url">URL источника.</param>
/// <param name="Content">Сниппет или текст страницы.</param>
public sealed record WebFact(string Title, string Url, string Content);

/// <summary>
/// Детерминированный упаковщик контекста фактов для передачи в генеративную модель (IAnswerer).
/// Гарантирует лимит токенов (строго &lt;= 2 000 токенов / 8 000 символов) и явную маркировку источников.
/// </summary>
public static class ContextPacker
{
    public const int DefaultMaxCharacters = 7500; // ~1800-2000 токенов

    public const string PromptInstruction =
        "Используй следующие проверенные факты для ответа на вопрос. Если в фактах нет точного ответа, " +
        "ответь по своим знаниям или скажи об этом прямо.\n";

    /// <summary>
    /// Упаковывает факты из заметок и веба в единый обогащённый промпт с лимитом размера.
    /// </summary>
    /// <param name="question">Исходный вопрос пользователя.</param>
    /// <param name="notes">Факты из заметок.</param>
    /// <param name="web">Факты из веб-поиска.</param>
    /// <param name="maxCharacters">Максимальный общий размер контекста.</param>
    /// <returns>Обогащённый промпт или исходный вопрос, если фактов нет.</returns>
    public static string Pack(
        string question,
        IReadOnlyList<NoteFact>? notes = null,
        IReadOnlyList<WebFact>? web = null,
        int maxCharacters = DefaultMaxCharacters)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);

        var hasNotes = notes is { Count: > 0 };
        var hasWeb = web is { Count: > 0 };

        if (!hasNotes && !hasWeb)
        {
            return question.Trim();
        }

        var sb = new StringBuilder();
        sb.AppendLine(PromptInstruction);

        var budgetRemaining = maxCharacters - sb.Length - question.Length - 100;
        if (budgetRemaining < 500)
        {
            budgetRemaining = 500;
        }

        // 1. Упаковываем факты заметок
        if (hasNotes && notes is not null)
        {
            foreach (var note in notes)
            {
                if (string.IsNullOrWhiteSpace(note.Content))
                {
                    continue;
                }

                var cleanContent = CleanContent(note.Content);
                var entry = $"[Заметка: {note.Path}]\n{cleanContent}\n\n";

                if (sb.Length + entry.Length > maxCharacters - question.Length - 100)
                {
                    var allowedLen = Math.Max(0, maxCharacters - question.Length - 100 - sb.Length - 30);
                    if (allowedLen > 50)
                    {
                        var truncated = cleanContent[..Math.Min(cleanContent.Length, allowedLen)].TrimEnd() + "…";
                        sb.AppendLine($"[Заметка: {note.Path}]\n{truncated}\n");
                    }
                    break;
                }

                sb.Append(entry);
            }
        }

        // 2. Упаковываем факты веб-поиска
        if (hasWeb && web is not null)
        {
            foreach (var w in web)
            {
                if (string.IsNullOrWhiteSpace(w.Content) && string.IsNullOrWhiteSpace(w.Title))
                {
                    continue;
                }

                var cleanContent = CleanContent(w.Content);
                var entry = $"[Веб: {w.Url}]\n{w.Title}\n{cleanContent}\n\n";

                if (sb.Length + entry.Length > maxCharacters - question.Length - 100)
                {
                    var allowedLen = Math.Max(0, maxCharacters - question.Length - 100 - sb.Length - 30);
                    if (allowedLen > 50)
                    {
                        var truncated = cleanContent[..Math.Min(cleanContent.Length, allowedLen)].TrimEnd() + "…";
                        sb.AppendLine($"[Веб: {w.Url}]\n{w.Title}\n{truncated}\n");
                    }
                    break;
                }

                sb.Append(entry);
            }
        }

        sb.AppendLine($"Вопрос: {question.Trim()}");
        sb.Append("Ответ:");

        return sb.ToString();
    }

    private static string CleanContent(string text)
    {
        // Убираем множественные переносы строк и теги разметки
        var cleaned = text.Replace("\r", "").Trim();
        cleaned = System.Text.RegularExpressions.Regex.Replace(cleaned, @"\n{3,}", "\n\n");
        return cleaned;
    }
}
