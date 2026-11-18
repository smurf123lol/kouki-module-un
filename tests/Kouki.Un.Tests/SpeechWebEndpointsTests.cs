using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kouki.Kagedama.Contracts;
using Kouki.Shimi.ServiceAbstractions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Kouki.Un.Tests;

/// <summary>
/// Голосовые эндпоинты модуля: коды и тексты ошибок — контракт станции.
/// </summary>
/// <remarks>
/// Проверяем и путь «без sherpa» (503 с причиной), и путь с подставным распознавателем:
/// 400/413/415/422 и успешный ответ. 401 «без токена» здесь не поднять — аутентификация
/// живёт в middleware ядра и проверяется живым смоуком.
/// </remarks>
public sealed class SpeechWebEndpointsTests
{
    [Fact]
    public async Task Transcribe_without_speech_package_returns_503_with_reason()
    {
        await using SpeechTestHost host = await SpeechTestHost.StartAsync(new FakeModuleHostSettings());

        HttpResponseMessage response = await host.Client.PostAsync(
            "/api/transcribe",
            new ByteArrayContent([1, 2, 3, 4]));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(UnavailableSpeechTranscriber.Reason, body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Speech_without_text_returns_400()
    {
        await using SpeechTestHost host = await SpeechTestHost.StartAsync(new FakeModuleHostSettings());

        HttpResponseMessage response = await host.Client.PostAsJsonAsync("/api/speech", new { voice = "ru_RU-irina-medium" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Поле 'text' обязательно.", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Speech_with_empty_voice_returns_400()
    {
        await using SpeechTestHost host = await SpeechTestHost.StartAsync(new FakeModuleHostSettings());

        HttpResponseMessage response = await host.Client.PostAsJsonAsync("/api/speech", new { text = "привет", voice = "   " });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Поле 'voice' пустое: нечего выбирать.", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Speech_with_invalid_voice_returns_400()
    {
        await using SpeechTestHost host = await SpeechTestHost.StartAsync(new FakeModuleHostSettings());

        HttpResponseMessage response = await host.Client.PostAsJsonAsync(
            "/api/speech",
            new { text = "привет", voice = "../etc/passwd" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("Недопустимое имя голоса", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Speech_with_stub_synthesizer_returns_503_with_reason()
    {
        await using SpeechTestHost host = await SpeechTestHost.StartAsync(new FakeModuleHostSettings());

        HttpResponseMessage response = await host.Client.PostAsJsonAsync("/api/speech", new { text = "привет" });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        string error = body.GetProperty("error").GetString()!;
        // Без sherpa — причина заглушки; со sherpa и без моделей — «не поднято вместе с распознаванием».
        Assert.Contains("звучиван", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Transcribe_with_empty_body_returns_400()
    {
        await using SpeechTestHost host = await StartWithFakeTranscriberAsync("привет");

        HttpResponseMessage response = await host.Client.PostAsync("/api/transcribe", new ByteArrayContent([]));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Пустое тело запроса: ожидался WAV.", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Transcribe_with_non_wav_body_returns_415()
    {
        await using SpeechTestHost host = await StartWithFakeTranscriberAsync("привет");

        HttpResponseMessage response = await host.Client.PostAsync(
            "/api/transcribe",
            new StringContent("это не wav", Encoding.UTF8, "text/plain"));

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("error").GetString()));
    }

    [Fact]
    public async Task Transcribe_returns_transcript_and_duration()
    {
        await using SpeechTestHost host = await StartWithFakeTranscriberAsync("привет мир");

        HttpResponseMessage response = await host.Client.PostAsync(
            "/api/transcribe",
            new ByteArrayContent(WavHelper.WrapPcm16(new byte[3200], 16000, 1, 16)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("привет мир", body.GetProperty("transcript").GetString());
        Assert.True(body.GetProperty("durationSec").GetDouble() > 0);
    }

    [Fact]
    public async Task Transcribe_with_empty_transcript_returns_422()
    {
        await using SpeechTestHost host = await StartWithFakeTranscriberAsync(text: null);

        HttpResponseMessage response = await host.Client.PostAsync(
            "/api/transcribe",
            new ByteArrayContent(WavHelper.WrapPcm16(new byte[3200], 16000, 1, 16)));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Речь не распознана.", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Transcribe_too_large_body_returns_413()
    {
        await using SpeechTestHost host = await StartWithFakeTranscriberAsync(
            "привет",
            settings => new FakeModuleHostSettings { MaxVoiceBytes = 64 });

        HttpResponseMessage response = await host.Client.PostAsync(
            "/api/transcribe",
            new ByteArrayContent(WavHelper.WrapPcm16(new byte[3200], 16000, 1, 16)));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Запись больше 64 байт.", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Transcribe_too_long_audio_returns_413()
    {
        // 64000 байт PCM16 моно 16 кГц — ровно 2 секунды, при пределе 1 с.
        await using SpeechTestHost host = await StartWithFakeTranscriberAsync(
            "привет",
            _ => new FakeModuleHostSettings { MaxVoiceSeconds = 1 });

        HttpResponseMessage response = await host.Client.PostAsync(
            "/api/transcribe",
            new ByteArrayContent(WavHelper.WrapPcm16(new byte[64000], 16000, 1, 16)));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Запись длиннее 1 с.", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Speech_with_configured_synthesizer_returns_wav()
    {
        await using SpeechTestHost host = await SpeechTestHost.StartAsync(
            new FakeModuleHostSettings(),
            services => services.AddSingleton<ISpeechSynthesizer>(new FakeSynthesizer()));

        HttpResponseMessage response = await host.Client.PostAsJsonAsync("/api/speech", new { text = "привет" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("audio/wav", response.Content.Headers.ContentType?.MediaType);
        byte[] wav = await response.Content.ReadAsByteArrayAsync();
        Assert.True(wav.Length > WavHelper.WavHeaderBytes);
    }

    [Fact]
    public async Task Speech_argument_exception_returns_400()
    {
        await using SpeechTestHost host = await SpeechTestHost.StartAsync(
            new FakeModuleHostSettings(),
            services => services.AddSingleton<ISpeechSynthesizer>(new FakeSynthesizer(throwArgument: true)));

        HttpResponseMessage response = await host.Client.PostAsJsonAsync(
            "/api/speech",
            new { text = "привет", voice = "ru_RU-irina-medium" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        // Ядро отдаёт ex.Message как есть — с суффиксом «(Parameter 'voice')».
        Assert.StartsWith("Голос недоступен.", body.GetProperty("error").GetString());
    }

    private static Task<SpeechTestHost> StartWithFakeTranscriberAsync(
        string? text,
        Func<FakeModuleHostSettings, FakeModuleHostSettings>? configureSettings = null)
    {
        FakeModuleHostSettings settings = configureSettings?.Invoke(new FakeModuleHostSettings()) ?? new FakeModuleHostSettings();
        return SpeechTestHost.StartAsync(
            settings,
            services => services.AddSingleton<ISpeechTranscriber>(new FakeTranscriber(text)));
    }

    private sealed class FakeTranscriber(string? text) : ISpeechTranscriber
    {
        public Task<TranscriptionResult> TranscribeAsync(
            Stream audio,
            AudioFormat format,
            CancellationToken cancellationToken = default)
            => Task.FromResult(text is null ? TranscriptionResult.Empty : new TranscriptionResult(text, 0.9, []));
    }

    private sealed class FakeSynthesizer(bool throwArgument = false) : ISpeechSynthesizer
    {
        public bool IsConfigured => true;

        public string? UnavailableReason => null;

        public Task<SpeechSynthesisResult> SynthesizeAsync(
            string text,
            string? voice,
            CancellationToken cancellationToken = default)
        {
            if (throwArgument)
            {
                throw new ArgumentException("Голос недоступен.", nameof(voice));
            }

            byte[] wav = WavHelper.WrapPcm16(new byte[640], 16000, 1, 16);
            return Task.FromResult(new SpeechSynthesisResult(wav, TimeSpan.FromMilliseconds(40)));
        }
    }
}
