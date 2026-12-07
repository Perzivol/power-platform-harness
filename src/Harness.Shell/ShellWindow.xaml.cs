using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace Harness.Shell;

public enum ActionScope { Always, AppOnly, UiOnly }

public sealed class ShellOptions
{
    public string Title { get; init; } = "Harness";
    /// <summary>Segoe Fluent Icons glyph shown in the app tile.</summary>
    public string IconGlyph { get; init; } = "";
    public Color Accent { get; init; } = Color.FromRgb(0x4F, 0x46, 0xE5);
    public Color Accent2 { get; init; } = Color.FromRgb(0x06, 0xB6, 0xD4);
    /// <summary>Entry page of the harness UI, relative to wwwroot.</summary>
    public string UiEntry { get; init; } = "index.html";
    public bool AllowDevTools { get; init; }
    /// <summary>Popup windows host only an app view (no harness UI).</summary>
    public bool IsPopup { get; init; }
    /// <summary>Folder name under %LOCALAPPDATA%\PowerPlatformHarness used for window placement.</summary>
    public string? StorageName { get; init; }
    public IEnumerable<string>? ExtraInternalHosts { get; init; }

    public ShellOptions AsPopup() => new()
    {
        Title = Title, IconGlyph = IconGlyph, Accent = Accent, Accent2 = Accent2,
        AllowDevTools = AllowDevTools, IsPopup = true, ExtraInternalHosts = ExtraInternalHosts,
    };
}

/// <summary>
/// Chromeless Windows 11 style window: custom rounded title bar, DWM rounded corners,
/// dark-mode aware, Snap Layouts on the maximize button, and two WebViews:
/// <see cref="UiView"/> for the harness's own HTML UI and <see cref="AppView"/> for the
/// Power Platform app being hosted.
/// </summary>
public partial class ShellWindow : Window
{
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<(Button Button, ActionScope Scope)> _actions = [];
    private readonly HashSet<Button> _suppressed = [];
    private IntPtr _hwnd;

    public ShellOptions Options { get; }
    public UiBridge Bridge { get; }
    public HostPolicy Hosts { get; }
    /// <summary>Completes when both WebViews are initialized.</summary>
    public Task Ready => _ready.Task;
    public bool IsAppVisible { get; private set; }

    public event EventHandler? BadgeClicked;
    /// <summary>Raised when the app view finishes a top-level navigation (success flag).</summary>
    public event EventHandler<bool>? AppNavigationCompleted;

    public ShellWindow(ShellOptions options)
    {
        Options = options;
        InitializeComponent();
        Bridge = new UiBridge(Dispatcher, WebViewHost.UiOrigin);
        Hosts = new HostPolicy(options.ExtraInternalHosts);

        Title = options.Title;
        TitleText.Text = options.Title;
        AppIconGlyph.Text = options.IconGlyph;
        AppIconStop1.Color = options.Accent;
        AppIconStop2.Color = options.Accent2;

        ApplyTheme();
        if (!options.IsPopup) RestorePlacement();
        else { Width = 1100; Height = 760; }

        SourceInitialized += OnSourceInitialized;
        Loaded += async (_, _) => await InitializeWebViewsAsync();
        StateChanged += (_, _) => UpdateMaximizeVisuals();
        Closing += (_, _) => SavePlacement();
        Closed += (_, _) => SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    // ───────────────────────────── Public API ─────────────────────────────

    public void SetTitle(string title, string? windowTitle = null)
    {
        TitleText.Text = title;
        Title = windowTitle ?? title;
    }

    /// <summary>Environment pill next to the title. Pass null text to hide it.</summary>
    public void SetBadge(string? text, Color? color = null, string? tooltip = null, bool clickable = true)
    {
        BadgeButton.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        BadgeText.Text = text ?? "";
        BadgeDot.Fill = new SolidColorBrush(color ?? Options.Accent);
        BadgeButton.ToolTip = tooltip;
        BadgeChevron.Visibility = clickable ? Visibility.Visible : Visibility.Collapsed;
        BadgeButton.IsHitTestVisible = clickable;
    }

    /// <summary>Small live-status dot next to the title. Null hides it.</summary>
    public void SetStatus(Color? color, string? tooltip = null)
    {
        StatusDot.Visibility = color is null ? Visibility.Collapsed : Visibility.Visible;
        if (color is { } c) StatusDot.Fill = new SolidColorBrush(c);
        StatusDot.ToolTip = tooltip;
    }

    public Button AddAction(string glyph, string tooltip, Action onClick, ActionScope scope = ActionScope.Always)
    {
        var button = new Button
        {
            Content = glyph,
            ToolTip = tooltip,
            Style = (Style)Resources["TitleButton"],
        };
        button.Click += (_, _) => onClick();
        ActionsPanel.Children.Add(button);
        _actions.Add((button, scope));
        UpdateActionVisibility();
        return button;
    }

    /// <summary>Hide or show an action regardless of its scope (for actions that only apply in some modes).</summary>
    public void SetActionAvailable(Button action, bool available)
    {
        if (available) _suppressed.Remove(action); else _suppressed.Add(action);
        UpdateActionVisibility();
    }

    public void ShowUi()
    {
        IsAppVisible = false;
        AppView.Visibility = Visibility.Collapsed;
        UiView.Visibility = Visibility.Visible;
        UpdateActionVisibility();
        UiView.Focus();
    }

    public void ShowApp()
    {
        IsAppVisible = true;
        UiView.Visibility = Visibility.Collapsed;
        AppView.Visibility = Visibility.Visible;
        UpdateActionVisibility();
        AppView.Focus();
    }

    /// <summary>Navigate the app view (after <see cref="Ready"/>).</summary>
    public async Task NavigateAppAsync(string url)
    {
        await Ready;
        AppView.CoreWebView2.Navigate(url);
    }

    public void ReloadApp()
    {
        if (AppView.CoreWebView2 is not null) AppView.CoreWebView2.Reload();
    }

    public void OpenAppDevTools()
    {
        if (Options.AllowDevTools) AppView.CoreWebView2?.OpenDevToolsWindow();
    }

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    // ───────────────────────────── WebView setup ─────────────────────────────

    private async Task InitializeWebViewsAsync()
    {
        try
        {
            var env = await WebViewHost.GetEnvironmentAsync();
            var background = (Color)Resources["Shell.BackgroundColor"];
            UiView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(background.R, background.G, background.B);
            AppView.DefaultBackgroundColor = UiView.DefaultBackgroundColor;

            if (!Options.IsPopup)
            {
                await UiView.EnsureCoreWebView2Async(env);
                ConfigureUiView(UiView.CoreWebView2);
            }
            else
            {
                UiView.Visibility = Visibility.Collapsed;
                ShowApp();
            }

            await AppView.EnsureCoreWebView2Async(env);
            ConfigureAppView(AppView.CoreWebView2);

            _ready.TrySetResult();
            if (!Options.IsPopup)
            {
                // Give the UI keyboard focus once it has loaded so shortcuts work immediately.
                UiView.CoreWebView2.NavigationCompleted += (_, _) => { if (!IsAppVisible && IsActive) UiView.Focus(); };
                UiView.CoreWebView2.Navigate($"{WebViewHost.UiOrigin}/{Options.UiEntry}");
            }
        }
        catch (WebView2RuntimeNotFoundException)
        {
            _ready.TrySetCanceled();
            var answer = MessageBox.Show(this,
                "The Microsoft Edge WebView2 Runtime is required but was not found.\n\nOpen the download page now?",
                Options.Title, MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer == MessageBoxResult.Yes)
                WebViewHost.OpenExternal("https://developer.microsoft.com/microsoft-edge/webview2/");
            Close();
        }
        catch (Exception ex)
        {
            _ready.TrySetException(ex);
            MessageBox.Show(this, $"Could not start the embedded browser:\n\n{ex.Message}", Options.Title,
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ConfigureUiView(CoreWebView2 core)
    {
        core.SetVirtualHostNameToFolderMapping(WebViewHost.UiHost, WebViewHost.WebRoot, CoreWebView2HostResourceAccessKind.Allow);
        var s = core.Settings;
        s.AreDefaultContextMenusEnabled = Options.AllowDevTools;
        s.AreDevToolsEnabled = Options.AllowDevTools;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = Options.AllowDevTools;
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;

        Bridge.Attach(core);

        // Links inside the harness UI never navigate the UI away; they open in the browser.
        core.NavigationStarting += (_, e) =>
        {
            if (e.Uri.StartsWith(WebViewHost.UiOrigin + "/", StringComparison.OrdinalIgnoreCase)) return;
            e.Cancel = true;
            WebViewHost.OpenExternal(e.Uri);
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            WebViewHost.OpenExternal(e.Uri);
        };
    }

    private void ConfigureAppView(CoreWebView2 core)
    {
        // Demo pages are served from the harness folder too; the bridge is NOT attached here.
        core.SetVirtualHostNameToFolderMapping(WebViewHost.UiHost, WebViewHost.WebRoot, CoreWebView2HostResourceAccessKind.Allow);
        var s = core.Settings;
        s.IsStatusBarEnabled = false;
        s.AreDevToolsEnabled = Options.AllowDevTools;
        s.AreDefaultContextMenusEnabled = true;

        core.PermissionRequested += (_, e) =>
        {
            // Code apps local development: only the Power Apps player (or loopback) may reach the
            // local dev server, and only in a harness configured for it. Everything else keeps the
            // default (prompt/deny).
            if (WebViewHost.AllowsLocalNetwork &&
                e.PermissionKind.ToString().Contains("LocalNetwork", StringComparison.OrdinalIgnoreCase) &&
                HostPolicy.MayReachLocalNetwork(e.Uri))
                e.State = CoreWebView2PermissionState.Allow;
        };

        core.NewWindowRequested += OnAppNewWindowRequested;
        core.NavigationCompleted += (_, e) => AppNavigationCompleted?.Invoke(this, e.IsSuccess);

        if (Options.IsPopup)
        {
            core.DocumentTitleChanged += (_, _) =>
            {
                var t = string.IsNullOrWhiteSpace(core.DocumentTitle) ? Options.Title : core.DocumentTitle;
                SetTitle(t);
            };
            core.WindowCloseRequested += (_, _) => Close();
        }

        core.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited
                or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    var r = MessageBox.Show(this, "The app stopped responding. Reload it?", Options.Title,
                        MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (r == MessageBoxResult.Yes) ReloadApp();
                });
            }
        };
    }

    /// <summary>
    /// Popups that stay on Microsoft/Power Platform hosts open in a harness window with
    /// <c>window.opener</c> preserved (auth and "open in new window" flows keep working);
    /// everything else goes to the default browser.
    /// </summary>
    private async void OnAppNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        if (!Hosts.IsInternal(e.Uri))
        {
            e.Handled = true;
            WebViewHost.OpenExternal(e.Uri);
            return;
        }

        var deferral = e.GetDeferral();
        try
        {
            var popup = new ShellWindow(Options.AsPopup());
            if (e.WindowFeatures.HasSize && e.WindowFeatures.Width > 200 && e.WindowFeatures.Height > 200)
            {
                popup.Width = e.WindowFeatures.Width;
                popup.Height = e.WindowFeatures.Height + 46;
            }
            popup.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            popup.Owner = null;
            popup.Show();
            await popup.Ready;
            e.NewWindow = popup.AppView.CoreWebView2;
            e.Handled = true;
        }
        catch
        {
            e.Handled = true;
            WebViewHost.OpenExternal(e.Uri);
        }
        finally
        {
            deferral.Complete();
        }
    }

    // ───────────────────────────── Chrome / theme ─────────────────────────────

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        ApplyDwm();
        UpdateMaximizeVisuals();
    }

    private void ApplyDwm()
    {
        var border = (Color)Resources["Shell.BorderColor"];
        Native.ApplyWindowStyle(_hwnd, ShellTheme.IsDark(Resources), border);
    }

    private void ApplyTheme()
    {
        ShellTheme.Apply(Resources, Native.SystemUsesDarkTheme());
        if (_hwnd != IntPtr.Zero) ApplyDwm();
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General) Dispatcher.BeginInvoke(ApplyTheme);
    }

    private void UpdateMaximizeVisuals()
    {
        bool max = WindowState == WindowState.Maximized;
        MaxButton.Content = max ? "" : "";
        MaxButton.ToolTip = max ? "Restore" : "Maximize";
        // WindowChrome lets a maximized window overhang the screen by the resize border.
        RootGrid.Margin = max ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
    }

    private void UpdateActionVisibility()
    {
        foreach (var (button, scope) in _actions)
        {
            bool visible = scope switch
            {
                ActionScope.AppOnly => IsAppVisible,
                ActionScope.UiOnly => !IsAppVisible,
                _ => true,
            } && !_suppressed.Contains(button);
            button.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OnBadgeClick(object sender, RoutedEventArgs e) => BadgeClicked?.Invoke(this, EventArgs.Empty);
    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximize(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5 && IsAppVisible) { ReloadApp(); e.Handled = true; }
        else if (e.Key == Key.F12 && IsAppVisible && Options.AllowDevTools) { OpenAppDevTools(); e.Handled = true; }
    }

    /// <summary>Report the maximize button as HTMAXBUTTON so Windows 11 shows Snap Layouts.</summary>
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case Native.WM_NCHITTEST:
                if (IsOver(MaxButton, lParam))
                {
                    MaxButton.Tag = "hover";
                    handled = true;
                    return Native.HTMAXBUTTON;
                }
                MaxButton.Tag = null;
                break;
            case Native.WM_NCLBUTTONDOWN when wParam.ToInt32() == Native.HTMAXBUTTON:
                handled = true;
                break;
            case Native.WM_NCLBUTTONUP when wParam.ToInt32() == Native.HTMAXBUTTON:
                handled = true;
                ToggleMaximize();
                break;
            case Native.WM_NCMOUSELEAVE:
                MaxButton.Tag = null;
                break;
        }
        return IntPtr.Zero;
    }

    private static bool IsOver(FrameworkElement element, IntPtr lParam)
    {
        if (!element.IsVisible) return false;
        long v = lParam.ToInt64();
        var screen = new Point((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF));
        try
        {
            var p = element.PointFromScreen(screen);
            return p.X >= 0 && p.Y >= 0 && p.X < element.ActualWidth && p.Y < element.ActualHeight;
        }
        catch (InvalidOperationException) { return false; }
    }

    // ───────────────────────────── Placement ─────────────────────────────

    private sealed class Placement
    {
        public double Left { get; set; } = double.NaN;
        public double Top { get; set; } = double.NaN;
        public double Width { get; set; }
        public double Height { get; set; }
        public bool Maximized { get; set; }
    }

    private JsonStore<Placement>? PlacementStore =>
        Options.StorageName is null ? null : new JsonStore<Placement>(Path.Combine(AppPaths.For(Options.StorageName), "window.json"));

    private void RestorePlacement()
    {
        var p = PlacementStore?.Load();
        if (p is null || p.Width < MinWidth || p.Height < MinHeight) return;
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var rect = new Rect(p.Left, p.Top, p.Width, p.Height);
        if (double.IsNaN(p.Left) || !screen.IntersectsWith(rect)) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = p.Left; Top = p.Top; Width = p.Width; Height = p.Height;
        if (p.Maximized) WindowState = WindowState.Maximized;
    }

    private void SavePlacement()
    {
        if (Options.IsPopup || PlacementStore is not { } store) return;
        var r = RestoreBounds;
        if (r.IsEmpty) return;
        try
        {
            store.Save(new Placement
            {
                Left = r.Left, Top = r.Top, Width = r.Width, Height = r.Height,
                Maximized = WindowState == WindowState.Maximized,
            });
        }
        catch { /* best effort */ }
    }
}
