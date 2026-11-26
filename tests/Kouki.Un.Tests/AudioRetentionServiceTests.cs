using Kouki.Kagedama.Contracts;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.Un;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kouki.Un.Tests;

/// <summary>
/// T146: чистка аудио живёт на <see cref="IModuleLifecycle"/>, а не на <c>BackgroundService</c>:
/// старт не блокирует хост, повторный старт идемпотентен, остановка дожидается цикла.
/// </summary>
public sealed class AudioRetentionServiceTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "kouki-questions-tests", "retention-" + Guid.NewGuid().ToString("N"));

    public AudioRetentionServiceTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Временный каталог мог остаться занят файловой системой — тест это не ломает.
        }
    }

    [Fact]
    public void ConfigureServices_registers_lifecycle_and_forbids_hosted_service()
    {
        ServiceCollection services = new();
        services.AddLogging();
        new UnModule().ConfigureServices(services);
        services.AddSingleton<IModuleHostSettings>(new FakeSettings(_directory));
        services.AddSingleton<ILogger<AudioRetentionService>>(
            NullLogger<AudioRetentionService>.Instance);

        Assert.Contains(
            services,
            descriptor => descriptor.ServiceType == typeof(IModuleLifecycle)
                && descriptor.ImplementationType == typeof(AudioRetentionService));
        Assert.DoesNotContain(
            services,
            descriptor => descriptor.ServiceType.FullName == "Microsoft.Extensions.Hosting.IHostedService");

        using ServiceProvider provider = services.BuildServiceProvider();
        IModuleLifecycle[] lifecycles = provider.GetServices<IModuleLifecycle>().ToArray();
        Assert.Contains(lifecycles, item => item is AudioRetentionService);
    }

    [Fact]
    public async Task Start_sweeps_immediately_and_stop_finishes_without_hanging()
    {
        CountingAudioStore store = new();
        ServiceProvider provider = BuildProvider(store);
        AudioRetentionService service = CreateService(provider, sweepInterval: TimeSpan.FromHours(1));

        await service.StartAsync(CancellationToken.None);
        Assert.True(service.IsRunning);
        await WaitUntilAsync(() => store.Calls >= 2, "первая чистка");

        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(5));
        await service.StopAsync(stop.Token);

        Assert.False(service.IsRunning);
        Assert.True(stop.IsCancellationRequested == false);
        int callsAfterStop = store.Calls;
        await Task.Delay(100);
        Assert.Equal(callsAfterStop, store.Calls);
        await service.StopAsync(CancellationToken.None); // повторная остановка — no-op
        Assert.False(service.IsRunning);
    }

    [Fact]
    public async Task Repeated_start_is_idempotent()
    {
        CountingAudioStore store = new();
        ServiceProvider provider = BuildProvider(store);
        AudioRetentionService service = CreateService(provider, sweepInterval: TimeSpan.FromHours(1));

        await service.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => store.Calls >= 2, "первая чистка");

        await service.StartAsync(CancellationToken.None);
        Assert.True(service.IsRunning);
        await Task.Delay(150);
        Assert.Equal(2, store.Calls);

        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(5));
        await service.StopAsync(stop.Token);
        Assert.False(service.IsRunning);
    }

    [Fact]
    public async Task Stop_without_start_is_noop()
    {
        CountingAudioStore store = new();
        ServiceProvider provider = BuildProvider(store);
        AudioRetentionService service = CreateService(provider, sweepInterval: TimeSpan.FromHours(1));

        await service.StopAsync(CancellationToken.None);

        Assert.False(service.IsRunning);
        Assert.Equal(0, store.Calls);
    }

    [Fact]
    public async Task Start_after_stop_runs_new_loop()
    {
        CountingAudioStore store = new();
        ServiceProvider provider = BuildProvider(store);
        AudioRetentionService service = CreateService(provider, sweepInterval: TimeSpan.FromHours(1));

        await service.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => store.Calls >= 2, "первая чистка");
        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(5));
        await service.StopAsync(stop.Token);

        int callsBeforeRestart = store.Calls;
        await service.StartAsync(CancellationToken.None);
        Assert.True(service.IsRunning);
        await WaitUntilAsync(() => store.Calls >= callsBeforeRestart + 2, "чистка после перезапуска");

        using CancellationTokenSource stop2 = new(TimeSpan.FromSeconds(5));
        await service.StopAsync(stop2.Token);
        Assert.False(service.IsRunning);
    }

    private AudioRetentionService CreateService(IServiceProvider provider, TimeSpan sweepInterval)
        => new(
            provider,
            new FakeSettings(_directory),
            NullLogger<AudioRetentionService>.Instance,
            sweepInterval);

    private static ServiceProvider BuildProvider(CountingAudioStore store)
    {
        ServiceCollection services = new();
        services.AddSingleton<IAudioStore>(store);
        services.AddSingleton<IModuleHostSettings>(new FakeSettings(
            Path.Combine(Path.GetTempPath(), "kouki-questions-tests")));
        return services.BuildServiceProvider();
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTimeOffset.UtcNow > deadline)
            {
                Assert.Fail($"Не дождались: {what}");
            }

            await Task.Delay(10);
        }
    }

    private sealed class FakeSettings : IModuleHostSettings
    {
        public FakeSettings(string audioDirectory) => AudioDirectory = audioDirectory;

        public string HostKind => "api";

        public string DefaultSource => "dashboard";

        public double ConfidenceThreshold => 0.5;

        public int MaxTextLength => 4096;

        public string TagMode => "keep";

        public IReadOnlyDictionary<string, string> TagModeBySource =>
            new Dictionary<string, string>(StringComparer.Ordinal);

        public bool RequestLogEnabled => false;

        public int RequestLogMaxRows => 1000;

        public string? AudioDirectory { get; }

        public long AudioMaxBytes => 0;

        public int AudioRetentionDays => 7;

        public int AudioLabeledRetentionDays => 3;

        public long MaxVoiceBytes => 16 * 1024 * 1024;

        public int MaxVoiceSeconds => 60;

        public bool StoreAudio => true;
    }

    private sealed class CountingAudioStore : IAudioStore
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public Task<string> SaveAsync(byte[] wav, string source, CancellationToken cancellationToken = default)
            => Task.FromResult(string.Empty);

        public Task<int> RemoveLabeledAsync(
            DateTimeOffset? labeledBefore = null,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(0);
        }

        public Task<int> RemoveOlderThanAsync(
            DateTimeOffset cutoff,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(0);
        }
    }
}
