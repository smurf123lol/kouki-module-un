using System.Reflection;
using System.Text.Json;
using Kouki.Kagedama.Contracts.Modules;

namespace Kouki.Un.Tests;

/// <summary>
/// Манифест модуля обязан совпадать с самой сборкой: <c>id</c>, <c>entryAssembly</c>
/// и <c>entryType</c> — то, по чему <c>PluginLoader</c> создаёт entry-класс.
/// </summary>
public sealed class ModuleManifestTests
{
    [Fact]
    public void Module_manifest_matches_entry_type_and_assembly()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "module.json");
        Assert.True(File.Exists(path), $"module.json не попал в вывод: {path}");

        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = manifest.RootElement;

        Assert.Equal("un", root.GetProperty("id").GetString());
        Assert.Equal("0.1.0", root.GetProperty("version").GetString());
        Assert.Equal(1, root.GetProperty("apiVersion").GetInt32());
        Assert.Equal("Kouki.Un.dll", root.GetProperty("entryAssembly").GetString());

        string? entryTypeName = root.GetProperty("entryType").GetString();
        Assert.Equal("Kouki.Un.UnModule", entryTypeName);

        Type? entryType = typeof(UnModule).Assembly.GetType(entryTypeName!, throwOnError: false);
        Assert.NotNull(entryType);
        Assert.Equal("Kouki.Un", entryType!.Assembly.GetName().Name);
        Assert.True(typeof(IKoukiModule).IsAssignableFrom(entryType));

        JsonElement capabilities = root.GetProperty("capabilities");
        Assert.Equal("none", capabilities.GetProperty("db").GetString());
        Assert.Equal("host", capabilities.GetProperty("auth").GetString());
    }

    [Fact]
    public void Entry_type_is_creatable_without_dependencies()
    {
        // PluginLoader создаёт entry через Activator.CreateInstance (без DI) — ctor обязан быть пустым.
        ConstructorInfo? ctor = typeof(UnModule).GetConstructor(Type.EmptyTypes);
        Assert.NotNull(ctor);
        Assert.NotNull(ctor!.Invoke(null));
    }
}
