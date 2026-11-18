using System.Threading.RateLimiting;
using Kouki.Kagedama.Contracts.Modules;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kouki.Un.Tests;

/// <summary>
/// Тестовый хост модуля: минимальное приложение с той же политикой <c>api</c>,
/// что у настоящего хоста, и <see cref="UnModule"/> в роли сборки.
/// </summary>
internal sealed class SpeechTestHost : IAsyncDisposable
{
    private readonly WebApplication _app;

    private SpeechTestHost(WebApplication app, HttpClient client)
    {
        _app = app;
        Client = client;
    }

    /// <summary>Клиент к поднятому хосту.</summary>
    public HttpClient Client { get; }

    public static async Task<SpeechTestHost> StartAsync(
        IModuleHostSettings settings,
        Action<IServiceCollection>? configureServices = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        builder.Services.AddSingleton(settings);
        builder.Services.AddRateLimiter(options =>
        {
            options.AddFixedWindowLimiter("api", limiter =>
            {
                limiter.Window = TimeSpan.FromSeconds(10);
                limiter.PermitLimit = 1000;
                limiter.QueueLimit = 0;
            });
        });

        var module = new UnModule();
        module.ConfigureServices(builder.Services);

        // Дополнительные регистрации теста идут после модуля: они должны побеждать его заглушки.
        configureServices?.Invoke(builder.Services);

        WebApplication app = builder.Build();
        app.UseRateLimiter();
        module.MapEndpoints(app);

        await app.StartAsync();

        var addresses = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses;
        var client = new HttpClient { BaseAddress = new Uri(addresses.First()) };

        return new SpeechTestHost(app, client);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

/// <summary>Настройки хоста для тестов: только лимиты голосовой записи важны.</summary>
internal sealed class FakeModuleHostSettings : IModuleHostSettings
{
    public string HostKind => "api";

    public string DefaultSource => "dashboard";

    public double ConfidenceThreshold => 0.5;

    public int MaxTextLength => 4096;

    public string TagMode => "keep";

    public IReadOnlyDictionary<string, string> TagModeBySource => new Dictionary<string, string>();

    public bool RequestLogEnabled => false;

    public int RequestLogMaxRows => 1000;

    public string? AudioDirectory => null;

    public long AudioMaxBytes => 0;

    public int AudioRetentionDays => 7;

    public int AudioLabeledRetentionDays => 3;

    public long MaxVoiceBytes { get; init; } = 10 * 1024 * 1024;

    public int MaxVoiceSeconds { get; init; } = 60;

    public bool StoreAudio => true;
}
