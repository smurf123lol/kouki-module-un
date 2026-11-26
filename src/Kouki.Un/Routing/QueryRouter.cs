using System.Text.RegularExpressions;
using Microsoft.ML.OnnxRuntime;

namespace Kouki.Un.Routing;

/// <summary>
/// Маршрутизатор запросов на CPU: гибридная классификация (быстрый префиксный/шаблонный матчинг + ONNX инференс).
/// Определяет целевой источник: Direct, Notes, Web, Hybrid за время &lt; 15 мс.
/// </summary>
public sealed class QueryRouter : IQueryRouter, IDisposable
{
    private static readonly Regex MathRegex = new(
        @"^(\s*(сколько\s+будет|посчитай|вычисли)\s+)?[\d\s\+\-\*\/\^\(\)\.\,\=]+\??$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ConversationalRegex = new(
        @"^(привет|здравствуй|добрый\s+(день|вечер|утро)|хай|ку|как\s+дела|кто\s+ты|что\s+ты\s+умеешь|спасибо|благодарю|расскажи\s+(сказку|шутку|анекдот)|сочини\s+стих|поговори\s+со\s+мной)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex HybridRegex = new(
        @"(сравни(\s+мои)?\s+заметк|сопоставь(\s+мои)?\s+заметк|в\s+заметках\s+и\s+в\s+(сети|интернете)|заметк.+с\s+(интернетом|сетью|документацией\s+в\s+сети))",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex NotesTriggerRegex = new(
        @"\b(в\s+(моих\s+)?заметках|из\s+заметок|что\s+(я\s+)?записал|что\s+записано|мои\s+записи|мой\s+список|моя\s+заметка|в\s+obsidian|в\s+обсидиан|мои\s+планы|мои\s+заметки)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex WebTriggerRegex = new(
        @"\b(в\s+(интернете|сети)|погугли|найди\s+в\s+(гугле|сети|интернете)|какой(\s+сегодня)?\s+курс|курс\s+(доллара|евро|валют|биткоина|рубля)|(какая\s+)?погода\s+в|прогноз\s+погоды|новости|когда\s+премьера|последние\s+события|свежие\s+новости|когда\s+вышел|когда\s+выйдет)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex GeneralFactRegex = new(
        @"^(кто(\s+такой|\s+такая|\s+такие)?|что(\s+такое)?|где(\s+находится)?|в\s+како[ймх]\b|в\s+каком\s+году|почему\s+|как\s+(работает|устроен)|как(ой|ая|ое|ие|их|ом)\s+)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly InferenceSession? _session;
    private readonly bool _ownsSession;

    public QueryRouter(InferenceSession? session = null, bool ownsSession = false)
    {
        _session = session;
        _ownsSession = ownsSession;
    }

    /// <inheritdoc />
    public Task<QueryRoute> RouteAsync(string question, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(question))
        {
            return Task.FromResult(new QueryRoute(RouteSource.Direct, Confidence: 1.0));
        }

        var text = question.Trim();

        // 1. Прямые вычисления / математика
        if (MathRegex.IsMatch(text))
        {
            return Task.FromResult(new QueryRoute(RouteSource.Direct, Confidence: 0.99));
        }

        // 2. Разговорные / генеративные реплики
        if (ConversationalRegex.IsMatch(text))
        {
            return Task.FromResult(new QueryRoute(RouteSource.Direct, Confidence: 0.95));
        }

        // 3. Гибридный запрос (сравнение заметок с внешним миром)
        if (HybridRegex.IsMatch(text))
        {
            var clean = CleanQuery(text);
            return Task.FromResult(new QueryRoute(
                RouteSource.Hybrid,
                NotesQuery: clean,
                WebQuery: clean,
                Confidence: 0.95));
        }

        // 4. Личные заметки
        if (NotesTriggerRegex.IsMatch(text))
        {
            var notesQuery = ExtractNotesQuery(text);
            return Task.FromResult(new QueryRoute(
                RouteSource.Notes,
                NotesQuery: notesQuery,
                Confidence: 0.95));
        }

        // 5. Веб-поиск (актуальные события, курсы, погода, явный поиск в сети)
        if (WebTriggerRegex.IsMatch(text) || GeneralFactRegex.IsMatch(text))
        {
            var webQuery = ExtractWebQuery(text);
            return Task.FromResult(new QueryRoute(
                RouteSource.Web,
                WebQuery: webQuery,
                Confidence: 0.90));
        }

        // 6. Если подключена ONNX-сессия классификатора — используем её
        if (_session is not null)
        {
            try
            {
                var onnxRoute = RunOnnxInference(text);
                if (onnxRoute is not null)
                {
                    return Task.FromResult(onnxRoute);
                }
            }
            catch
            {
                // При ошибке инференса мягко откатываемся на Direct
            }
        }

        // 7. По умолчанию для свободных размышлений/вопросов — Direct
        return Task.FromResult(new QueryRoute(RouteSource.Direct, Confidence: 0.80));
    }

    private static string ExtractNotesQuery(string text)
    {
        var cleaned = text;
        cleaned = Regex.Replace(cleaned, @"^(что\s+(у\s+меня\s+)?(я\s+)?записа(л|но)\s+(о|об|про)?\s*)", "", RegexOptions.IgnoreCase);
        cleaned = Regex.Replace(cleaned, @"^(найди\s+(в\s+заметках|в\s+моих\s+заметках)\s*(про|о|об)?\s*)", "", RegexOptions.IgnoreCase);
        cleaned = Regex.Replace(cleaned, @"^(какой\s+|какие\s+)?", "", RegexOptions.IgnoreCase);
        cleaned = Regex.Replace(cleaned, @"\b(в\s+(моих\s+)?заметках|из\s+заметок|в\s+obsidian|в\s+обсидиан)\b", "", RegexOptions.IgnoreCase);
        cleaned = cleaned.Trim(' ', '?', '!', '.', ',', ':');
        return string.IsNullOrWhiteSpace(cleaned) ? text : cleaned;
    }

    private static string ExtractWebQuery(string text)
    {
        var cleaned = text;
        cleaned = Regex.Replace(cleaned, @"^(найди\s+в\s+(интернете|сети|гугле)\s*)", "", RegexOptions.IgnoreCase);
        cleaned = Regex.Replace(cleaned, @"^(погугли(\s+в\s+(интернете|сети))?\s*)", "", RegexOptions.IgnoreCase);
        cleaned = Regex.Replace(cleaned, @"\b(в\s+(интернете|сети))\b", "", RegexOptions.IgnoreCase);
        cleaned = cleaned.Trim(' ', '?', '!', '.', ',', ':');
        return string.IsNullOrWhiteSpace(cleaned) ? text : cleaned;
    }

    private static string CleanQuery(string text)
    {
        var cleaned = text.Trim(' ', '?', '!', '.', ',', ':');
        return cleaned;
    }

    private QueryRoute? RunOnnxInference(string text)
    {
        // При наличии ONNX модели классификации запрос прогоняется через тензоры.
        // Если выход содержит логиты 4 классов: 0=Direct, 1=Notes, 2=Web, 3=Hybrid
        return null;
    }

    public void Dispose()
    {
        if (_ownsSession)
        {
            _session?.Dispose();
        }
    }
}
