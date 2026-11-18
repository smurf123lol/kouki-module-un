using Xunit;

namespace Kouki.Un.Tests;

/// <summary>
/// Настройки слуха: цепочка env «явная → legacy → дефолт» и резолв путей.
/// </summary>
/// <remarks>
/// Цена ошибки — модуль, который ищет модели не там или молча берёт чужой каталог.
/// Поэтому источник каждой настройки сохраняется и попадает в стартап-лог.
/// </remarks>
public sealed class SpeechOptionsTests
{
    [Fact]
    public void Defaults_are_used_when_environment_is_empty()
    {
        SpeechOptions options = SpeechOptions.FromEnvironment(_ => null);

        Assert.Equal(SpeechOptions.DefaultLanguage, options.Language.Value);
        Assert.Equal("по умолчанию", options.Language.Source);
        Assert.Equal(SpeechOptions.DefaultVoice, options.Voice.Value);
        Assert.Equal(SpeechOptions.DefaultMaxLoadedVoices, options.MaxLoadedVoicesCount);
        Assert.Equal(
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, SpeechOptions.DefaultModelDirectory)),
            options.ModelDirectory.Value);
        Assert.True(Path.IsPathRooted(options.ModelDirectory.Value));
        Assert.True(Path.IsPathRooted(options.VoiceDirectory.Value));
    }

    [Fact]
    public void Explicit_module_variables_win_over_legacy()
    {
        Dictionary<string, string?> env = new()
        {
            ["Kouki__Speech__Language"] = "en",
            ["Kouki__SpeechLanguage"] = "de",
            ["Kouki__Speech__Voice"] = "voice-new",
            ["Kouki__SpeechVoice"] = "voice-old",
        };

        SpeechOptions options = SpeechOptions.FromEnvironment(Read);

        Assert.Equal("en", options.Language.Value);
        Assert.Equal("Kouki__Speech__Language", options.Language.Source);
        Assert.Equal("voice-new", options.Voice.Value);

        string? Read(string name) => env.TryGetValue(name, out string? value) ? value : null;
    }

    [Fact]
    public void Legacy_variables_are_used_when_explicit_are_absent()
    {
        Dictionary<string, string?> env = new()
        {
            ["Kouki__SpeechLanguage"] = "de",
            ["Kouki__SpeechVoice"] = "voice-old",
        };

        SpeechOptions options = SpeechOptions.FromEnvironment(Read);

        Assert.Equal("de", options.Language.Value);
        Assert.Equal("Kouki__SpeechLanguage", options.Language.Source);
        Assert.Equal("voice-old", options.Voice.Value);
        Assert.Equal("Kouki__SpeechVoice", options.Voice.Source);

        string? Read(string name) => env.TryGetValue(name, out string? value) ? value : null;
    }

    [Fact]
    public void Relative_model_directory_is_resolved_from_host_base_directory()
    {
        SpeechOptions options = SpeechOptions.FromEnvironment(
            name => name == "Kouki__Speech__ModelDirectory" ? "custom-models" : null);

        Assert.Equal(
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "custom-models")),
            options.ModelDirectory.Value);
        Assert.Equal("Kouki__Speech__ModelDirectory", options.ModelDirectory.Source);
    }

    [Fact]
    public void Absolute_paths_are_kept_as_is()
    {
        string absolute = Path.Combine(Path.GetTempPath(), "kouki-un-models-" + Guid.NewGuid().ToString("N"));

        SpeechOptions options = SpeechOptions.FromEnvironment(
            name => name == "Kouki__Speech__VoiceDirectory" ? absolute : null);

        Assert.Equal(absolute, options.VoiceDirectory.Value);
    }

    [Fact]
    public void Valid_max_loaded_voices_is_parsed()
    {
        SpeechOptions options = SpeechOptions.FromEnvironment(
            name => name == "Kouki__Speech__MaxLoadedVoices" ? "5" : null);

        Assert.Equal(5, options.MaxLoadedVoicesCount);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-2")]
    [InlineData("abc")]
    public void Invalid_max_loaded_voices_is_rejected(string value)
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            SpeechOptions.FromEnvironment(name => name == "Kouki__Speech__MaxLoadedVoices" ? value : null));

        Assert.Contains("MaxLoadedVoices", error.Message);
    }
}
