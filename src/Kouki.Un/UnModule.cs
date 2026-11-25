using System.Reflection;
using System.Text.Json.Nodes;
using Kouki.Kagedama.Contracts;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.Mugura.DependencyInjection;
using Kouki.PluginHost;
using Kouki.Shimi.Context;
using Kouki.Shimi.ServiceAbstractions;
using Kouki.Un.Commands;
using Kouki.Un.Routing;
using Kouki.Un.Web;
using Kouki.Un.WebSearch;
using Kouki.Yasabi;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Kouki.Un;

/// <summary>
/// Модуль входного канала «Ун»: распознавание и озвучивание (<c>/api/transcribe</c>, <c>/api/speech</c>),
/// голосовой и текстовый приём (<c>/api/voice</c>, <c>/api/intake</c>, <c>/api/classify</c>),
/// классификация, теги, RAG-маршрутизация и команда <c>ask</c>.
/// </summary>
public sealed class UnModule : IKoukiWebModule
{
    /// <inheritdoc />
    public string Id => "un";

    /// <inheritdoc />
    public Version Version { get; } = new(0, 1, 0);

    /// <inheritdoc />
    public int ApiVersion => KoukiModuleContract.Version;

    /// <inheritdoc />
    public IReadOnlyCollection<Assembly> CommandAssemblies { get; } =
        new[] { typeof(IntakeCommandHandler).Assembly };

    /// <inheritdoc />
    public IReadOnlyCollection<ModuleToolDescriptor> McpTools { get; } = new[]
    {
        new ModuleToolDescriptor(
            "kouki_add_task",
            "Создаёт задачу из свободной фразы: классифицирует её, а если фраза оказалась командой («покажи задачи») — исполняет команду, не создавая задачу.",
            ToolSchema(new[] { ("text", "string", "Фраза человека, например «запиши задачу купить хлеб».") }, required: "text"),
            "intake"),
    };

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        SpeechOptions options = SpeechOptions.FromEnvironment();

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

        services.TryAddSingleton(sp =>
        {
            IModuleHostSettings host = sp.GetRequiredService<IModuleHostSettings>();
            return new IntakeOptions
            {
                ConfidenceThreshold = host.ConfidenceThreshold,
                DefaultSource = host.DefaultSource,
                TagMode = host.TagMode,
                TagModeBySource = host.TagModeBySource,
                AsyncModelTagging = true,
            };
        });
        services.TryAddSingleton<ITaskTagGenerator>(NullTaskTagGenerator.Instance);
        services.TryAddSingleton(sp => new TaskIntakeService(
            sp.GetRequiredService<IIntentClassifier>(),
            sp.GetRequiredService<IIntentRouter>(),
            sp.GetRequiredService<ITaskStore>(),
            sp.GetRequiredService<IActionLog>(),
            sp.GetRequiredService<IContextRegistry>(),
            sp.GetRequiredService<IntakeOptions>(),
            sp.GetRequiredService<IClassificationJournal>(),
            sp.GetService<IUnitOfWork>(),
            sp.GetService<ITagStore>(),
            sp.GetService<IQuestionStore>(),
            sp.GetService<ITaskTagGenerator>(),
            sp.GetService<ITaskFactory>()));
        services.TryAddSingleton<ITaskIntake>(sp => new TaskIntakeAdapter(sp.GetRequiredService<TaskIntakeService>()));

        services.TryAddSingleton<IAudioStore>(sp => new FileAudioStore(
            sp.GetRequiredService<IModuleHostSettings>().AudioDirectory!,
            sp.GetRequiredService<IClassificationJournal>(),
            sp.GetRequiredService<ILogger<FileAudioStore>>()));

        services.TryAddSingleton(sp => new VoiceIntakeService(
            sp.GetRequiredService<ISpeechTranscriber>(),
            sp.GetRequiredService<ITaskIntake>(),
            sp.GetRequiredService<ILogger<VoiceIntakeService>>(),
            sp.GetRequiredService<IModuleHostSettings>().StoreAudio
                ? sp.GetRequiredService<IAudioStore>()
                : null));

        services.TryAddSingleton<IQueryRouter, QueryRouter>();
        services.TryAddSingleton<ISearXngClient>(sp =>
        {
            HttpClient httpClient = sp.GetService<HttpClient>() ?? new HttpClient();
            return new SearXngClient(httpClient);
        });

        services.AddMugura(typeof(IntakeCommandHandler).Assembly);
        services.AddSingleton<IModuleLifecycle, AudioRetentionService>();
    }

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapSpeechApi();
        endpoints.MapIntakeVoiceApi();
    }

    private static JsonObject ToolSchema((string Name, string Type, string Description)[] properties, string? required = null)
    {
        var props = new JsonObject();
        foreach ((string name, string type, string description) in properties)
        {
            props[name] = new JsonObject { ["type"] = type, ["description"] = description };
        }

        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = props,
            ["additionalProperties"] = false,
        };

        if (!string.IsNullOrWhiteSpace(required))
        {
            var names = new JsonArray();
            foreach (string name in required!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                names.Add(name);
            }

            schema["required"] = names;
        }

        return schema;
    }
}
