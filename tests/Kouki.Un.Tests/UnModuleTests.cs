using Kouki.Kagedama.Contracts.Modules;
using Kouki.PluginHost;
using Kouki.Shimi.ServiceAbstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Kouki.Un.Tests;

/// <summary>
/// Модуль <c>un</c>: метаданные контракта, регистрация служб и жизненный цикл.
/// </summary>
public sealed class UnModuleTests
{
    [Fact]
    public void Module_metadata_matches_contract()
    {
        var module = new UnModule();

        Assert.Equal("un", module.Id);
        Assert.Equal(new Version(0, 1, 0), module.Version);
        Assert.Equal(KoukiModuleContract.Version, module.ApiVersion);
        Assert.Equal("Kouki.Un.UnModule", module.GetType().FullName);
        Assert.Equal("Kouki.Un", module.GetType().Assembly.GetName().Name);
        Assert.Single(module.CommandAssemblies);
        ModuleToolDescriptor addTaskTool = Assert.Single(module.McpTools);
        Assert.Equal("kouki_add_task", addTaskTool.Name);
        Assert.Equal("intake", addTaskTool.Command);
        Assert.IsAssignableFrom<IKoukiWebModule>(module);
    }

    [Fact]
    public void ConfigureServices_registers_speech_services_and_lifecycle()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        new UnModule().ConfigureServices(services);

        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.IsType<UnavailableSpeechTranscriber>(provider.GetRequiredService<ISpeechTranscriber>());
        Assert.IsType<UnavailableSpeechSynthesizer>(provider.GetRequiredService<ISpeechSynthesizer>());

        Assert.Contains(services, d => d.ServiceType == typeof(IModuleLifecycle) && d.ImplementationType == typeof(UnLifecycle));
        Assert.Contains(services, d => d.ServiceType == typeof(IModuleLifecycle) && d.ImplementationType == typeof(AudioRetentionService));
        Assert.NotNull(provider.GetRequiredService<SpeechOptions>());
        Assert.NotNull(provider.GetRequiredService<SpeechRegistration.Result>());
    }

    [Fact]
    public async Task Start_logs_settings_and_stop_is_idempotent()
    {
        var services = new ServiceCollection();
        var sink = new ListLoggerProvider();
        services.AddLogging(builder => builder.AddProvider(sink));
        services.AddSingleton<Kouki.Kagedama.Contracts.Modules.IModuleHostSettings>(new FakeModuleHostSettings());
        new UnModule().ConfigureServices(services);

        using ServiceProvider provider = services.BuildServiceProvider();
        UnLifecycle lifecycle = provider.GetServices<IModuleLifecycle>().OfType<UnLifecycle>().Single();

        await lifecycle.StartAsync(CancellationToken.None);
        await lifecycle.StartAsync(CancellationToken.None);

        Assert.Single(sink.Messages.Where(message => message.Contains("настройки слуха")));

        await lifecycle.StopAsync(CancellationToken.None);
        await lifecycle.StopAsync(CancellationToken.None);

        Assert.Single(sink.Messages.Where(message => message.Contains("модуль остановлен")));
    }

    private sealed class ListLoggerProvider : ILoggerProvider
    {
        private readonly object _gate = new();
        private readonly List<string> _messages = [];

        public List<string> Messages
        {
            get
            {
                lock (_gate)
                {
                    return [.. _messages];
                }
            }
        }

        public ILogger CreateLogger(string categoryName) => new ListLogger(this);

        public void Dispose()
        {
        }

        private sealed class ListLogger(ListLoggerProvider owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                lock (owner._gate)
                {
                    owner._messages.Add(formatter(state, exception));
                }
            }
        }
    }
}
