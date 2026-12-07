using System.IO;
using System.Text.Json;
using Harness.Shell;
using Harness.Shell.Identity;

namespace Harness.ModelDriven;

/// <summary>Bound from appsettings.json next to the exe.</summary>
public sealed class HarnessOptions
{
    public AppOptions App { get; set; } = new();
    public AuthSettings Auth { get; set; } = new();
    public DiscoveryOptions Discovery { get; set; } = new();
    public Dictionary<string, EnvironmentOverride> Environments { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public ShellSection Shell { get; set; } = new();
    public bool Demo { get; set; }

    public sealed class AppOptions
    {
        public string DisplayName { get; set; } = "ProCntrl SL";
        public string? UniqueName { get; set; }
        public Guid? AppId { get; set; }
        public string AccentColor { get; set; } = "#2563EB";
    }

    public sealed class DiscoveryOptions
    {
        public string Cloud { get; set; } = "Commercial";
        public List<int> OrganizationTypes { get; set; } = [];
        public List<string> Include { get; set; } = [];
        public List<string> Exclude { get; set; } = [];
        public bool VerifyAppInstalled { get; set; } = true;
        public bool HideUnavailable { get; set; }
        public int MaxParallelChecks { get; set; } = 6;
    }

    public sealed class EnvironmentOverride
    {
        public string? Label { get; set; }
        public string? Color { get; set; }
        public string? Group { get; set; }
    }

    public sealed class ShellSection
    {
        public bool AllowDevTools { get; set; }
        public List<string> InternalHosts { get; set; } = [];
    }

    public CloudEndpoints Cloud => CloudEndpoints.For(Discovery.Cloud);

    public static HarnessOptions Load(string[] args)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        HarnessOptions options;
        try
        {
            options = File.Exists(path)
                ? JsonSerializer.Deserialize<HarnessOptions>(File.ReadAllText(path), Json.Options) ?? new()
                : new();
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"appsettings.json is not valid JSON: {ex.Message}", ex);
        }

        // Rebuild the dictionary so lookups are case-insensitive regardless of the deserializer.
        options.Environments = new(options.Environments ?? [], StringComparer.OrdinalIgnoreCase);
        ApplyMachineSettings(options, new MachineSettings(RegistryName));
        if (args.Any(a => a.Equals("--demo", StringComparison.OrdinalIgnoreCase))) options.Demo = true;
        return options;
    }

    /// <summary>Registry key name under PowerPlatformHarness used by the installer and policies.</summary>
    public const string RegistryName = "ProCntrlSL";

    /// <summary>Installer / policy settings win over appsettings.json.</summary>
    private static void ApplyMachineSettings(HarnessOptions o, MachineSettings m)
    {
        m.Apply("ClientId", v => o.Auth.ClientId = v);
        m.Apply("TenantId", v => o.Auth.TenantId = v);
        m.Apply("Cloud", v => o.Discovery.Cloud = v);
        m.Apply("AppUniqueName", v => o.App.UniqueName = v);
        if (m.GetBool("AutoSignIn") is { } auto) o.Auth.AutoSignIn = auto;
    }
}
