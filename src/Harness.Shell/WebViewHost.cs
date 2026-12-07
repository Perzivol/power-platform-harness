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

    /// <summary>True when this harness may give the Power Apps player access to the local network.</summary>
    public static bool AllowsLocalNetwork => _allowLocalNetwork;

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

/// <summary>
/// Decides which hosts are part of "the app" (pop-ups stay in harness windows) vs. external
/// (default browser). Only first-party Microsoft hosts are listed: domains where anyone can host
/// content (Azure Storage, SharePoint tenants, API Management, Power Platform user content) are
/// left out so a pop-up can't put someone else's page in a chromeless window. Add your own tenant's
/// hosts (for example contoso.sharepoint.com) with shell.internalHosts.
/// </summary>
public sealed class HostPolicy
{
    private static readonly string[] DefaultSuffixes =
    [
        // Power Platform / Dynamics (all clouds)
        "dynamics.com", "dynamics.cn", "microsoftdynamics.us", "appsplatform.us",
        "powerapps.com", "powerapps.us", "powerapps.cn", "powerautomate.com", "powerplatform.com",
        "app.powerbi.com",
        // Connector sign-in / consent pop-ups
        "consent.azure-apim.net",
        // Identity
        "login.microsoftonline.com", "login.microsoftonline.us", "login.chinacloudapi.cn",
        "login.microsoft.com", "login.windows.net", "login.live.com", "aadcdn.msftauth.net",
        // Harness itself
        WebViewHost.UiHost, "localhost", "127.0.0.1",
    ];

    /// <summary>
    /// Power Apps player hosts (all clouds). Only these, and loopback, may be granted local network
    /// access: the player loads a code app from the local dev server during development.
    /// </summary>
    private static readonly string[] PlayerHosts =
        ["apps.powerapps.com", "apps.gov.powerapps.us", "apps.high.powerapps.us", "play.apps.appsplatform.us", "apps.powerapps.cn"];

    public static bool MayReachLocalNetwork(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.IsLoopback) return true;
        return uri.Scheme == Uri.UriSchemeHttps &&
               PlayerHosts.Contains(uri.Host.ToLowerInvariant(), StringComparer.Ordinal);
    }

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
