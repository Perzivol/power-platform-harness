using System.Diagnostics;
using System.IO;
using Microsoft.Web.WebView2.Core;

namespace Harness.Shell;

/// <summary>
/// Owns the single <see cref="CoreWebView2Environment"/> shared by every window of a harness,
/// so all windows share one Edge profile (cookies / Entra session).
/// </summary>
public static class WebViewHost
{
    /// <summary>Virtual host the harness UI is served from (mapped to the exe's wwwroot).</summary>
    public const string UiHost = "harness.local";
    public const string UiOrigin = "https://" + UiHost;

    private static Task<CoreWebView2Environment>? _environment;
    private static string _profileFolder = AppPaths.For("WebView");
    private static bool _allowLocalNetwork;

    /// <summary>Configure before the first window is created.</summary>
    /// <param name="harnessName">Folder name for the Edge profile.</param>
    /// <param name="allowLocalNetwork">
    /// Relax Chromium's Local Network Access checks so the hosted Power Apps player
    /// (a public origin) can load a code app from localhost.
    /// </param>
    public static void Configure(string harnessName, bool allowLocalNetwork)
    {
        _profileFolder = Path.Combine(AppPaths.For(harnessName), "WebView");
        _allowLocalNetwork = allowLocalNetwork;
    }

    public static string WebRoot { get; } = Path.Combine(AppContext.BaseDirectory, "wwwroot");

    public static Task<CoreWebView2Environment> GetEnvironmentAsync() => _environment ??= CreateAsync();

    private static Task<CoreWebView2Environment> CreateAsync()
    {
        var options = new CoreWebView2EnvironmentOptions
        {
            // Entra ID SSO with the Windows work account (Primary Refresh Token). This is what
            // lets device-based Conditional Access policies pass and avoids a second sign-in.
            AllowSingleSignOnUsingOSPrimaryAccount = true,
            Language = System.Globalization.CultureInfo.CurrentUICulture.Name,
        };
        if (_allowLocalNetwork)
        {
            options.AdditionalBrowserArguments =
                "--disable-features=LocalNetworkAccessChecks,BlockInsecurePrivateNetworkRequests,PrivateNetworkAccessSendPreflights";
        }
        return CoreWebView2Environment.CreateAsync(null, _profileFolder, options);
    }

    /// <summary>Returns the installed WebView2 runtime version, or null when it is missing.</summary>
    public static string? RuntimeVersion()
    {
        try { return CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch (WebView2RuntimeNotFoundException) { return null; }
    }

    /// <summary>Open a URL in the user's default browser.</summary>
    public static void OpenExternal(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != "mailto"))
            return;
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }
}

/// <summary>Decides which hosts are part of "the app" (stay in harness windows) vs. external.</summary>
public sealed class HostPolicy
{
    private static readonly string[] DefaultSuffixes =
    [
        // Power Platform / Dynamics (all clouds)
        "dynamics.com", "dynamics.cn", "microsoftdynamics.us", "appsplatform.us", "crm.dynamics.com",
        "powerapps.com", "powerapps.us", "powerapps.cn", "powerautomate.com", "powerplatform.com",
        "powerplatformusercontent.com", "powerbi.com", "azure-apim.net",
        // Identity
        "login.microsoftonline.com", "login.microsoftonline.us", "login.chinacloudapi.cn",
        "login.microsoft.com", "login.live.com", "microsoftonline.com", "msauth.net", "msftauth.net",
        "aadcdn.msftauth.net",
        // Microsoft 365 surfaces the apps commonly pop up
        "office.com", "office365.com", "sharepoint.com", "microsoft.com", "cloud.microsoft",
        "teams.microsoft.com", "windows.net",
        // Harness itself
        WebViewHost.UiHost, "localhost", "127.0.0.1",
    ];

    private readonly string[] _suffixes;

    public HostPolicy(IEnumerable<string>? extraSuffixes = null) =>
        _suffixes = DefaultSuffixes.Concat(extraSuffixes ?? []).Select(s => s.Trim().TrimStart('.').ToLowerInvariant())
            .Where(s => s.Length > 0).Distinct().ToArray();

    public bool IsInternal(string url)
    {
        if (url == "about:blank" || url.Length == 0) return true;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return false;
        var host = uri.Host.ToLowerInvariant();
        return _suffixes.Any(s => host == s || host.EndsWith("." + s, StringComparison.Ordinal));
    }
}
