using System.IO;
using System.Windows;
using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Broker;
using Microsoft.Identity.Client.Extensions.Msal;

namespace Harness.Shell.Identity;

/// <summary>"auth" section of a harness's appsettings.json.</summary>
public sealed class AuthSettings
{
    /// <summary>Public client app registration (see docs/APP-REGISTRATION.md).</summary>
    public string ClientId { get; set; } = Guid.Empty.ToString();
    /// <summary>Tenant id or domain. "organizations" accepts any work account.</summary>
    public string TenantId { get; set; } = "organizations";
    /// <summary>Use the Windows broker (WAM): SSO with the Windows account, device-bound tokens.</summary>
    public bool UseBroker { get; set; } = true;
    /// <summary>Skip the sign-in screen when the remembered account can sign in silently.</summary>
    public bool AutoSignIn { get; set; }

    public bool IsConfigured => Guid.TryParse(ClientId, out var g) && g != Guid.Empty;
}

public sealed record SignedInUser(string UserName, string? DisplayName, string? TenantId);

/// <summary>Well-known scopes.</summary>
public static class Scopes
{
    /// <summary>Dataverse / Global Discovery Service, delegated as the user.</summary>
    public static string[] Dataverse(string resource) => [$"{resource.TrimEnd('/')}/user_impersonation"];

    /// <summary>Power Platform API (api.powerplatform.com), all delegated permissions granted to the app.</summary>
    public static string[] PowerPlatformApi(CloudEndpoints cloud) => [$"{cloud.PowerPlatformApi.TrimEnd('/')}/.default"];
}

/// <summary>
/// Microsoft Entra ID sign-in through MSAL with the Windows Web Account Manager (WAM) broker.
/// WAM uses the device's Primary Refresh Token: users on Entra-joined machines sign in with one click,
/// tokens are device-bound, and Conditional Access (MFA, compliant device) is enforced by Windows.
/// Nothing signs in until the user presses "Sign in with Microsoft" (unless AutoSignIn is on).
/// </summary>
public sealed class AuthService
{
    private readonly AuthSettings _settings;
    private readonly CloudEndpoints _cloud;
    private readonly string _storageName;
    private readonly string _title;
    private readonly JsonStore<RememberedAccount> _remembered;
    private readonly SemaphoreSlim _interactiveGate = new(1, 1);
    private IPublicClientApplication? _pca;
    private IAccount? _account;
    private Func<IntPtr> _parentWindow = () => IntPtr.Zero;
    private SignedInUser? _demoUser;

    public SignedInUser? User { get; private set; }
    public bool IsDemo => _demoUser is not null;
    public CloudEndpoints Cloud => _cloud;
    public event Action<SignedInUser?>? UserChanged;

    public AuthService(AuthSettings settings, CloudEndpoints cloud, string storageName, string title)
    {
        _settings = settings;
        _cloud = cloud;
        _storageName = storageName;
        _title = title;
        _remembered = new JsonStore<RememberedAccount>(Path.Combine(AppPaths.For(storageName), "account.json"));
    }

    public void SetParentWindow(Func<IntPtr> parent) => _parentWindow = parent;

    /// <summary>Demo mode: sign-in shows the same screens but uses a fake user and no Entra calls.</summary>
    public void UseDemoUser(string displayName, string userName) =>
        _demoUser = new SignedInUser(userName, displayName, null);

    /// <summary>The account that signed in last time (shown as "Continue as …"). Null after sign-out.</summary>
    public SignedInUser? Remembered
    {
        get
        {
            if (_demoUser is not null) return _remembered.Load().UserName is null ? null : _demoUser;
            var r = _remembered.Load();
            return r.UserName is null ? null : new SignedInUser(r.UserName, r.DisplayName, r.TenantId);
        }
    }

    // ───────────────────────────── Sign-in ─────────────────────────────

    /// <summary>
    /// The "Sign in with Microsoft" button: silent with the remembered (or Windows) account first,
    /// then the WAM account picker. <paramref name="selectAccount"/> forces the picker.
    /// </summary>
    public async Task<SignedInUser> SignInAsync(string[] scopes, bool selectAccount, CancellationToken ct = default)
    {
        if (_demoUser is not null)
        {
            await Task.Delay(650, ct);
            SetUser(_demoUser);
            return _demoUser;
        }

        if (!selectAccount)
        {
            try
            {
                await AcquireSilentAsync(scopes, ct);
                return User!;
            }
            catch (MsalUiRequiredException) { /* fall through to the account picker */ }
        }
        return await SignInInteractiveAsync(scopes, selectAccount, ct);
    }

    /// <summary>Silent only (AutoSignIn). Returns null when the user has to press the button.</summary>
    public async Task<SignedInUser?> TrySignInSilentAsync(string[] scopes, CancellationToken ct = default)
    {
        if (_demoUser is not null) return Remembered is null ? null : await SignInAsync(scopes, false, ct);
        if (Remembered is null) return null;
        try
        {
            await AcquireSilentAsync(scopes, ct);
            return User;
        }
        catch (MsalUiRequiredException) { return null; }
    }

    private async Task<SignedInUser> SignInInteractiveAsync(string[] scopes, bool selectAccount, CancellationToken ct)
    {
        var pca = await GetClientAsync();
        await _interactiveGate.WaitAsync(ct);
        try
        {
            var account = selectAccount ? null : _account ?? (await pca.GetAccountsAsync()).FirstOrDefault();
            var result = await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                var b = pca.AcquireTokenInteractive(scopes).WithParentActivityOrWindow(_parentWindow());
                b = account is null ? b.WithPrompt(Prompt.SelectAccount) : b.WithAccount(account);
                return b.ExecuteAsync(ct);
            }).Task.Unwrap();
            SetAccount(result);
            return User!;
        }
        finally { _interactiveGate.Release(); }
    }

    /// <summary>Access token for the signed-in user. Throws MsalUiRequiredException when consent or MFA is needed.</summary>
    public async Task<string> GetTokenAsync(string[] scopes, CancellationToken ct = default)
    {
        if (_demoUser is not null) return "demo";
        if (User is null) throw new MsalUiRequiredException("not_signed_in", "Sign in first.");
        return (await AcquireSilentAsync(scopes, ct)).AccessToken;
    }

    private async Task<AuthenticationResult> AcquireSilentAsync(string[] scopes, CancellationToken ct)
    {
        var pca = await GetClientAsync();
        var account = _account ?? (await pca.GetAccountsAsync()).FirstOrDefault();
        // No remembered account: try the account signed in to Windows (one-click on company devices).
        if (account is null && _settings.UseBroker) account = PublicClientApplication.OperatingSystemAccount;
        if (account is null) throw new MsalUiRequiredException("no_account", "No account is signed in.");

        var result = await pca.AcquireTokenSilent(scopes, account).ExecuteAsync(ct);
        if (_account is null || User is null) SetAccount(result);
        return result;
    }

    public async Task SignOutAsync()
    {
        if (_demoUser is null)
        {
            var pca = await GetClientAsync();
            foreach (var a in await pca.GetAccountsAsync()) await pca.RemoveAsync(a);
        }
        _account = null;
        _remembered.Save(new RememberedAccount());
        User = null;
        UserChanged?.Invoke(null);
    }

    // ───────────────────────────── Internals ─────────────────────────────

    private async Task<IPublicClientApplication> GetClientAsync()
    {
        if (_pca is not null) return _pca;
        if (!_settings.IsConfigured) throw new InvalidOperationException("auth.clientId is not set in appsettings.json.");

        var builder = PublicClientApplicationBuilder.Create(_settings.ClientId)
            .WithAuthority($"{_cloud.Authority}/{_settings.TenantId}")
            .WithClientName($"PowerPlatformHarness.{_storageName}")
            .WithClientVersion(typeof(AuthService).Assembly.GetName().Version?.ToString(3) ?? "1.0.0")
            .WithParentActivityOrWindow(() => _parentWindow())
            // Used only when the broker is unavailable (system browser + loopback).
            .WithRedirectUri("http://localhost");

        if (_settings.UseBroker)
        {
            builder = builder.WithBroker(new BrokerOptions(BrokerOptions.OperatingSystems.Windows)
            {
                Title = _title,
                ListOperatingSystemAccounts = true,
            });
        }

        var pca = builder.Build();

        // Persistent, DPAPI-encrypted (current Windows user) cache.
        var props = new StorageCreationPropertiesBuilder("msal.cache", AppPaths.For(_storageName)).Build();
        var helper = await MsalCacheHelper.CreateAsync(props);
        helper.RegisterCache(pca.UserTokenCache);

        _pca = pca;
        return pca;
    }

    private void SetAccount(AuthenticationResult result)
    {
        _account = result.Account;
        var name = result.ClaimsPrincipal?.FindFirst("name")?.Value;
        SetUser(new SignedInUser(result.Account.Username, name, result.TenantId));
    }

    private void SetUser(SignedInUser user)
    {
        User = user;
        _remembered.Save(new RememberedAccount { UserName = user.UserName, DisplayName = user.DisplayName, TenantId = user.TenantId });
        UserChanged?.Invoke(user);
    }

    internal sealed class RememberedAccount
    {
        public string? UserName { get; set; }
        public string? DisplayName { get; set; }
        public string? TenantId { get; set; }
    }
}
