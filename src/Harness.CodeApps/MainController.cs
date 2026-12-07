using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using Harness.Shell;
using Harness.Shell.Identity;

namespace Harness.CodeApps;

public sealed class RecentProject
{
    public string Folder { get; set; } = "";
    public DateTimeOffset LastOpened { get; set; }
    public LaunchSettings Settings { get; set; } = new();
}

public sealed class RecentState
{
    public List<RecentProject> Projects { get; set; } = [];
}

/// <summary>Process-wide services.</summary>
public sealed record CodeAppsServices(CodeAppsOptions Options, AuthService Auth, AppCatalog Catalog);

/// <summary>
/// Wires the shell window, the HTML UI, the published-app catalog (sign in → your code apps)
/// and the local dev session (run a project folder) together.
/// </summary>
public sealed class MainController
{
    private const int MaxLogLines = 4000;
    private static readonly Color Running = Color.FromRgb(0x22, 0xC5, 0x5E);
    private static readonly Color Down = Color.FromRgb(0xEF, 0x44, 0x44);
    private static readonly Color Starting = Color.FromRgb(0xF5, 0x9E, 0x0B);

    private readonly JsonStore<RecentState> _store = new(Path.Combine(AppPaths.For("CodeApps"), "projects.json"));
    private readonly RecentState _state;
    private readonly List<LogLine> _log = [];
    private readonly string? _autoLaunchFolder;
    private DevSession? _session;
    private CodeAppProject? _project;
    private string _status = "idle";
    private string? _error;
    private readonly Dictionary<SessionStep, (StepState State, string? Detail)> _steps = [];
    private readonly CodeAppsServices _services;
    private readonly System.Windows.Controls.Button _homeAction, _logsAction, _stopAction;
    private PublishedApp? _openApp;

    public ShellWindow Window { get; }
    private CodeAppsOptions Options => _services.Options;
    private AppCatalog Catalog => _services.Catalog;

    public MainController(CodeAppsServices services, string? autoLaunchFolder)
    {
        _services = services;
        _autoLaunchFolder = autoLaunchFolder;
        _state = _store.Load();
        Window = new ShellWindow(new ShellOptions
        {
            Title = services.Options.DisplayName,
            IconGlyph = "",
            Accent = Color.FromRgb(0x7C, 0x3A, 0xED),
            Accent2 = Color.FromRgb(0x06, 0xB6, 0xD4),
            StorageName = "CodeApps",
            AllowDevTools = services.Options.Shell.AllowDevTools,
            ExtraInternalHosts = services.Options.Shell.InternalHosts,
        });

        _homeAction = Window.AddAction("", "All apps", BackToApps, ActionScope.AppOnly);
        Window.AddAction("", "Reload app (F5)", Window.ReloadApp, ActionScope.AppOnly);
        _logsAction = Window.AddAction("", "Session & logs", ShowSessionView, ActionScope.AppOnly);
        if (services.Options.Shell.AllowDevTools)
            Window.AddAction("", "Developer tools (F12)", Window.OpenAppDevTools, ActionScope.AppOnly);
        Window.AddAction("", "Open in browser", () =>
        {
            if ((_openApp?.PlayUrl ?? _session?.PlayUrl) is { } u) WebViewHost.OpenExternal(u);
        }, ActionScope.AppOnly);
        _stopAction = Window.AddAction("", "Stop and return to projects", () => _ = StopSessionAsync(), ActionScope.AppOnly);
        UpdateModeActions();

        Window.BadgeClicked += (_, _) => { if (_openApp is not null) BackToApps(); };
        Window.Closing += (_, _) => _session?.Kill();
        Catalog.Changed += () => Window.Bridge.Emit("catalog.changed", CatalogSnapshot());

        RegisterBridge();
    }

    /// <summary>Published apps and dev sessions use different title-bar actions.</summary>
    private void UpdateModeActions()
    {
        Window.SetActionAvailable(_homeAction, _openApp is not null);
        Window.SetActionAvailable(_logsAction, _session is not null);
        Window.SetActionAvailable(_stopAction, _session is not null);
    }

    // ───────────────────────────── Published apps ─────────────────────────────

    private object CatalogSnapshot() => new
    {
        displayName = Options.DisplayName,
        demo = Options.Demo,
        configured = Options.Demo || Options.Auth.IsConfigured,
        localDev = Options.Shell.ShowLocalDevelopment,
        cloud = Options.Cloud.Name,
        appTypes = Options.Catalog.AppTypes,
        phase = Catalog.Phase,
        error = Catalog.Error,
        signInError = Catalog.SignInError,
        refreshedAt = Catalog.RefreshedAt,
        user = _services.Auth.User,
        remembered = _services.Auth.Remembered,
        progress = new { done = Catalog.EnvironmentsDone, total = Catalog.Environments.Count },
        environments = Catalog.Environments,
        problems = Catalog.Problems,
        items = Catalog.Apps,
        prefs = Catalog.Prefs,
        currentAppId = _openApp?.Id,
    };

    private string PlayUrl(PublishedApp app)
    {
        var url = app.PlayUrl;
        if (Options.Catalog.HideNavBar && !url.StartsWith(WebViewHost.UiOrigin, StringComparison.OrdinalIgnoreCase)
            && !url.Contains("hidenavbar=", StringComparison.OrdinalIgnoreCase))
            url += (url.Contains('?') ? "&" : "?") + "hidenavbar=true";
        return url;
    }

    private async Task OpenPublishedAppAsync(PublishedApp app, bool newWindow)
    {
        Catalog.MarkOpened(app.Id);
        var url = PlayUrl(app);
        // A running dev session owns this window: published apps open beside it.
        if (newWindow || _session is not null)
        {
            AppWindow.Open(app, url, Options);
            return;
        }

        _openApp = app;
        Window.SetTitle(app.DisplayName, $"{app.DisplayName} — {Options.DisplayName}");
        Window.SetBadge(app.EnvironmentName, ShellTheme.Parse(app.EnvironmentColor, Colors.SlateBlue),
            $"{app.EnvironmentName}\nClick to go back to all apps", clickable: true);
        Window.SetStatus(null);
        UpdateModeActions();
        await Window.NavigateAppAsync(url);
        Window.ShowApp();
    }

    private void BackToApps()
    {
        Window.ShowUi();
        Window.SetTitle(Options.DisplayName);
        Window.Bridge.Emit("view.apps", new { currentAppId = _openApp?.Id });
    }

    private void CloseOpenApp()
    {
        if (_openApp is null) return;
        _openApp = null;
        Window.SetBadge(null);
        Window.SetTitle(Options.DisplayName);
        if (Window.AppView.CoreWebView2 is not null) Window.AppView.CoreWebView2.Navigate("about:blank");
        UpdateModeActions();
    }

    private void ShowSessionView()
    {
        Window.ShowUi();
        Window.Bridge.Emit("view.session");
    }

    // ───────────────────────────── Bridge ─────────────────────────────

    private void RegisterBridge()
    {
        var b = Window.Bridge;

        b.Handle("app.init", async _ =>
        {
            var tools = await ToolLocator.ProbeAsync();
            var result = new
            {
                version = typeof(MainController).Assembly.GetName().Version?.ToString(3),
                webView = WebViewHost.RuntimeVersion(),
                tools = tools.Select(t => new { t.Name, t.Found, t.Version, t.Path }),
                projects = ListProjects(),
                session = SessionSnapshot(),
                autoLaunch = Options.Shell.ShowLocalDevelopment ? _autoLaunchFolder : null,
            };
            return result;
        });

        b.HandleSync("catalog.init", _ => CatalogSnapshot());
        b.Handle("auth.signIn", async p => { await Catalog.SignInAsync(p.Bool("selectAccount")); return CatalogSnapshot(); });
        b.Handle("auth.signOut", async _ =>
        {
            await Catalog.SignOutAsync();
            CloseOpenApp();
            Window.AppView.CoreWebView2?.CookieManager.DeleteAllCookies();
            Window.ShowUi();
            return CatalogSnapshot();
        });
        b.Handle("catalog.refresh", async _ => { await Catalog.RefreshAsync(); return CatalogSnapshot(); });
        b.Handle("apps.open", async p =>
        {
            var app = Catalog.Find(p.Str("id") ?? "") ?? throw new InvalidOperationException("That app is no longer available.");
            await OpenPublishedAppAsync(app, p.Bool("newWindow"));
            return null;
        });
        b.HandleSync("apps.pin", p => { Catalog.SetPinned(p.Str("id") ?? "", p.Bool("pinned")); return Catalog.Prefs; });
        b.HandleSync("apps.back", _ =>
        {
            if (_openApp is null) return false;
            Window.ShowApp();
            Window.SetTitle(_openApp.DisplayName, $"{_openApp.DisplayName} — {Options.DisplayName}");
            return true;
        });
        b.HandleSync("apps.close", _ => { CloseOpenApp(); return CatalogSnapshot(); });

        b.HandleSync("docs.appRegistration", _ =>
        {
            var doc = Path.Combine(AppContext.BaseDirectory, "docs", "APP-REGISTRATION.md");
            if (File.Exists(doc)) Process.Start(new ProcessStartInfo(doc) { UseShellExecute = true });
            else WebViewHost.OpenExternal("https://learn.microsoft.com/power-platform/admin/programmability-authentication-v2");
            return null;
        });
        b.HandleSync("config.open", _ =>
        {
            var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true });
            return null;
        });

        b.HandleSync("projects.list", _ => ListProjects());

        b.HandleSync("projects.add", _ =>
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "Select a Power Apps code app folder (contains package.json)",
                Multiselect = false,
            };
            if (dialog.ShowDialog(Window) != true) return null;
            var folder = dialog.FolderName;
            var project = CodeAppProject.Load(folder);
            if (!project.HasPackageJson)
                throw new InvalidOperationException("That folder has no package.json. Pick the root folder of a code app project.");
            Touch(folder);
            return Describe(GetEntry(folder));
        });

        b.HandleSync("projects.remove", p =>
        {
            var folder = p.Str("folder");
            _state.Projects.RemoveAll(x => SamePath(x.Folder, folder));
            _store.Save(_state);
            return ListProjects();
        });

        b.HandleSync("projects.saveSettings", p =>
        {
            var folder = p.Str("folder") ?? throw new ArgumentException("folder");
            var settings = p.GetProperty("settings").Deserialize<LaunchSettings>(Json.Options) ?? new LaunchSettings();
            if (settings.DevCommand is { } cmd && string.IsNullOrWhiteSpace(cmd)) settings.DevCommand = null;
            if (settings.Port is <= 0 or > 65535) settings.Port = null;
            GetEntry(folder).Settings = settings;
            _store.Save(_state);
            return Describe(GetEntry(folder));
        });

        b.HandleSync("projects.reveal", p =>
        {
            var folder = p.Str("folder");
            if (folder is not null && Directory.Exists(folder))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
            return null;
        });

        b.HandleSync("projects.openInEditor", p =>
        {
            var folder = p.Str("folder");
            var code = ToolLocator.Find("code");
            if (folder is null || code is null) throw new InvalidOperationException("VS Code (`code`) was not found on PATH.");
            ToolLocator.Start(code, $"\"{folder}\"", folder).Dispose();
            return null;
        });

        b.Handle("session.start", async p =>
        {
            var folder = p.Str("folder") ?? throw new ArgumentException("folder");
            await StartSessionAsync(folder);
            return SessionSnapshot();
        });
        b.Handle("session.stop", async _ => { await StopSessionAsync(); return SessionSnapshot(); });
        b.HandleSync("session.showApp", _ =>
        {
            if (_session?.PlayUrl is null) throw new InvalidOperationException("The app is not running.");
            Window.ShowApp();
            return null;
        });
        b.HandleSync("session.snapshot", _ => SessionSnapshot());
        b.HandleSync("session.log", _ => { lock (_log) return _log.ToArray(); });
        b.HandleSync("session.clearLog", _ => { lock (_log) _log.Clear(); return null; });
        b.HandleSync("shell.openExternal", p => { if (p.Str("url") is { } u) WebViewHost.OpenExternal(u); return null; });
        b.HandleSync("shell.copy", p => { Clipboard.SetText(p.Str("text") ?? ""); return null; });
    }

    // ───────────────────────────── Session ─────────────────────────────

    private async Task StartSessionAsync(string folder)
    {
        if (_session is not null) await StopSessionAsync();

        var project = CodeAppProject.Load(folder);
        if (!project.Exists) throw new InvalidOperationException("The project folder no longer exists.");
        if (!project.HasPackageJson) throw new InvalidOperationException("The project folder has no package.json.");
        if (!project.HasDevScript && GetEntry(folder).Settings.DevCommand is null)
            throw new InvalidOperationException("package.json has no \"dev\" script. Add one or set a custom dev command in the project settings.");

        Touch(folder);
        await Window.Dispatcher.InvokeAsync(CloseOpenApp);
        lock (_log) _log.Clear();
        _steps.Clear();
        _project = project;
        _error = null;

        var session = new DevSession(project, GetEntry(folder).Settings);
        _session = session;
        await Window.Dispatcher.InvokeAsync(UpdateModeActions);
        session.Log += line =>
        {
            lock (_log)
            {
                _log.Add(line);
                if (_log.Count > MaxLogLines) _log.RemoveRange(0, _log.Count - MaxLogLines);
            }
            Window.Bridge.Emit("session.log", line);
        };
        session.StepChanged += (step, state, detail) =>
        {
            _steps[step] = (state, detail);
            Window.Bridge.Emit("session.step", new { step, state, detail });
        };
        session.HealthChanged += ok => Window.Dispatcher.BeginInvoke(() =>
        {
            if (_session != session) return;
            Window.SetStatus(ok ? Running : Down, ok ? $"Dev server live · {session.LocalUrl}" : "Dev server not responding");
            Window.Bridge.Emit("session.health", new { ok });
        });
        session.DevServerExited += code => Window.Dispatcher.BeginInvoke(() =>
        {
            if (_session != session || _status != "running") return;
            SetStatus("failed", $"The dev server stopped (exit code {code}).");
            Window.ShowUi();
            Window.Bridge.Emit("view.session");
        });

        Window.SetTitle(project.Name, $"{project.Name} — {Options.DisplayName} (local)");
        Window.SetBadge(EnvLabel(project), EnvColor(project.EnvironmentId),
            project.EnvironmentId is null ? "power.config.json has no environmentId" : $"Environment {project.EnvironmentId}\nRegion: {project.Region ?? "prod"}",
            clickable: false);
        Window.SetStatus(Starting, "Starting…");
        SetStatus("starting");

        _ = RunAsync(session);
    }

    private async Task RunAsync(DevSession session)
    {
        try
        {
            var url = await session.StartAsync();
            if (_session != session) return;

            session.MarkOpening(StepState.Running, "Loading Power Apps host");
            var firstLoad = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnNav(object? s, bool ok) => firstLoad.TrySetResult(ok);
            await Window.Dispatcher.InvokeAsync(async () =>
            {
                Window.AppNavigationCompleted += OnNav;
                await Window.NavigateAppAsync(url);
            }).Task.Unwrap();
            await Task.WhenAny(firstLoad.Task, Task.Delay(TimeSpan.FromSeconds(25)));
            Window.AppNavigationCompleted -= OnNav;
            if (_session != session) return;

            session.MarkOpening(StepState.Done, "App window ready");
            await Window.Dispatcher.InvokeAsync(() =>
            {
                Window.ShowApp();
                Window.SetStatus(session.IsHealthy ? Running : Starting, $"Dev server · {session.LocalUrl}");
            });
            SetStatus("running");
        }
        catch (OperationCanceledException) when (_session != session) { }
        catch (Exception ex)
        {
            if (_session != session) return;
            await Window.Dispatcher.InvokeAsync(() => Window.SetStatus(Down, ex.Message));
            SetStatus("failed", ex.Message);
        }
    }

    private async Task StopSessionAsync()
    {
        var session = _session;
        _session = null;
        if (session is not null) await session.DisposeAsync();
        await Window.Dispatcher.InvokeAsync(() =>
        {
            Window.ShowUi();
            Window.SetTitle(Options.DisplayName);
            Window.SetBadge(null);
            UpdateModeActions();
            Window.SetStatus(null);
            if (Window.AppView.CoreWebView2 is not null) Window.AppView.CoreWebView2.Navigate("about:blank");
        });
        _project = null;
        SetStatus("idle");
    }

    private void SetStatus(string status, string? error = null)
    {
        _status = status;
        _error = error;
        Window.Bridge.Emit("session.state", SessionSnapshot());
    }

    private object SessionSnapshot() => new
    {
        status = _status,
        error = _error,
        project = _project,
        localUrl = _session?.LocalUrl,
        playUrl = _session?.PlayUrl,
        healthy = _session?.IsHealthy ?? false,
        steps = _steps.ToDictionary(kv => JsonNamingPolicy.CamelCase.ConvertName(kv.Key.ToString()), kv => new { state = kv.Value.State, detail = kv.Value.Detail }),
    };

    // ───────────────────────────── Projects ─────────────────────────────

    private object[] ListProjects() => _state.Projects
        .OrderByDescending(p => p.LastOpened)
        .Select(Describe)
        .ToArray();

    private static object Describe(RecentProject entry) => new
    {
        entry.Folder,
        entry.LastOpened,
        entry.Settings,
        project = CodeAppProject.Load(entry.Folder),
    };

    private RecentProject GetEntry(string folder)
    {
        var entry = _state.Projects.FirstOrDefault(p => SamePath(p.Folder, folder));
        if (entry is null)
        {
            entry = new RecentProject { Folder = Path.GetFullPath(folder), LastOpened = DateTimeOffset.Now };
            _state.Projects.Add(entry);
        }
        return entry;
    }

    private void Touch(string folder)
    {
        GetEntry(folder).LastOpened = DateTimeOffset.Now;
        _store.Save(_state);
    }

    private static bool SamePath(string? a, string? b) =>
        a is not null && b is not null &&
        string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static string EnvLabel(CodeAppProject p)
    {
        if (p.EnvironmentId is not { } id) return "No environment";
        var shortId = id.Length > 8 ? id[..8] : id;
        var region = p.Region is { } r && !r.Equals("prod", StringComparison.OrdinalIgnoreCase) ? $" · {r}" : "";
        return $"Env {shortId}{region}";
    }

    internal static Color EnvColor(string? key)
    {
        Color[] palette =
        [
            Color.FromRgb(0x63, 0x66, 0xF1), Color.FromRgb(0x0E, 0xA5, 0xE9), Color.FromRgb(0x10, 0xB9, 0x81),
            Color.FromRgb(0xF5, 0x9E, 0x0B), Color.FromRgb(0xEC, 0x48, 0x99), Color.FromRgb(0x8B, 0x5C, 0xF6),
            Color.FromRgb(0x14, 0xB8, 0xA6), Color.FromRgb(0xEF, 0x44, 0x44),
        ];
        if (string.IsNullOrEmpty(key)) return Color.FromRgb(0x94, 0xA3, 0xB8);
        uint h = 2166136261;
        foreach (var c in key.ToLowerInvariant()) h = (h ^ c) * 16777619;
        return palette[h % (uint)palette.Length];
    }
}
