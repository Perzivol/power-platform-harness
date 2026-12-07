using System.IO;
using Harness.Shell;
using Harness.Shell.Identity;
using Microsoft.Identity.Client;

namespace Harness.ModelDriven;

public enum CatalogPhase { Idle, NotConfigured, NeedsSignIn, SigningIn, Discovering, Checking, Ready, Error }

public sealed class CatalogCache
{
    public DateTimeOffset? RefreshedAt { get; set; }
    public string? UserName { get; set; }
    public List<EnvironmentInfo> Items { get; set; } = [];
}

public sealed class UserPrefs
{
    public string? LastEnvironmentId { get; set; }
    public List<string> Pinned { get; set; } = [];
}

/// <summary>
/// The list of environments shared by every harness window: loads the cache for an instant
/// start, signs in, runs discovery, then checks each environment for the app in parallel.
/// </summary>
public sealed class EnvironmentCatalog
{
    private readonly HarnessOptions _options;
    private readonly AuthService _auth;
    private readonly IEnvironmentSource _source;
    private readonly JsonStore<CatalogCache> _cacheStore;
    private readonly JsonStore<UserPrefs> _prefsStore;
    private readonly object _gate = new();
    private Task? _refresh;
    private List<EnvironmentInfo> _items;

    public CatalogPhase Phase { get; private set; } = CatalogPhase.Idle;
    public string? Error { get; private set; }
    public DateTimeOffset? RefreshedAt { get; private set; }
    public UserPrefs Prefs { get; }
    public IEnvironmentSource Source => _source;

    /// <summary>List or phase changed.</summary>
    public event Action? Changed;
    /// <summary>A single environment's status changed.</summary>
    public event Action<EnvironmentInfo>? ItemChanged;

    public EnvironmentCatalog(HarnessOptions options, AuthService auth, IEnvironmentSource source)
    {
        _options = options;
        _auth = auth;
        _source = source;
        var dir = AppPaths.For(options.Demo ? Path.Combine("ModelDriven", "demo") : "ModelDriven");
        _cacheStore = new JsonStore<CatalogCache>(Path.Combine(dir, "environments.json"));
        _prefsStore = new JsonStore<UserPrefs>(Path.Combine(dir, "prefs.json"));
        Prefs = _prefsStore.Load();

        // The cached list is only shown after the same user signs in again (never to someone else).
        _cache = _cacheStore.Load();
        _items = [];
        Phase = !options.Demo && !options.Auth.IsConfigured ? CatalogPhase.NotConfigured : CatalogPhase.NeedsSignIn;
    }

    private readonly CatalogCache _cache;

    /// <summary>Last sign-in failure, shown on the sign-in screen.</summary>
    public string? SignInError { get; private set; }

    public IReadOnlyList<EnvironmentInfo> Items { get { lock (_gate) return [.. _items]; } }

    public EnvironmentInfo? Find(string id) => Items.FirstOrDefault(e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public void SetPinned(string id, bool pinned)
    {
        Prefs.Pinned.RemoveAll(p => p.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (pinned) Prefs.Pinned.Add(id);
        _prefsStore.Save(Prefs);
    }

    public void SetLast(string id)
    {
        Prefs.LastEnvironmentId = id;
        _prefsStore.Save(Prefs);
    }

    /// <summary>The "Sign in with Microsoft" button. Signs in, then loads the environments.</summary>
    public Task SignInAsync(bool selectAccount) => Run(() => RunSignInAsync(selectAccount, silentOnly: false));

    /// <summary>Start-up when auth.autoSignIn is on: silent only, otherwise the sign-in screen stays.</summary>
    public Task TryAutoSignInAsync() => Run(() => RunSignInAsync(false, silentOnly: true));

    /// <summary>Reload the list for the signed-in user.</summary>
    public Task RefreshAsync() => Run(() => _auth.User is null ? NeedsSignIn() : RunRefreshAsync());

    private Task Run(Func<Task> work)
    {
        lock (_gate)
        {
            if (_refresh is { IsCompleted: false }) return _refresh;
            _refresh = Task.Run(work);
            return _refresh;
        }
    }

    private Task NeedsSignIn()
    {
        SetPhase(CatalogPhase.NeedsSignIn);
        return Task.CompletedTask;
    }

    private async Task RunSignInAsync(bool selectAccount, bool silentOnly)
    {
        if (!_options.Demo && !_options.Auth.IsConfigured) { SetPhase(CatalogPhase.NotConfigured); return; }

        SignInError = null;
        SetPhase(CatalogPhase.SigningIn);
        try
        {
            var user = silentOnly
                ? await _auth.TrySignInSilentAsync(_source.SignInScopes)
                : await _auth.SignInAsync(_source.SignInScopes, selectAccount);
            if (user is null) { SetPhase(CatalogPhase.NeedsSignIn); return; }
        }
        catch (MsalException ex) when (ex.ErrorCode is "authentication_canceled" or "user_canceled" or MsalError.AuthenticationCanceledError)
        {
            SetPhase(CatalogPhase.NeedsSignIn);
            return;
        }
        catch (Exception ex)
        {
            SignInError = ex.Message;
            SetPhase(CatalogPhase.NeedsSignIn);
            return;
        }

        // Same user as last time: show the remembered list right away while it refreshes.
        if (string.Equals(_cache.UserName, _auth.User?.UserName, StringComparison.OrdinalIgnoreCase))
        {
            lock (_gate)
            {
                _items = _cache.Items;
                foreach (var e in _items) { Decorate(e); e.Checking = false; }
            }
            RefreshedAt = _cache.RefreshedAt;
        }
        await RunRefreshAsync();
    }

    private async Task RunRefreshAsync()
    {
        try
        {
            // 2. Discover environments the user can access
            SetPhase(CatalogPhase.Discovering);
            var found = (await _source.ListAsync(CancellationToken.None)).Where(Include).ToList();
            List<EnvironmentInfo> merged;
            lock (_gate)
            {
                var previous = _items.ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase);
                foreach (var e in found)
                {
                    Decorate(e);
                    if (previous.TryGetValue(e.Id, out var old) && old.Status is not EnvStatus.Checking)
                    {
                        e.Status = old.Status; e.StatusDetail = old.StatusDetail;
                        e.AppModuleId = old.AppModuleId; e.AppName = old.AppName; e.CheckedAt = old.CheckedAt;
                    }
                    else e.Status = EnvStatus.Checking;
                    e.Checking = _options.Discovery.VerifyAppInstalled;
                }
                _items = found;
                merged = [.. found];
            }
            RefreshedAt = DateTimeOffset.Now;
            SetPhase(CatalogPhase.Checking);

            // 3. Check each environment for the app
            if (_options.Discovery.VerifyAppInstalled)
            {
                using var throttle = new SemaphoreSlim(Math.Clamp(_options.Discovery.MaxParallelChecks, 1, 16));
                await Task.WhenAll(merged.Select(async env =>
                {
                    await throttle.WaitAsync();
                    try
                    {
                        EnvCheck result;
                        try
                        {
                            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                            result = await _source.CheckAsync(env, cts.Token);
                        }
                        catch (OperationCanceledException) { result = new(EnvStatus.Error, "Timed out"); }
                        catch (Exception ex) { result = new(EnvStatus.Error, ex.Message); }
                        Apply(env, result);
                    }
                    finally { throttle.Release(); }
                }));
            }
            else
            {
                foreach (var env in merged) Apply(env, new EnvCheck(EnvStatus.Ready, "Not verified"));
            }

            SaveCache();
            SetPhase(CatalogPhase.Ready);
        }
        catch (MsalUiRequiredException ex)
        {
            // Consent, MFA or a password change: back to the button, which can show the prompt.
            SignInError = ex.Message;
            SetPhase(CatalogPhase.NeedsSignIn);
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            SetPhase(CatalogPhase.Error);
        }
    }

    public async Task SignOutAsync()
    {
        await _auth.SignOutAsync();
        lock (_gate) _items = [];
        RefreshedAt = null;
        _cacheStore.Save(new CatalogCache());
        _cache.Items = [];
        _cache.UserName = null;
        SetPhase(CatalogPhase.NeedsSignIn);
    }

    private void Apply(EnvironmentInfo env, EnvCheck result)
    {
        env.Status = result.Status;
        env.StatusDetail = result.Detail;
        env.AppModuleId = result.AppModuleId ?? env.AppModuleId;
        env.AppName = result.AppName ?? env.AppName;
        env.CheckedAt = DateTimeOffset.Now;
        env.Checking = false;
        ItemChanged?.Invoke(env);
    }

    private void SetPhase(CatalogPhase phase)
    {
        Phase = phase;
        if (phase != CatalogPhase.Error) Error = null;
        Changed?.Invoke();
    }

    private void SaveCache()
    {
        try
        {
            _cacheStore.Save(new CatalogCache
            {
                RefreshedAt = RefreshedAt,
                UserName = _auth.User?.UserName,
                Items = [.. Items],
            });
        }
        catch { /* cache is best effort */ }
    }

    // ───────────────────────────── Filters & decoration ─────────────────────────────

    private bool Include(EnvironmentInfo e)
    {
        var d = _options.Discovery;
        if (e.State != 0) return false;
        if (d.OrganizationTypes.Count > 0 && !d.OrganizationTypes.Contains(e.OrganizationType)) return false;
        if (d.Include.Count > 0 && !d.Include.Any(k => Matches(e, k))) return false;
        if (d.Exclude.Any(k => Matches(e, k))) return false;
        return true;
    }

    private static bool Matches(EnvironmentInfo e, string key) =>
        key.Equals(e.UniqueName, StringComparison.OrdinalIgnoreCase) ||
        key.Equals(e.UrlName, StringComparison.OrdinalIgnoreCase) ||
        key.Equals(e.EnvironmentId, StringComparison.OrdinalIgnoreCase) ||
        key.Equals(e.Id, StringComparison.OrdinalIgnoreCase) ||
        key.Equals(e.Host, StringComparison.OrdinalIgnoreCase);

    private void Decorate(EnvironmentInfo e)
    {
        var o = _options.Environments.FirstOrDefault(kv => Matches(e, kv.Key)).Value;
        e.Label = o?.Label;
        e.Color = o?.Color ?? PaletteColor(e.UniqueName.Length > 0 ? e.UniqueName : e.Id);
        e.Group = o?.Group ?? RegionName(e.Region);
    }

    private static readonly string[] Palette =
        ["#6366F1", "#0EA5E9", "#10B981", "#F59E0B", "#EC4899", "#8B5CF6", "#14B8A6", "#EF4444", "#3B82F6", "#84CC16"];

    private static string PaletteColor(string key)
    {
        uint h = 2166136261;
        foreach (var c in key.ToLowerInvariant()) h = (h ^ c) * 16777619;
        return Palette[h % (uint)Palette.Length];
    }

    /// <summary>Friendly names for GDS region codes.</summary>
    public static string RegionName(string? code) => (code ?? "").ToUpperInvariant() switch
    {
        "NA" => "North America",
        "CAN" => "Canada",
        "SAM" => "South America",
        "EMEA" or "EUR" => "Europe",
        "GBR" or "UK" => "United Kingdom",
        "FRA" => "France",
        "GER" or "DEU" => "Germany",
        "CHE" => "Switzerland",
        "NOR" => "Norway",
        "SWE" => "Sweden",
        "UAE" => "United Arab Emirates",
        "ZAF" => "South Africa",
        "APJ" or "APAC" or "ASIA" => "Asia Pacific",
        "JPN" => "Japan",
        "KOR" => "Korea",
        "IND" => "India",
        "OCE" or "AUS" => "Australia",
        "GCC" or "USG" or "DOD" => "US Government",
        "CHN" => "China",
        "" => "Other",
        var other => other,
    };
}
