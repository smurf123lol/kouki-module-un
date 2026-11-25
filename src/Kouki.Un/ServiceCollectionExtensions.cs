using Kouki.Kagedama.Contracts;
using Kouki.Mugura.DependencyInjection;
using Kouki.Shimi.Context;
using Kouki.Shimi.ServiceAbstractions;
using Kouki.Un.Commands;
using Kouki.Un.Routing;
using Kouki.Un.WebSearch;
using Kouki.Yasabi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Kouki.Un;

/// <summary>
/// Регистрация служб модуля «Ун»: распознавание и озвучивание речи, приём фраз, голосовой приём и ответы на вопросы.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Регистрирует заглушки распознавания и синтеза речи.
    /// </summary>
    public static IServiceCollection AddUn(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ISpeechTranscriber, UnavailableSpeechTranscriber>();
        services.TryAddSingleton<ISpeechSynthesizer, UnavailableSpeechSynthesizer>();
        return services;
    }

    /// <summary>
    /// Добавляет приём фраз, голосовой приём, хранилище аудио и команду <c>ask</c>.
    /// </summary>
    public static IServiceCollection AddUnIntakeAndAsk(
        this IServiceCollection services,
        IntakeOptions? intakeOptions = null,
        string audioDirectory = "audio",
        bool storeAudio = true)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(intakeOptions ?? new IntakeOptions());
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
            audioDirectory,
            sp.GetRequiredService<IClassificationJournal>(),
            sp.GetRequiredService<ILogger<FileAudioStore>>()));

        services.TryAddSingleton(sp => new VoiceIntakeService(
            sp.GetRequiredService<ISpeechTranscriber>(),
            sp.GetRequiredService<ITaskIntake>(),
            sp.GetRequiredService<ILogger<VoiceIntakeService>>(),
            storeAudio ? sp.GetRequiredService<IAudioStore>() : null));

        services.TryAddSingleton<IQueryRouter, QueryRouter>();
        services.TryAddSingleton<ISearXngClient>(sp =>
        {
            HttpClient httpClient = sp.GetService<HttpClient>() ?? new HttpClient();
            return new SearXngClient(httpClient);
        });

        services.AddMugura(typeof(IntakeCommandHandler).Assembly);
        return services;
    }
}
