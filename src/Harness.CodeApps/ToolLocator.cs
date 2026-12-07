using System.Diagnostics;
using System.IO;

namespace Harness.CodeApps;

/// <summary>Finds developer tools on PATH (Windows resolves npm/pa as .cmd shims).</summary>
public static class ToolLocator
{
    public sealed record Tool(string Name, string? Path, string? Version)
    {
        public bool Found => Path is not null;
    }

    public static string? Find(string name)
    {
        var exts = System.IO.Path.HasExtension(name) ? [""] : new[] { ".cmd", ".exe", ".bat", ".ps1" };
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var dir in dirs)
            foreach (var ext in exts)
            {
                try
                {
                    var candidate = System.IO.Path.Combine(dir, name + ext);
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException) { /* bad PATH entry */ }
            }
        return null;
    }

    public static async Task<Tool[]> ProbeAsync()
    {
        var tasks = new[]
        {
            ProbeOne("node", "node", "--version"),
            ProbeOne("npm", "npm", "--version"),
            ProbeOne("pa", "pa", "--version"),
            ProbeOne("pac", "pac", "help"),
        };
        return await Task.WhenAll(tasks);
    }

    private static async Task<Tool> ProbeOne(string label, string exe, string args)
    {
        var path = Find(exe);
        if (path is null) return new Tool(label, null, null);
        try
        {
            using var p = Start(path, args, workingDirectory: null);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var output = await p.StandardOutput.ReadToEndAsync(cts.Token);
            await p.WaitForExitAsync(cts.Token);
            var line = output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && char.IsDigit(l.TrimStart('v')[0]))
                       ?? output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("Version", StringComparison.OrdinalIgnoreCase));
            return new Tool(label, path, line?.Replace("Version:", "", StringComparison.OrdinalIgnoreCase).Trim().Split('+', ' ')[0]);
        }
        catch
        {
            return new Tool(label, path, null);
        }
    }

    /// <summary>Starts a tool through cmd.exe so .cmd shims work, with output redirected.</summary>
    public static Process Start(string commandOrPath, string args, string? workingDirectory,
        IDictionary<string, string>? env = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
            Arguments = $"/d /s /c \"\"{commandOrPath}\" {args}\"",
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        if (env is not null)
            foreach (var (k, v) in env) psi.Environment[k] = v;
        return Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {commandOrPath}.");
    }
}
