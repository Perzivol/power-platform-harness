using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace Harness.Shell;

/// <summary>
/// JSON-RPC style bridge between the harness's own HTML UI and C#.
/// Only messages whose source is the harness origin are accepted, so pages loaded from
/// Power Platform (in the app view) can never call into the host.
/// </summary>
/// <remarks>
/// UI → host: <c>{ id, method, params }</c>, answered with <c>{ id, ok, result | error }</c>.
/// Host → UI events: <c>{ event, payload }</c>.
/// </remarks>
public sealed class UiBridge
{
    public delegate Task<object?> Handler(JsonElement parameters);

    private readonly Dictionary<string, Handler> _handlers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dispatcher _dispatcher;
    private readonly string _trustedOrigin;
    private CoreWebView2? _core;

    public UiBridge(Dispatcher dispatcher, string trustedOrigin)
    {
        _dispatcher = dispatcher;
        _trustedOrigin = trustedOrigin.TrimEnd('/');
    }

    internal void Attach(CoreWebView2 core)
    {
        _core = core;
        core.WebMessageReceived += OnMessage;
    }

    public void Handle(string method, Handler handler) => _handlers[method] = handler;

    /// <summary>Register a synchronous handler (runs on the UI thread).</summary>
    public void HandleSync(string method, Func<JsonElement, object?> handler) =>
        _handlers[method] = p => Task.FromResult(handler(p));

    /// <summary>Push an event to the UI. Safe to call from any thread.</summary>
    public void Emit(string evt, object? payload = null)
    {
        var json = JsonSerializer.Serialize(new { @event = evt, payload }, Json.Options);
        _dispatcher.BeginInvoke(() =>
        {
            try { _core?.PostWebMessageAsJson(json); }
            catch (InvalidOperationException) { /* webview closed */ }
        });
    }

    private async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(_trustedOrigin + "/", StringComparison.OrdinalIgnoreCase)) return;

        string? id = null;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            id = root.TryGetProperty("id", out var idEl) ? idEl.ToString() : null;
            var method = root.GetProperty("method").GetString() ?? "";
            var parameters = root.TryGetProperty("params", out var p) ? p.Clone() : default;

            if (!_handlers.TryGetValue(method, out var handler))
                throw new InvalidOperationException($"Unknown method '{method}'.");

            var result = await handler(parameters);
            Reply(id, new { id, ok = true, result });
        }
        catch (Exception ex)
        {
            Reply(id, new { id, ok = false, error = ex.Message });
        }
    }

    private void Reply(string? id, object message)
    {
        if (id is null || _core is null) return;
        try { _core.PostWebMessageAsJson(JsonSerializer.Serialize(message, Json.Options)); }
        catch (InvalidOperationException) { /* webview closed */ }
    }
}

public static class JsonElementExtensions
{
    public static string? Str(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    public static bool Bool(this JsonElement e, string name, bool fallback = false) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) &&
        v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;
}
