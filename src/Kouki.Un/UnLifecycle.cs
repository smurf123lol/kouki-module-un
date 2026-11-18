using Kouki.Kagedama.Contracts.Modules;
using Kouki.Shimi.ServiceAbstractions;
using Microsoft.Extensions.Logging;

namespace Kouki.Un;

/// <summary>
/// Жизненный цикл модуля <c>un</c>: проверка моделей/заглушек и лог настроек на старте,
/// аккуратная остановка.
/// </summary>
/// <remarks>
/// Регистрируется в <see cref="UnModule.ConfigureServices"/> как
/// <c>IModuleLifecycle</c>: загрузчик переносит дескриптор в DI хоста с ключом = id
/// модуля и вызывает <see cref="StartAsync"/> до маппинга маршрутов (T146). Поэтому
/// лог о том, поднялись ли модели, попадает в стартап-лог, а не в первый запрос.
/// Нативные ресурсы sherpa живут в DI-синглтонах хоста; их освобождает провайдер при
/// остановке — вручную не dispose'им, иначе двойное освобождение нативной библиотеки.
/// </remarks>
public sealed class UnLifecycle : IModuleLifecycle
{
    private readonly ISpeechTranscriber _transcriber;
    private readonly ISpeechSynthesizer _synthesizer;
    private readonly SpeechOptions _options;
    private readonly SpeechRegistration.Result _registration;
    private readonly ILogger<UnLifecycle> _logger;

    private readonly object _gate = new();
    private bool _running;

    /// <summary>Создаёт жизненный цикл модуля.</summary>
    /// <param name="transcriber">Распознавание речи (заглушка или sherpa).</param>
    /// <param name="synthesizer">Озвучивание (заглушка или sherpa).</param>
    /// <param name="options">Настройки из env.</param>
    /// <param name="registration">Итог регистрации: причины отключения для логов.</param>
    /// <param name="logger">Логгер модуля.</param>
    public UnLifecycle(
        ISpeechTranscriber transcriber,
        ISpeechSynthesizer synthesizer,
        SpeechOptions options,
        SpeechRegistration.Result registration,
        ILogger<UnLifecycle> logger)
    {
        ArgumentNullException.ThrowIfNull(transcriber);
        ArgumentNullException.ThrowIfNull(synthesizer);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentNullException.ThrowIfNull(logger);

        _transcriber = transcriber;
        _synthesizer = synthesizer;
        _options = options;
        _registration = registration;
        _logger = logger;
    }

    /// <summary>Запущен ли модуль.</summary>
    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _running;
            }
        }
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (_running)
            {
                return Task.CompletedTask;
            }

            _running = true;
        }

        _logger.LogInformation("un: настройки слуха — {Settings}.", _options.Describe());

        // Проверка моделей не валит модуль: без модели распознавание просто отвечает 503.
        if (!SpeechModelCheck.TryValidate(_options.ModelDirectory.Value, out string? modelProblem))
        {
            _logger.LogWarning(
                "un: модель распознавания не найдена — {Problem}. /api/transcribe будет отвечать 503.",
                modelProblem);
        }

        if (_registration.SpeechFallbackReason is { } speechReason)
        {
            _logger.LogWarning(
                "un: распознавание речи выключено — {Reason}. /api/transcribe будет отвечать 503.",
                speechReason);
        }
        else if (_transcriber is UnavailableSpeechTranscriber)
        {
            _logger.LogInformation(
                "un: распознавание речи на заглушке — {Reason}",
                UnavailableSpeechTranscriber.Reason);
        }
        else
        {
            _logger.LogInformation("un: распознавание речи поднято.");
        }

        if (_registration.VoiceFallbackReason is { } voiceReason)
        {
            _logger.LogWarning(
                "un: озвучивание выключено — {Reason}. /api/speech будет отвечать 503.",
                voiceReason);
        }
        else if (_synthesizer is UnavailableSpeechSynthesizer stub)
        {
            _logger.LogInformation(
                "un: озвучивание на заглушке — {Reason}",
                stub.UnavailableReason ?? UnavailableSpeechSynthesizer.Reason);
        }
        else
        {
            _logger.LogInformation("un: озвучивание поднято.");
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!_running)
            {
                return Task.CompletedTask;
            }

            _running = false;
        }

        _logger.LogInformation("un: модуль остановлен.");
        return Task.CompletedTask;
    }
}
