using System.IO;
using Harness.Shell;
using Harness.Shell.Identity;
using Microsoft.Identity.Client;

namespace Harness.CodeApps;

public enum CatalogPhase { NotConfigured, NeedsSignIn, SigningIn, Discovering, Loading, Ready, Error }

public sealed class AppCatalogCache
{
    public DateTimeOffset? RefreshedAt { get; set; }
    public string? UserName { get; set; }
    public List<AppEnvironment> Environments { get; set; } = [];
    public List<PublishedApp> Apps { get; set; } = [];
}

public sealed class AppPrefs
{
    public List<string> Pinned { get; set; } = [];
    /// <summary>App id → last opened.</summary>
    public Dictionary<string, DateTimeOffset> Recent { get; set; } = [];
}

public sealed record EnvProblem(string Environment, string Message, bool NoAccess);

/// <summary>
/// The published apps the signed-in user can open: sign in (button), find their environments,
/// then list the code apps in every environment in parallel. The list is cached per user.
/// </summary>
public sealed class AppCatalog
{
    private readonly CodeAppsOptions _options;
    private readonly AuthService _auth;
    private readonly IAppSource _source;
    private readonly JsonStore<AppCatalogCache> _cacheStore;
    private readonly JsonStore<AppPrefs> _prefsStore;
    private readonly AppCatalogCache _cache;
    private readonly object _gate = new();
    private Task? _running;
    private List<PublishedApp> _apps = [];
    private List<AppEnvironment> _environments = [];
    private List<EnvProblem> _problems = [];

    public CatalogPhase Phase { get; private set; }
    public string? Error { get; private set; }
    public string? SignInError { get; private set; }
    public DateTimeOffset? RefreshedAt { get; private set; }
    public int EnvironmentsDone { get; private set; }
    public AppPrefs Prefs { get; }

    public event Action? Changed;

    public AppCatalog(CodeAppsOptions options, AuthService auth, IAppSource source)
    {
        _options = options;
        _auth = auth;
        _source = source;
        var dir = AppPaths.For(options.Demo ? Path.Combine("CodeApps", "demo") : "CodeApps");
        _cacheStore = new JsonStore<AppCatalogCache>(Path.Combine(dir, "apps.json"));
        _prefsStore = new JsonStore<AppPrefs>(Path.Combine(dir, "app-prefs.json"));
        _cache = _cacheStore.Load();
        Prefs = _prefsStore.Load();
        Phase = !options.Demo && !options.Auth.IsConfigured ? CatalogPhase.NotConfigured : CatalogPhase.NeedsSignIn;
    }

    public IReadOnlyList<PublishedApp> Apps { get { lock (_gate) return [.. _apps]; } }
    public IReadOnlyList<AppEnvironment> Environments { get { lock (_gate) return [.. _environments]; } }
    public IReadOnlyList<EnvProblem> Problems { get { lock (_gate) return [.. _problems]; } }

    public PublishedApp? Find(string id) => Apps.FirstOrDefault(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public void SetPinned(string id, bool pinned)
    {
        Prefs.Pinned.RemoveAll(p => p.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (pinned) Prefs.Pinned.Add(id);
        _prefsStore.Save(Prefs);
    }

    public void MarkOpened(string id)
    {
        Prefs.Recent[id] = DateTimeOffset.Now;
        foreach (var old in Prefs.Recent.OrderByDescending(kv => kv.Value).Skip(12).Select(kv => kv.Key).ToList())
            Prefs.Recent.Remove(old);
        _prefsStore.Save(Prefs);
    }

    // ───────────────────────────── Flow ─────────────────────────────

    public Task SignInAsync(bool selectAccount) => Run(() => RunSignInAsync(selectAccount, silentOnly: false));
    public Task TryAutoSignInAsync() => Run(() => RunSignInAsync(false, silentOnly: true));
    public Task RefreshAsync() => Run(() => _auth.User is null ? SetPhaseAsync(CatalogPhase.NeedsSignIn) : RunRefreshAsync());

    public async Task SignOutAsync()
    {
        await _auth.SignOutAsync();
        lock (_gate) { _apps = []; _environments = []; _problems = []; }
        RefreshedAt = null;
        _cache.Apps = []; _cache.Environments = []; _cache.UserName = null;
        _cacheStore.Save(new AppCatalogCache());
        SetPhase(CatalogPhase.NeedsSignIn);
    }

    private Task Run(Func<Task> work)
    {
        lock (_gate)
        {
            if (_running is { IsCompleted: false }) return _running;
            _running = Task.Run(work);
            return _running;
        }
    }

    private Task SetPhaseAsync(CatalogPhase phase) { SetPhase(phase); return Task.CompletedTask; }

    private async Task RunSignInAsync(bool selectAccount, bool silentOnly)
    {
        if (Phase == CatalogPhase.NotConfigured) { SetPhase(CatalogPhase.NotConfigured); return; }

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
            lock (_gate) { _apps = _cache.Apps; _environments = _cache.Environments; }
            RefreshedAt = _cache.RefreshedAt;
        }
        await RunRefreshAsync();
    }

    private async Task RunRefreshAsync()
    {
        try
        {
            SetPhase(CatalogPhase.Discovering);
            var envs = await _source.ListEnvironmentsAsync(CancellationToken.None);
            foreach (var e in envs) e.Color = PaletteColor(e.Id);
            lock (_gate) { _environments = envs; _problems = []; }
            EnvironmentsDone = 0;

            // Make sure consent for the Power Platform API exists before fanning out (one prompt, not twenty).
            if (!_auth.IsDemo) await _auth.GetTokenAsync(Scopes.PowerPlatformApi(_auth.Cloud));

            SetPhase(CatalogPhase.Loading);
            List<PublishedApp> previous;
            lock (_gate) { previous = [.. _apps]; _finished.Clear(); }
            var fresh = new List<PublishedApp>();
            var problems = new List<EnvProblem>();
            using var throttle = new SemaphoreSlim(Math.Clamp(_options.Catalog.MaxParallelRequests, 1, 16));
            await Task.WhenAll(envs.Select(async env =>
            {
                await throttle.WaitAsync();
                try
                {
                    EnvAppsResult result;
                    try
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                        result = await _source.ListAppsAsync(env, cts.Token);
                    }
                    catch (OperationCanceledException) { result = new([], "Timed out"); }
                    catch (MsalUiRequiredException ex) { result = new([], ex.Message, NoAccess: true); }
                    catch (Exception ex) { result = new([], ex.Message); }

                    lock (_gate)
                    {
                        fresh.AddRange(result.Apps);
                        if (result.Error is not null) problems.Add(new(env.Name, result.Error, result.NoAccess));
                        // Show apps as each environment answers; cached apps stay until their environment answers.
                        _finished.Add(env.Id);
                        _apps = [.. fresh, .. previous.Where(a => !_finished.Contains(a.EnvironmentId) && envs.Any(e => e.Id == a.EnvironmentId))];
                        _problems = [.. problems];
                        EnvironmentsDone++;
                    }
                    Changed?.Invoke();
                }
                finally { throttle.Release(); }
            }));

            lock (_gate) { _apps = fresh; _finished.Clear(); }
            RefreshedAt = DateTimeOffset.Now;
            SaveCache();
            SetPhase(CatalogPhase.Ready);
        }
        catch (MsalUiRequiredException ex)
        {
            SignInError = ex.Message;
            SetPhase(CatalogPhase.NeedsSignIn);
        }
        catch (Exception ex)
        {
            lock (_gate) _finished.Clear();
            Error = ex.Message;
            SetPhase(CatalogPhase.Error);
        }
    }

    private readonly HashSet<string> _finished = [];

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
            _cache.RefreshedAt = RefreshedAt;
            _cache.UserName = _auth.User?.UserName;
            _cache.Apps = [.. Apps];
            _cache.Environments = [.. Environments];
            _cacheStore.Save(_cache);
        }
        catch { /* best effort */ }
    }

    private static readonly string[] Palette =
        ["#6366F1", "#0EA5E9", "#10B981", "#F59E0B", "#EC4899", "#8B5CF6", "#14B8A6", "#EF4444", "#3B82F6", "#84CC16"];

    public static string PaletteColor(string key)
    {
        uint h = 2166136261;
        foreach (var c in key.ToLowerInvariant()) h = (h ^ c) * 16777619;
        return Palette[h % (uint)Palette.Length];
    }
}
