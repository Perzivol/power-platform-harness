using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using Harness.Shell;

namespace Harness.CodeApps;

public enum SessionStep { Dependencies, DevServer, Host, Opening }
public enum StepState { Pending, Running, Done, Skipped, Failed }

public sealed record LogLine(string Source, string Text, string Kind);

/// <summary>Per-project launch settings (persisted with the recent-projects list).</summary>
public sealed class LaunchSettings
{
    /// <summary>Run `npm install` automatically when node_modules is missing.</summary>
    public bool AutoInstall { get; set; } = true;
    /// <summary>Ask the player to hide its header so the app looks native.</summary>
    public bool HideNavBar { get; set; } = true;
    /// <summary>Override for the dev command; default `npm run dev`.</summary>
    public string? DevCommand { get; set; }
    /// <summary>Optional dev-server port passed as `-- --port N`.</summary>
    public int? Port { get; set; }
}

/// <summary>
/// Runs a code app the way the Power Apps docs describe, but unattended:
/// npm install → npm run dev → find the "Local Play" URL (Vite plugin output, or
/// `pa app run` / legacy `pac code run`) → hand the URL to the window.
/// All child processes go in a kill-on-close Job Object.
/// </summary>
public sealed partial class DevSession : IAsyncDisposable
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };

    private readonly CodeAppProject _project;
    private readonly LaunchSettings _settings;
    private readonly List<Process> _processes = [];
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<string> _localUrl = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<string> _playUrl = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Timer? _healthTimer;

    public event Action<LogLine>? Log;
    public event Action<SessionStep, StepState, string?>? StepChanged;
    public event Action<bool>? HealthChanged;
    /// <summary>The dev server process ended (crash or Ctrl+C) while the session was running.</summary>
    public event Action<int>? DevServerExited;

    public string? LocalUrl { get; private set; }
    public string? PlayUrl { get; private set; }
    public bool IsHealthy { get; private set; }

    public DevSession(CodeAppProject project, LaunchSettings settings)
    {
        _project = project;
        _settings = settings;
    }

    public async Task<string> StartAsync()
    {
        var ct = _cts.Token;
        var npm = ToolLocator.Find("npm") ?? throw new InvalidOperationException(
            "npm was not found on PATH. Install Node.js LTS from https://nodejs.org and restart the harness.");

        // 1. Dependencies
        if (!_project.HasNodeModules && _settings.AutoInstall)
        {
            Step(SessionStep.Dependencies, StepState.Running, "npm install");
            int code = await RunToCompletionAsync("npm", npm, "install", ct);
            if (code != 0)
            {
                Step(SessionStep.Dependencies, StepState.Failed, $"npm install exited with {code}");
                throw new InvalidOperationException($"npm install failed (exit code {code}). See the log for details.");
            }
            Step(SessionStep.Dependencies, StepState.Done, "Installed");
        }
        else
        {
            Step(SessionStep.Dependencies, _project.HasNodeModules ? StepState.Done : StepState.Skipped,
                _project.HasNodeModules ? "node_modules present" : "Auto-install off");
        }

        // 2. Dev server
        string devArgs = _settings.Port is int port ? $"run dev -- --port {port}" : "run dev";
        string devLabel = _settings.DevCommand ?? $"npm {devArgs}";
        Step(SessionStep.DevServer, StepState.Running, devLabel);
        var dev = _settings.DevCommand is { Length: > 0 } custom
            ? StartRaw("dev", custom)
            : StartTool("dev", npm, devArgs);
        _ = dev.WaitForExitAsync().ContinueWith(t =>
        {
            if (_cts.IsCancellationRequested) return;
            int exit = SafeExitCode(dev);
            Emit("harness", $"Dev server exited with code {exit}.", "err");
            _localUrl.TrySetException(new InvalidOperationException($"The dev server exited with code {exit} before it was ready."));
            DevServerExited?.Invoke(exit);
        }, TaskScheduler.Default);

        LocalUrl = await WithTimeout(_localUrl.Task, TimeSpan.FromSeconds(120),
            "The dev server did not report a local URL within 2 minutes.", ct);
        Step(SessionStep.DevServer, StepState.Done, LocalUrl);
        StartHealthChecks();

        // 3. Power Apps local host → Local Play URL
        Step(SessionStep.Host, StepState.Running, _project.HasVitePlugin ? "Power Apps Vite plugin" : "Starting Power Apps local host");
        string play;
        if (_project.HasVitePlugin)
        {
            play = await WaitOrNull(_playUrl.Task, TimeSpan.FromSeconds(8), ct) ?? await StartHostCliAsync(ct);
        }
        else
        {
            play = await WaitOrNull(_playUrl.Task, TimeSpan.FromSeconds(2), ct) ?? await StartHostCliAsync(ct);
        }

        if (_settings.HideNavBar && !play.Contains("hidenavbar", StringComparison.OrdinalIgnoreCase))
            play += (play.Contains('?') ? "&" : "?") + "hidenavbar=true";

        PlayUrl = play;
        Step(SessionStep.Host, StepState.Done, "Local Play URL ready");
        Emit("harness", $"Local Play: {play}", "ok");
        return play;
    }

    /// <summary>Fallback for projects without the Vite plugin: `pa app run`, then legacy `pac code run`.</summary>
    private async Task<string> StartHostCliAsync(CancellationToken ct)
    {
        var pa = ToolLocator.Find("pa");
        var pac = ToolLocator.Find("pac");
        if (pa is not null)
        {
            Emit("harness", "Starting `pa app run` …", "sys");
            StartTool("pa", pa, $"app run --local-app-url {LocalUrl}");
        }
        else if (pac is not null)
        {
            Emit("harness", "Power Apps CLI (`pa`) not found; trying legacy `pac code run` …", "sys");
            StartTool("pac", pac, $"code run --appUrl {LocalUrl}");
        }
        else
        {
            throw new InvalidOperationException(
                "This project does not use the Power Apps Vite plugin and the Power Apps CLI is not installed.\n" +
                "Install it with:  npm install --global @microsoft/power-apps-cli");
        }

        var url = await WaitOrNull(_playUrl.Task, TimeSpan.FromSeconds(90), ct);
        if (url is not null) return url;

        // Last resort: build the URL the CLI would have printed.
        if (_project.EnvironmentId is null)
            throw new InvalidOperationException("No Local Play URL was reported and power.config.json has no environmentId. Run `pa app init` in the project first.");
        Emit("harness", "No Local Play URL reported; constructing one from power.config.json.", "sys");
        return $"{_project.PlayerBaseUrl}/play/e/{_project.EnvironmentId}/a/local?_localAppUrl={LocalUrl}&_localConnectionUrl=http://localhost:8080/";
    }

    // ───────────────────────────── Processes ─────────────────────────────

    private Dictionary<string, string> ChildEnvironment() => new()
    {
        ["BROWSER"] = "none",          // Vite: don't open a browser tab
        ["NO_COLOR"] = "1",
        ["FORCE_COLOR"] = "0",
    };

    private Process StartTool(string source, string exePath, string args)
    {
        Emit("harness", $"> {Path.GetFileNameWithoutExtension(exePath)} {args}", "sys");
        var p = ToolLocator.Start(exePath, args, _project.Folder, ChildEnvironment());
        Track(source, p);
        return p;
    }

    private Process StartRaw(string source, string commandLine)
    {
        Emit("harness", $"> {commandLine}", "sys");
        var psi = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
            Arguments = $"/d /s /c \"{commandLine}\"",
            WorkingDirectory = _project.Folder,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        foreach (var (k, v) in ChildEnvironment()) psi.Environment[k] = v;
        var p = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start: {commandLine}");
        Track(source, p);
        return p;
    }

    private void Track(string source, Process p)
    {
        JobObject.Shared.Add(p);
        lock (_processes) _processes.Add(p);
        p.OutputDataReceived += (_, e) => { if (e.Data is not null) OnOutput(source, e.Data, isError: false); };
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) OnOutput(source, e.Data, isError: true); };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
    }

    private async Task<int> RunToCompletionAsync(string source, string exe, string args, CancellationToken ct)
    {
        var p = StartTool(source, exe, args);
        await p.WaitForExitAsync(ct);
        return p.ExitCode;
    }

    private void OnOutput(string source, string raw, bool isError)
    {
        var text = AnsiRegex().Replace(raw, "").TrimEnd();
        if (text.Length == 0) return;

        foreach (Match m in UrlRegex().Matches(text))
        {
            var url = m.Value.TrimEnd('.', ',', ')', ']');
            if (url.Contains("/play/", StringComparison.OrdinalIgnoreCase) && url.Contains("local", StringComparison.OrdinalIgnoreCase))
                _playUrl.TrySetResult(url);
            else if (IsLocal(url) && (text.Contains("Local", StringComparison.OrdinalIgnoreCase) || source == "dev"))
                _localUrl.TrySetResult(url.EndsWith('/') ? url : url + "/");
        }

        var kind = isError || ErrorWords().IsMatch(text) ? "err" : "out";
        Emit(source, text, kind);
    }

    private static bool IsLocal(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) &&
        (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) &&
        (u.IsLoopback || u.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase));

    // ───────────────────────────── Health ─────────────────────────────

    private void StartHealthChecks()
    {
        _healthTimer = new Timer(async _ =>
        {
            bool ok;
            try
            {
                using var resp = await Http.GetAsync(LocalUrl, HttpCompletionOption.ResponseHeadersRead);
                ok = (int)resp.StatusCode < 500;
            }
            catch { ok = false; }
            if (ok != IsHealthy)
            {
                IsHealthy = ok;
                HealthChanged?.Invoke(ok);
            }
        }, null, TimeSpan.Zero, TimeSpan.FromSeconds(4));
    }

    // ───────────────────────────── Helpers ─────────────────────────────

    public void MarkOpening(StepState state, string? detail = null) => Step(SessionStep.Opening, state, detail);

    private void Step(SessionStep step, StepState state, string? detail) => StepChanged?.Invoke(step, state, detail);
    private void Emit(string source, string text, string kind) => Log?.Invoke(new LogLine(source, text, kind));

    private static async Task<T> WithTimeout<T>(Task<T> task, TimeSpan timeout, string message, CancellationToken ct)
    {
        var done = await Task.WhenAny(task, Task.Delay(timeout, ct));
        ct.ThrowIfCancellationRequested();
        if (done != task) throw new TimeoutException(message);
        return await task;
    }

    private static async Task<T?> WaitOrNull<T>(Task<T> task, TimeSpan timeout, CancellationToken ct) where T : class
    {
        var done = await Task.WhenAny(task, Task.Delay(timeout, ct));
        ct.ThrowIfCancellationRequested();
        return done == task && task.IsCompletedSuccessfully ? task.Result : null;
    }

    private static int SafeExitCode(Process p)
    {
        try { return p.ExitCode; } catch { return -1; }
    }

    /// <summary>Synchronously kill every child process (used when the window closes).</summary>
    public void Kill()
    {
        _cts.Cancel();
        _healthTimer?.Dispose();
        Process[] list;
        lock (_processes) list = [.. _processes];
        foreach (var p in list)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Kill();
        Process[] list;
        lock (_processes) list = [.. _processes];
        foreach (var p in list)
        {
            try { await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
            p.Dispose();
        }
        _localUrl.TrySetCanceled();
        _playUrl.TrySetCanceled();
    }

    [GeneratedRegex(@"\x1B\[[0-9;?]*[ -/]*[@-~]")]
    private static partial Regex AnsiRegex();

    [GeneratedRegex(@"https?://[^\s'""<>]+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"\b(error|failed|ERR!|exception)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ErrorWords();
}
