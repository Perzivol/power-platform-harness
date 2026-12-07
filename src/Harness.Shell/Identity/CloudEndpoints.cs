namespace Harness.Shell.Identity;

/// <summary>Per-cloud endpoints for sign-in, discovery, the Power Platform API and the Power Apps player.</summary>
public sealed record CloudEndpoints(
    string Name,
    string Authority,
    string GlobalDiscovery,
    string PowerPlatformApi,
    string PlayerHost)
{
    /// <param name="cloud">Commercial | GCC | USG (GCC High) | DOD | China</param>
    /// <param name="powerPlatformApiOverride">Optional override from appsettings (e.g. a sovereign endpoint).</param>
    public static CloudEndpoints For(string? cloud, string? powerPlatformApiOverride = null)
    {
        var c = (cloud ?? "Commercial").Trim().ToUpperInvariant() switch
        {
            // Sovereign Power Platform API hosts follow Microsoft's published pattern; confirm them for your
            // tenant and use discovery.powerPlatformApi in appsettings.json to override if needed.
            "GCC" => new CloudEndpoints("GCC", "https://login.microsoftonline.com",
                "https://globaldisco.crm9.dynamics.com", "https://api.gov.powerplatform.microsoft.us", "https://apps.gov.powerapps.us"),
            "USG" or "GCCHIGH" or "GCC HIGH" => new CloudEndpoints("USG", "https://login.microsoftonline.us",
                "https://globaldisco.crm.microsoftdynamics.us", "https://api.high.powerplatform.microsoft.us", "https://apps.high.powerapps.us"),
            "DOD" => new CloudEndpoints("DOD", "https://login.microsoftonline.us",
                "https://globaldisco.crm.appsplatform.us", "https://api.appsplatform.us", "https://play.apps.appsplatform.us"),
            "CHINA" => new CloudEndpoints("China", "https://login.chinacloudapi.cn",
                "https://globaldisco.crm.dynamics.cn", "https://api.powerplatform.partner.microsoftonline.cn", "https://apps.powerapps.cn"),
            _ => new CloudEndpoints("Commercial", "https://login.microsoftonline.com",
                "https://globaldisco.crm.dynamics.com", "https://api.powerplatform.com", "https://apps.powerapps.com"),
        };
        return string.IsNullOrWhiteSpace(powerPlatformApiOverride)
            ? c
            : c with { PowerPlatformApi = powerPlatformApiOverride.TrimEnd('/') };
    }
}
