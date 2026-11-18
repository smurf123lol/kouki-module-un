using System.Globalization;

namespace Kouki.Un;

/// <summary>
/// Значение настройки слуха и источник, откуда оно взято.
/// </summary>
/// <param name="Value">Значение (для путей — абсолютный путь).</param>
/// <param name="Source">Имя переменной окружения либо <c>по умолчанию</c>.</param>
public sealed record SpeechSetting(string Value, string Source);

/// <summary>
/// Настройки слуха модуля <c>un</c>: env <c>Kouki__Speech__*</c> с фолбэком на
/// legacy-имена ядра (<c>Kouki__SpeechModelDirectory</c> и т. п.).
/// </summary>
/// <remarks>
/// Цепочка для каждой настройки: явная переменная модуля → legacy-переменная ядра →
/// значение по умолчанию. Источник сохраняется, чтобы стартап-лог показал, откуда
/// взялся каталог моделей: без этого «почему не видит модели» разбирается вслепую.
/// </remarks>
public sealed record SpeechOptions(
    SpeechSetting ModelDirectory,
    SpeechSetting Language,
    SpeechSetting VoiceDirectory,
    SpeechSetting Voice,
    SpeechSetting MaxLoadedVoices)
{
    /// <summary>Префикс переменных окружения модуля.</summary>
    public const string EnvironmentPrefix = "Kouki__Speech__";

    /// <summary>Префикс legacy-переменных ядра (имя настройки дописывается без разделителя).</summary>
    public const string LegacyEnvironmentPrefix = "Kouki__Speech";

    /// <summary>Каталог модели распознавания по умолчанию.</summary>
    public const string DefaultModelDirectory = "models";

    /// <summary>Язык распознавания по умолчанию.</summary>
    public const string DefaultLanguage = "ru";

    /// <summary>Каталог голосов синтеза по умолчанию.</summary>
    public const string DefaultVoiceDirectory = "models/tts";

    /// <summary>Голос по умолчанию.</summary>
    public const string DefaultVoice = "ru_RU-dmitri-medium";

    /// <summary>Сколько голосов держать загруженными по умолчанию.</summary>
    public const int DefaultMaxLoadedVoices = 2;

    /// <summary>Число загружаемых голосов (валидировано при чтении).</summary>
    public int MaxLoadedVoicesCount => int.Parse(MaxLoadedVoices.Value, CultureInfo.InvariantCulture);

    /// <summary>Читает настройки из окружения.</summary>
    /// <param name="read">Читатель переменных окружения; <c>null</c> — <see cref="Environment.GetEnvironmentVariable(string)"/>.</param>
    /// <returns>Настройки с источниками.</returns>
    /// <exception cref="InvalidOperationException">Некорректное значение <c>MaxLoadedVoices</c>.</exception>
    public static SpeechOptions FromEnvironment(Func<string, string?>? read = null)
    {
        read ??= Environment.GetEnvironmentVariable;

        SpeechSetting modelDirectory = ReadSetting(read, "ModelDirectory", DefaultModelDirectory, isPath: true);
        SpeechSetting language = ReadSetting(read, "Language", DefaultLanguage, isPath: false);
        SpeechSetting voiceDirectory = ReadSetting(read, "VoiceDirectory", DefaultVoiceDirectory, isPath: true);
        SpeechSetting voice = ReadSetting(read, "Voice", DefaultVoice, isPath: false);
        SpeechSetting maxLoadedVoices = ReadSetting(
            read,
            "MaxLoadedVoices",
            DefaultMaxLoadedVoices.ToString(CultureInfo.InvariantCulture),
            isPath: false);

        if (!int.TryParse(maxLoadedVoices.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) || parsed < 1)
        {
            throw new InvalidOperationException(
                $"Некорректное значение {maxLoadedVoices.Source} = '{maxLoadedVoices.Value}': ожидается целое число голосов >= 1.");
        }

        return new SpeechOptions(modelDirectory, language, voiceDirectory, voice, maxLoadedVoices);
    }

    /// <summary>Однострочное описание настроек для стартап-лога.</summary>
    /// <returns>Строка «модель … (источник), язык …».</returns>
    public string Describe()
        => $"модель {ModelDirectory.Value} ({ModelDirectory.Source}), язык {Language.Value} ({Language.Source}), " +
           $"голоса {VoiceDirectory.Value} ({VoiceDirectory.Source}), голос {Voice.Value} ({Voice.Source}), " +
           $"загружаемых голосов {MaxLoadedVoices.Value} ({MaxLoadedVoices.Source})";

    private static SpeechSetting ReadSetting(
        Func<string, string?> read,
        string name,
        string defaultValue,
        bool isPath)
    {
        string explicitName = EnvironmentPrefix + name;
        string legacyName = LegacyEnvironmentPrefix + name;

        string? value = read(explicitName);
        string source = explicitName;

        if (string.IsNullOrWhiteSpace(value))
        {
            value = read(legacyName);
            source = legacyName;
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            value = defaultValue;
            source = "по умолчанию";
        }

        string trimmed = value.Trim();
        if (isPath)
        {
            trimmed = ResolvePath(trimmed);
        }

        return new SpeechSetting(trimmed, source);
    }

    private static string ResolvePath(string value)
        => Path.IsPathRooted(value)
            ? Path.GetFullPath(value)
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, value));
}
