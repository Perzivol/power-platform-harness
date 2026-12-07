using System.Windows;
using Harness.Shell;
using Harness.Shell.Identity;

namespace Harness.CodeApps;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShellRuntime.SetAppUserModelId("PowerPlatformHarness.CodeApps");

        CodeAppsOptions options;
        try { options = CodeAppsOptions.Load(e.Args); }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Code App Harness", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        // The hosted Power Apps player is a public origin that must load local dev servers from
        // localhost, so Local Network Access checks are relaxed for this harness only.
        // Relaxed local-network checks are only needed to run a code app from the local dev server.
        WebViewHost.Configure(options.Demo ? "CodeApps-Demo" : "CodeApps", allowLocalNetwork: options.Shell.ShowLocalDevelopment);

        var storage = options.Demo ? System.IO.Path.Combine("CodeApps", "demo") : "CodeApps";
        var auth = new AuthService(options.Auth, options.Cloud, storage, options.DisplayName);
        if (options.Demo) auth.UseDemoUser("Alex Rivera", "alex.rivera@contoso.com");
        IAppSource source = options.Demo ? new DemoAppSource() : new PowerPlatformAppSource(options, auth);
        var catalog = new AppCatalog(options, auth, source);
        var services = new CodeAppsServices(options, auth, catalog);

        string? folder = e.Args.FirstOrDefault(a => !a.StartsWith('-'));
        var controller = new MainController(services, autoLaunchFolder: folder);
        MainWindow = controller.Window;
        controller.Window.Show();
        var hwnd = new System.Windows.Interop.WindowInteropHelper(controller.Window).Handle;
        auth.SetParentWindow(() => hwnd);

        // Nothing signs in until the user presses "Sign in with Microsoft", unless auth.autoSignIn is on.
        if (options.Auth.AutoSignIn) _ = catalog.TryAutoSignInAsync();
    }
}
