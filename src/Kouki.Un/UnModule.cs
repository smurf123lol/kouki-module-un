using System.Reflection;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.PluginHost;
using Kouki.Un.Web;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kouki.Un;

/// <summary>
/// Модуль слуха «Ун»: регистрирует распознавание и озвучивание и объявляет
/// HTTP-эндпоинты <c>/api/transcribe</c> и <c>/api/speech</c>.
/// </summary>
/// <remarks>
/// Абстракции слуха (<c>ISpeechTranscriber</c>/<c>ISpeechSynthesizer</c>) остаются
/// в <c>Shimi</c>, реализация переехала из ядра в этот модуль (T149). Жизненный цикл —
/// отдельный класс <see cref="UnLifecycle"/>: загрузчик переносит его в DI хоста
/// с ключом = <see cref="Id"/> и стартует до маппинга маршрутов (T146), поэтому
/// настройки проверяются до первого запроса.
/// </remarks>
public sealed class UnModule : IKoukiWebModule
{
    /// <summary>Идентификатор модуля; им же помечены его сервисы в host DI.</summary>
    public string Id => "un";

    /// <summary>Версия модуля.</summary>
    public Version Version { get; } = new(0, 1, 0);

    /// <summary>Версия контракта модулей, которую поддерживает модуль.</summary>
    public int ApiVersion => KoukiModuleContract.Version;

    /// <summary>Своих команд у модуля нет: слух — это голосовые эндпоинты.</summary>
    public IReadOnlyCollection<Assembly> CommandAssemblies => Array.Empty<Assembly>();

    /// <summary>MCP-инструментов модуль не публикует.</summary>
    public IReadOnlyCollection<ModuleToolDescriptor> McpTools => Array.Empty<ModuleToolDescriptor>();

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        SpeechOptions options = SpeechOptions.FromEnvironment();

        // Решение «поднимать ли sherpa и голос» — один раз на старте, как в исходном хосте:
        // заглушки регистрируются всегда, настоящие службы заменяют их только при валидных моделях.
        SpeechRegistration.Result registration = SpeechRegistration.AddSpeech(
            services,
            new SpeechRegistration.SpeechSettings(
                options.ModelDirectory.Value,
                options.Language.Value,
                options.VoiceDirectory.Value,
                options.Voice.Value,
                options.MaxLoadedVoicesCount));

        services.AddSingleton(options);
        services.AddSingleton(registration);
        services.AddSingleton<IModuleLifecycle, UnLifecycle>();
    }

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapSpeechApi();
    }
}
