using System.Windows.Media;
using Harness.Shell;

namespace Harness.CodeApps;

/// <summary>A published code app in a window of its own (Ctrl+Enter, or while a dev session runs).</summary>
public static class AppWindow
{
    public static void Open(PublishedApp app, string url, CodeAppsOptions options)
    {
        var window = new ShellWindow(new ShellOptions
        {
            Title = app.DisplayName,
            IconGlyph = "",
            Accent = Color.FromRgb(0x7C, 0x3A, 0xED),
            Accent2 = Color.FromRgb(0x06, 0xB6, 0xD4),
            UiEntry = "standalone.html",
            AllowDevTools = options.Shell.AllowDevTools,
            ExtraInternalHosts = options.Shell.InternalHosts,
        });
        window.SetTitle(app.DisplayName, $"{app.DisplayName} — {options.DisplayName}");
        window.SetBadge(app.EnvironmentName, ShellTheme.Parse(app.EnvironmentColor, Colors.SlateBlue), app.EnvironmentName, clickable: false);
        window.AddAction("", "Reload app (F5)", window.ReloadApp, ActionScope.AppOnly);
        if (options.Shell.AllowDevTools)
            window.AddAction("", "Developer tools (F12)", window.OpenAppDevTools, ActionScope.AppOnly);
        window.AddAction("", "Open in browser", () => WebViewHost.OpenExternal(url), ActionScope.AppOnly);
        window.Show();
        _ = ShowAsync(window, url);
    }

    private static async Task ShowAsync(ShellWindow window, string url)
    {
        await window.NavigateAppAsync(url);
        window.ShowApp();
    }
}
