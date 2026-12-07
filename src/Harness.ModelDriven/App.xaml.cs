using System.Windows;
using Harness.Shell;
using Harness.Shell.Identity;

namespace Harness.ModelDriven;

/// <summary>Process-wide services shared by every harness window.</summary>
public sealed record HarnessServices(HarnessOptions Options, AuthService Auth, EnvironmentCatalog Catalog);

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShellRuntime.SetAppUserModelId("PowerPlatformHarness.ModelDriven");

        HarnessOptions options;
        try { options = HarnessOptions.Load(e.Args); }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "ProCntrl SL", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        WebViewHost.Configure(options.Demo ? "ModelDriven-Demo" : "ModelDriven", allowLocalNetwork: false);

        var storage = options.Demo ? System.IO.Path.Combine("ModelDriven", "demo") : "ModelDriven";
        var auth = new AuthService(options.Auth, options.Cloud, storage, options.App.DisplayName);
        if (options.Demo) auth.UseDemoUser("Alex Rivera", "alex.rivera@contoso.com");
        IEnvironmentSource source = options.Demo ? new DemoEnvironmentSource(options) : new GdsEnvironmentSource(options, auth);
        var catalog = new EnvironmentCatalog(options, auth, source);
        var services = new HarnessServices(options, auth, catalog);

        // Optional deep link: --env <unique name | url name | id>
        string? startEnv = null;
        var envIndex = Array.FindIndex(e.Args, a => a.Equals("--env", StringComparison.OrdinalIgnoreCase));
        if (envIndex >= 0 && envIndex + 1 < e.Args.Length) startEnv = e.Args[envIndex + 1];

        var controller = new MdaWindowController(services, startEnv);
        MainWindow = controller.Window;
        controller.Window.Show();
        // Captured once: MSAL may ask for the parent from a background thread.
        var hwnd = new System.Windows.Interop.WindowInteropHelper(controller.Window).Handle;
        auth.SetParentWindow(() => hwnd);

        // Nothing signs in until the user presses "Sign in with Microsoft", unless auth.autoSignIn is on.
        if (options.Auth.AutoSignIn) _ = catalog.TryAutoSignInAsync();
    }
}
