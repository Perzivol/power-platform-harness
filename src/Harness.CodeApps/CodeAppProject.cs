using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Harness.CodeApps;

/// <summary>What the harness knows about a code app folder (read from power.config.json / package.json).</summary>
public sealed record CodeAppProject
{
    public required string Folder { get; init; }
    public required string Name { get; init; }
    public bool Exists { get; init; }
    public bool HasPackageJson { get; init; }
    public bool HasPowerConfig { get; init; }
    public bool HasNodeModules { get; init; }
    /// <summary>Uses @microsoft/power-apps-vite, which prints the Local Play URL during `npm run dev`.</summary>
    public bool HasVitePlugin { get; init; }
    public bool HasPowerAppsSdk { get; init; }
    public bool HasDevScript { get; init; }
    public string? EnvironmentId { get; init; }
    public string? Region { get; init; }
    public string? AppId { get; init; }
    public string? LocalAppUrl { get; init; }
    public string? Description { get; init; }
    public string? Framework { get; init; }
    public int ConnectionCount { get; init; }

    public string PlayerBaseUrl => PlayerBaseUrlFor(Region);

    /// <summary>The published app (only when the project has been pushed).</summary>
    public string? PublishedPlayUrl =>
        AppId is { Length: > 0 } && EnvironmentId is { Length: > 0 }
            ? $"{PlayerBaseUrl}/play/e/{EnvironmentId}/a/{AppId}"
            : null;

    /// <summary>Mirror of getWebPlayerBaseUrl in @microsoft/power-apps-vite.</summary>
    public static string PlayerBaseUrlFor(string? region) => (region ?? "prod").ToLowerInvariant() switch
    {
        "preprod" => "https://apps.preprod.powerapps.com",
        "test" => "https://apps.test.powerapps.com",
        "preview" => "https://apps.preview.powerapps.com",
        "usgov" or "gccmoderate" => "https://apps.gov.powerapps.us",
        "usgovhigh" or "gcchigh" => "https://apps.high.powerapps.us",
        "usgovdod" or "dod" => "https://play.apps.appsplatform.us",
        "china" or "mooncake" => "https://apps.powerapps.cn",
        _ => "https://apps.powerapps.com",
    };

    public static CodeAppProject Load(string folder)
    {
        folder = Path.GetFullPath(folder);
        if (!Directory.Exists(folder))
            return new CodeAppProject { Folder = folder, Name = Path.GetFileName(folder), Exists = false };

        var pkgPath = Path.Combine(folder, "package.json");
        var cfgPath = Path.Combine(folder, "power.config.json");
        JsonObject? pkg = ReadJson(pkgPath);
        JsonObject? cfg = ReadJson(cfgPath);

        var deps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var section in new[] { "dependencies", "devDependencies" })
            if (pkg?[section] is JsonObject d)
                foreach (var kv in d) deps.Add(kv.Key);

        string name = Str(cfg, "appDisplayName") ?? Str(cfg, "displayName") ?? Str(pkg, "name") ?? Path.GetFileName(folder);

        int connections = 0;
        if (cfg?["connectionReferences"] is JsonObject refs) connections += refs.Count;
        if (cfg?["databaseReferences"] is JsonObject dbs) connections += dbs.Count;

        return new CodeAppProject
        {
            Folder = folder,
            Name = name,
            Exists = true,
            HasPackageJson = pkg is not null,
            HasPowerConfig = cfg is not null,
            HasNodeModules = Directory.Exists(Path.Combine(folder, "node_modules")),
            HasVitePlugin = deps.Contains("@microsoft/power-apps-vite"),
            HasPowerAppsSdk = deps.Contains("@microsoft/power-apps"),
            HasDevScript = pkg?["scripts"]?["dev"] is not null,
            EnvironmentId = Str(cfg, "environmentId"),
            Region = Str(cfg, "region"),
            AppId = Str(cfg, "appId"),
            LocalAppUrl = Str(cfg, "localAppUrl"),
            Description = Str(cfg, "description"),
            Framework = DetectFramework(deps),
            ConnectionCount = connections,
        };
    }

    private static string? DetectFramework(HashSet<string> deps) =>
        deps.Contains("react") ? "React"
        : deps.Contains("vue") ? "Vue"
        : deps.Contains("svelte") ? "Svelte"
        : deps.Contains("@angular/core") ? "Angular"
        : deps.Contains("solid-js") ? "Solid"
        : deps.Contains("vite") ? "Vite"
        : null;

    private static JsonObject? ReadJson(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return JsonNode.Parse(File.ReadAllText(path),
                documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject;
        }
        catch { return null; }
    }

    private static string? Str(JsonObject? o, string key) =>
        o?[key] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s : null;
}
