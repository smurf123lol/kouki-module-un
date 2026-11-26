using Kouki.Kagedama.Contracts;
using Kouki.Kagedama.Contracts.Modules;
using Microsoft.Extensions.Logging;

namespace Kouki.Un;

/// <summary>
/// Чистит голосовые записи по двум срокам из настроек: возраст записи
/// (<c>Kouki:AudioRetentionDays</c>) и возраст разметки (<c>Kouki:AudioLabeledRetentionDays</c>).
/// </summary>
/// <remarks>
/// <para>
/// Сроки — настройки, а не константы: запись нужна как материал для будущего обучения,
/// но держать её вечно на домашнем сервере незачем. <c>0</c> отключает соответствующий срок.
/// Размеченное аудио удаляется раньше обычного: датасет оно уже дало, а голос человека
/// в нём остаётся. Первая чистка идёт сразу при старте, дальше — раз в 12 часов.
/// </para>
/// <para>
/// T146: служба — <see cref="IModuleLifecycle"/>, а не <c>BackgroundService</c>
/// (<c>IHostedService</c> в модулях запрещён, загрузчик переводит такой модуль в
/// <c>failed</c>). <see cref="StartAsync"/> только запускает фоновый цикл и сразу
/// возвращается, чтобы старт хоста не ждал двенадцатичасового интервала;
/// <see cref="StopAsync"/> отменяет цикл и дожидается его завершения.
/// </para>
/// </remarks>
public sealed class AudioRetentionService : IModuleLifecycle
{
    /// <summary>Интервал между чистками, если хост/тест не задал иной.</summary>
    public static readonly TimeSpan DefaultSweepInterval = TimeSpan.FromHours(12);

    private readonly IServiceProvider _services;
    private readonly IModuleHostSettings _settings;
    private readonly ILogger<AudioRetentionService> _logger;
    private readonly TimeSpan _sweepInterval;
    private readonly object _gate = new();

    private CancellationTokenSource? _cancellation;
    private Task? _loop;

    /// <summary>
    /// Создаёт службу чистки.
    /// </summary>
    /// <param name="services">Провайдер: хранилище регистрируется лениво, чтобы не мешать старту.</param>
    /// <param name="settings">Настройки сервера.</param>
    /// <param name="logger">Лог.</param>
    /// <param name="sweepInterval">
    /// Интервал между чистками; <c>null</c> — <see cref="DefaultSweepInterval"/> (12 часов).
    /// Параметр нужен тестам, боевой хост его не задаёт.
    /// </param>
    public AudioRetentionService(
        IServiceProvider services,
        IModuleHostSettings settings,
        ILogger<AudioRetentionService> logger,
        TimeSpan? sweepInterval = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);

        TimeSpan interval = sweepInterval ?? DefaultSweepInterval;
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sweepInterval), interval, "Интервал чистки аудио должен быть больше нуля.");
        }

        _services = services;
        _settings = settings;
        _logger = logger;
        _sweepInterval = interval;
    }

    /// <summary>Работает ли сейчас фоновый цикл чистки.</summary>
    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _loop is not null;
            }
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Идемпотентен: повторный вызов при работающем цикле ничего не делает (T146 —
    /// модульный хост может перезапускать старт, а два цикла чистки не нужны).
    /// </remarks>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (_loop is not null)
            {
                return Task.CompletedTask;
            }

            _cancellation = new CancellationTokenSource();
            CancellationToken stoppingToken = _cancellation.Token;
            _loop = Task.Run(() => RunAsync(stoppingToken), CancellationToken.None);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Task? loop;
        CancellationTokenSource? cancellation;

        lock (_gate)
        {
            loop = _loop;
            cancellation = _cancellation;
            if (loop is null || cancellation is null)
            {
                return;
            }

            _loop = null;
            _cancellation = null;
        }

        cancellation.Cancel();

        try
        {
            // Таймаут остановки хоста не должен удерживать остановку: токен отменяет ожидание,
            // а цикл всё равно завершится по своей отмене.
            await loop.WaitAsync(cancellationToken).ConfigureAwait(false);
            cancellation.Dispose();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _ = loop.ContinueWith(_ => cancellation.Dispose(), TaskScheduler.Default);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Цикл чистки аудио завершился с ошибкой");
            cancellation.Dispose();
        }
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        // Поведение прежнего BackgroundService 1:1: первая чистка сразу при старте,
        // дальше — раз в интервал. Ошибка одной чистки не убивает цикл: остальные
        // сроки и следующий проход должны отработать.
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SweepAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "Чистка аудио по срокам не удалась");
            }

            try
            {
                await Task.Delay(_sweepInterval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task SweepAsync(CancellationToken cancellationToken)
    {
        IModuleHostSettings options = _settings;

        if (!options.StoreAudio)
        {
            return;
        }

        // Чистка по объёму не зависит от хранилища: она ходит напрямую по каталогу,
        // поэтому выполняется даже если IAudioStore ещё не зарегистрирован.
        if (options.AudioMaxBytes > 0)
        {
            SweepBySize(options);
        }

        IAudioStore? store = _services.GetService(typeof(IAudioStore)) as IAudioStore;
        if (store is null)
        {
            return;
        }

        if (options.AudioRetentionDays > 0)
        {
            DateTimeOffset cutoff = DateTimeOffset.UtcNow.AddDays(-options.AudioRetentionDays);
            await SweepOnceAsync(
                () => store.RemoveOlderThanAsync(cutoff, cancellationToken),
                $"Аудио старше {options.AudioRetentionDays} дн.",
                cancellationToken).ConfigureAwait(false);
        }

        if (options.AudioLabeledRetentionDays > 0)
        {
            DateTimeOffset labeledCutoff =
                DateTimeOffset.UtcNow.AddDays(-options.AudioLabeledRetentionDays);
            await SweepOnceAsync(
                () => store.RemoveLabeledAsync(labeledCutoff, cancellationToken),
                $"Аудио, размеченное более {options.AudioLabeledRetentionDays} дн. назад,",
                cancellationToken).ConfigureAwait(false);
        }

    }

    // Возраст не спасает, когда фраз много: смотрим суммарный объём и удаляем самое
    // старое, пока не влезем в предел. Ошибки файловой системы не валят приём.
    private void SweepBySize(IModuleHostSettings options)
    {
        try
        {
            if (!Directory.Exists(options.AudioDirectory))
            {
                return;
            }

            var files = new DirectoryInfo(options.AudioDirectory)
                .EnumerateFiles("*.wav", SearchOption.AllDirectories)
                .OrderBy(file => file.LastWriteTimeUtc)
                .ToList();

            long total = files.Sum(file => file.Length);
            if (total <= options.AudioMaxBytes)
            {
                return;
            }

            int removed = 0;
            long freed = 0;

            foreach (FileInfo file in files)
            {
                if (total <= options.AudioMaxBytes)
                {
                    break;
                }

                long size = file.Length;
                try
                {
                    file.Delete();
                    total -= size;
                    freed += size;
                    removed++;
                }
                catch (IOException ex)
                {
                    _logger.LogWarning(ex, "Аудио {Name}: удалить не удалось", file.Name);
                }
                catch (UnauthorizedAccessException ex)
                {
                    _logger.LogWarning(ex, "Аудио {Name}: нет доступа", file.Name);
                }
            }

            if (removed > 0)
            {
                _logger.LogInformation(
                    "Аудио по размеру: удалено {Count} файлов, освобождено {Freed} МБ (предел {Limit} МБ)",
                    removed,
                    freed / (1024 * 1024),
                    options.AudioMaxBytes / (1024 * 1024));
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Чистка аудио по размеру не удалась");
        }
    }

    private async Task SweepOnceAsync(
        Func<Task<int>> sweep,
        string what,
        CancellationToken cancellationToken)
    {
        try
        {
            int removed = await sweep().ConfigureAwait(false);
            if (removed > 0)
            {
                _logger.LogInformation("{What}: удалено {Count} записей", what, removed);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "{What}: чистка не удалась", what);
        }
    }
}
