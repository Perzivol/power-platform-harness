using Microsoft.Win32;

namespace Harness.Shell;

/// <summary>
/// Settings written by the installer (or pushed by Group Policy / Intune) that override
/// appsettings.json, so one build can be deployed with each organisation's sign-in details.
/// Looked up in this order, first value wins:
/// <list type="number">
///   <item>HKLM\SOFTWARE\Policies\PowerPlatformHarness\{app}</item>
///   <item>HKCU\SOFTWARE\Policies\PowerPlatformHarness\{app}</item>
///   <item>HKLM\SOFTWARE\PowerPlatformHarness\{app}  (per-machine install)</item>
///   <item>HKCU\SOFTWARE\PowerPlatformHarness\{app}  (per-user install)</item>
/// </list>
/// Values are strings (REG_SZ); booleans accept 1/0/true/false.
/// </summary>
public sealed class MachineSettings
{
    private readonly string _app;

    public MachineSettings(string app) => _app = app;

    public string? Get(string name)
    {
        foreach (var (hive, path) in Locations())
        {
            try
            {
                using var key = hive.OpenSubKey(path);
                if (key?.GetValue(name) is { } value)
                {
                    var text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)?.Trim();
                    if (!string.IsNullOrEmpty(text)) return text;
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
            {
                /* unreadable key: treat as not set */
            }
        }
        return null;
    }

    public bool? GetBool(string name) => Get(name)?.ToLowerInvariant() switch
    {
        "1" or "true" or "yes" => true,
        "0" or "false" or "no" => false,
        _ => null,
    };

    /// <summary>Calls <paramref name="apply"/> with the value when the setting exists.</summary>
    public void Apply(string name, Action<string> apply)
    {
        if (Get(name) is { } value) apply(value);
    }

    private IEnumerable<(RegistryKey Hive, string Path)> Locations()
    {
        yield return (Registry.LocalMachine, $@"SOFTWARE\Policies\PowerPlatformHarness\{_app}");
        yield return (Registry.CurrentUser, $@"SOFTWARE\Policies\PowerPlatformHarness\{_app}");
        yield return (Registry.LocalMachine, $@"SOFTWARE\PowerPlatformHarness\{_app}");
        yield return (Registry.CurrentUser, $@"SOFTWARE\PowerPlatformHarness\{_app}");
    }
}
