using System.IO;
using System.Text.Json;
using Harness.Shell;
using Harness.Shell.Identity;

namespace Harness.CodeApps;

/// <summary>Bound from appsettings.json next to Harness.CodeApps.exe.</summary>
public sealed class CodeAppsOptions
{
    public string DisplayName { get; set; } = "Code Apps";
    public AuthSettings Auth { get; set; } = new();
    public CatalogOptions Catalog { get; set; } = new();
    public ShellSection Shell { get; set; } = new();
    public bool Demo { get; set; }

    public sealed class CatalogOptions
    {
        /// <summary>Commercial | GCC | USG (GCC High) | DOD | China</summary>
        public string Cloud { get; set; } = "Commercial";
        /// <summary>Override the Power Platform API host (sovereign clouds).</summary>
        public string? PowerPlatformApi { get; set; }
        /// <summary>Power Apps app types to list. "CodeApp" = code apps. Empty = every app the user can open.</summary>
        public List<string> AppTypes { get; set; } = ["CodeApp"];
        /// <summary>Only these environments (environment id, unique name, URL name or host). Empty = all.</summary>
        public List<string> IncludeEnvironments { get; set; } = [];
        public List<string> ExcludeEnvironments { get; set; } = [];
        /// <summary>Extra environment ids to search that have no Dataverse database (not returned by discovery).</summary>
        public List<string> ExtraEnvironmentIds { get; set; } = [];
        /// <summary>Hide the Power Apps header bar so apps look like native windows.</summary>
        public bool HideNavBar { get; set; } = true;
        public int MaxParallelRequests { get; set; } = 6;
    }

    public sealed class ShellSection
    {
        public bool AllowDevTools { get; set; } = true;
        /// <summary>Show "Local development" (run code app projects from a folder with npm run dev).</summary>
        public bool ShowLocalDevelopment { get; set; } = true;
        public List<string> InternalHosts { get; set; } = [];
    }

    public CloudEndpoints Cloud => CloudEndpoints.For(Catalog.Cloud, Catalog.PowerPlatformApi);

    public static CodeAppsOptions Load(string[] args)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        CodeAppsOptions options;
        try
        {
            options = File.Exists(path)
                ? JsonSerializer.Deserialize<CodeAppsOptions>(File.ReadAllText(path), Json.Options) ?? new()
                : new();
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"appsettings.json is not valid JSON: {ex.Message}", ex);
        }
        ApplyMachineSettings(options, new MachineSettings(RegistryName));
        if (args.Any(a => a.Equals("--demo", StringComparison.OrdinalIgnoreCase))) options.Demo = true;
        return options;
    }

    /// <summary>Registry key name under PowerPlatformHarness used by the installer and policies.</summary>
    public const string RegistryName = "CodeApps";

    /// <summary>Installer / policy settings win over appsettings.json.</summary>
    private static void ApplyMachineSettings(CodeAppsOptions o, MachineSettings m)
    {
        m.Apply("ClientId", v => o.Auth.ClientId = v);
        m.Apply("TenantId", v => o.Auth.TenantId = v);
        m.Apply("Cloud", v => o.Catalog.Cloud = v);
        if (m.GetBool("AutoSignIn") is { } auto) o.Auth.AutoSignIn = auto;
        if (m.GetBool("ShowLocalDevelopment") is { } localDev) o.Shell.ShowLocalDevelopment = localDev;
        if (m.GetBool("AllowDevTools") is { } devTools) o.Shell.AllowDevTools = devTools;
    }
}
