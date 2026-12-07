using System.IO;
using System.Windows;
using System.Windows.Media;
using Harness.Shell;
using Harness.Shell.Identity;

namespace Harness.ModelDriven;

/// <summary>
/// One harness window: the environment picker (HTML) and the model-driven app (WebView2).
/// Several windows can be open at once (Ctrl+Enter in the picker), each on its own environment.
/// </summary>
public sealed class MdaWindowController
{
    private readonly HarnessServices _services;
    private readonly string? _startEnv;
    private EnvironmentInfo? _current;

    public ShellWindow Window { get; }

    private HarnessOptions Options => _services.Options;
    private EnvironmentCatalog Catalog => _services.Catalog;

    public MdaWindowController(HarnessServices services, string? startEnvironment = null)
    {
        _services = services;
        _startEnv = startEnvironment;
        var accent = ShellTheme.Parse(Options.App.AccentColor, Color.FromRgb(0x25, 0x63, 0xEB));

        Window = new ShellWindow(new ShellOptions
        {
            Title = Options.App.DisplayName,
            IconGlyph = "",
            Accent = accent,
            Accent2 = Color.FromRgb(0x0E, 0xA5, 0xE9),
            StorageName = "ModelDriven",
            AllowDevTools = Options.Shell.AllowDevTools,
            ExtraInternalHosts = Options.Shell.InternalHosts,
        });
        Window.SetTitle(Options.App.DisplayName, $"{Options.App.DisplayName} — choose environment");

        Window.AddAction("", "Switch environment (Alt+E)", ShowPicker, ActionScope.AppOnly);
        Window.AddAction("", "Reload (F5)", Window.ReloadApp, ActionScope.AppOnly);
        Window.AddAction("", "Open in browser", () =>
        {
            var url = Window.AppView.CoreWebView2?.Source;
            if (url is not null) WebViewHost.OpenExternal(url);
        }, ActionScope.AppOnly);
        if (Options.Shell.AllowDevTools)
            Window.AddAction("", "Developer tools (F12)", Window.OpenAppDevTools, ActionScope.AppOnly);

        Window.BadgeClicked += (_, _) => ShowPicker();
        Window.PreviewKeyDown += (_, e) =>
        {
            // Alt+key arrives as Key.System with the real key in SystemKey.
            var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
            if (key == System.Windows.Input.Key.E && (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Alt) != 0)
            {
                ShowPicker();
                e.Handled = true;
            }
        };

        Catalog.Changed += OnCatalogChanged;
        Catalog.ItemChanged += OnItemChanged;
        Window.Closed += (_, _) =>
        {
            Catalog.Changed -= OnCatalogChanged;
            Catalog.ItemChanged -= OnItemChanged;
        };

        RegisterBridge();
    }

    private void OnCatalogChanged()
    {
        Window.Bridge.Emit("catalog.changed", Snapshot());
        // --env deep links and Ctrl+Enter windows open as soon as the list contains the environment.
        if (_startEnv is not null && !_startHandled) Window.Dispatcher.BeginInvoke(TryOpenStartEnvironment);
    }
    private void OnItemChanged(EnvironmentInfo env) => Window.Bridge.Emit("env.updated", env);

    private void ShowPicker()
    {
        Window.ShowUi();
        Window.SetTitle(Options.App.DisplayName, $"{Options.App.DisplayName} — choose environment");
        Window.Bridge.Emit("picker.shown", new { currentId = _current?.Id });
    }

    private object Snapshot() => new
    {
        app = new
        {
            Options.App.DisplayName,
            Options.App.UniqueName,
            appId = Options.App.AppId,
            accent = Options.App.AccentColor,
        },
        demo = Options.Demo,
        configured = Options.Demo || Options.Auth.IsConfigured,
        cloud = Options.Cloud.Name,
        verify = Options.Discovery.VerifyAppInstalled,
        hideUnavailable = Options.Discovery.HideUnavailable,
        phase = Catalog.Phase,
        error = Catalog.Error,
        signInError = Catalog.SignInError,
        remembered = _services.Auth.Remembered,
        refreshedAt = Catalog.RefreshedAt,
        user = _services.Auth.User,
        items = Catalog.Items,
        prefs = Catalog.Prefs,
        currentId = _current?.Id,
    };

    private void RegisterBridge()
    {
        var b = Window.Bridge;

        b.HandleSync("picker.init", _ =>
        {
            if (_startEnv is not null) TryOpenStartEnvironment();
            return Snapshot();
        });

        b.Handle("picker.refresh", async _ =>
        {
            await Catalog.RefreshAsync();
            return Snapshot();
        });

        b.Handle("auth.signIn", async p =>
        {
            await Catalog.SignInAsync(selectAccount: p.Bool("selectAccount"));
            return Snapshot();
        });

        b.Handle("auth.signOut", async _ =>
        {
            await Catalog.SignOutAsync();
            // Also clear the WebView's Entra/Dataverse cookies so the next user starts clean.
            Window.AppView.CoreWebView2?.CookieManager.DeleteAllCookies();
            _current = null;
            Window.SetBadge(null);
            Window.ShowUi();
            return Snapshot();
        });

        b.Handle("env.open", async p =>
        {
            var id = p.Str("id") ?? throw new ArgumentException("id");
            var env = Catalog.Find(id) ?? throw new InvalidOperationException("That environment is no longer available.");
            if (p.Bool("newWindow"))
            {
                var controller = new MdaWindowController(_services, env.Id);
                controller.Window.Show();
                return null;
            }
            await OpenAsync(env);
            return null;
        });

        b.HandleSync("env.pin", p =>
        {
            Catalog.SetPinned(p.Str("id") ?? "", p.Bool("pinned"));
            return Catalog.Prefs;
        });

        b.HandleSync("env.back", _ =>
        {
            if (_current is null) return false;
            Window.ShowApp();
            SetChrome(_current);
            return true;
        });

        b.HandleSync("shell.openExternal", p => { if (p.Str("url") is { } u) WebViewHost.OpenExternal(u); return null; });

        b.HandleSync("docs.appRegistration", _ =>
        {
            var doc = Path.Combine(AppContext.BaseDirectory, "docs", "APP-REGISTRATION.md");
            if (File.Exists(doc))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(doc) { UseShellExecute = true });
            else
                WebViewHost.OpenExternal("https://learn.microsoft.com/power-apps/developer/data-platform/walkthrough-register-app-azure-active-directory");
            return null;
        });

        b.HandleSync("config.open", _ =>
        {
            var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true });
            return null;
        });
    }

    private bool _startHandled;

    /// <summary>New windows (Ctrl+Enter) and --env deep links open straight into an environment.</summary>
    private void TryOpenStartEnvironment()
    {
        if (_startHandled || _startEnv is null) return;
        var env = Catalog.Items.FirstOrDefault(e =>
            e.Id.Equals(_startEnv, StringComparison.OrdinalIgnoreCase) ||
            e.UniqueName.Equals(_startEnv, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(e.UrlName, _startEnv, StringComparison.OrdinalIgnoreCase) ||
            e.Host.Equals(_startEnv, StringComparison.OrdinalIgnoreCase));
        if (env is null) return;
        _startHandled = true;
        _ = Window.Dispatcher.InvokeAsync(() => OpenAsync(env));
    }

    private async Task OpenAsync(EnvironmentInfo env)
    {
        _current = env;
        Catalog.SetLast(env.Id);
        SetChrome(env);
        await Window.NavigateAppAsync(Catalog.Source.BuildAppUrl(env));
        Window.ShowApp();
    }

    private void SetChrome(EnvironmentInfo env)
    {
        var name = env.Label ?? env.FriendlyName;
        Window.SetBadge(name, ShellTheme.Parse(env.Color, Colors.SlateBlue),
            $"{env.FriendlyName}\n{env.Host}\nClick to switch environment (Alt+E)");
        Window.SetTitle(Options.App.DisplayName, $"{Options.App.DisplayName} — {name}");
    }
}
