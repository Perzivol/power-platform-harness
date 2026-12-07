using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Harness.Shell;

/// <summary>Per-user data folders under %LOCALAPPDATA%\PowerPlatformHarness.</summary>
public static class AppPaths
{
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerPlatformHarness");

    public static string For(string harness)
    {
        var dir = Path.Combine(Root, harness);
        Directory.CreateDirectory(dir);
        return dir;
    }
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
    };
}

/// <summary>Tiny JSON file store with atomic writes. Corrupt files fall back to defaults.</summary>
public sealed class JsonStore<T> where T : class, new()
{
    private readonly string _path;
    private readonly object _gate = new();

    public JsonStore(string path) => _path = path;

    public T Load()
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(_path))
                    return JsonSerializer.Deserialize<T>(File.ReadAllText(_path), Json.Options) ?? new T();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"JsonStore: could not read {_path}: {ex.Message}");
            }
            return new T();
        }
    }

    public void Save(T value)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, Json.Options));
            File.Move(tmp, _path, overwrite: true);
        }
    }
}
