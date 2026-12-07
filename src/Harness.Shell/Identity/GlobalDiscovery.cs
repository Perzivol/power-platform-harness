using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Harness.Shell.Identity;

/// <summary>A Dataverse environment the signed-in user is a member of (Global Discovery Service "Instance").</summary>
public sealed record DataverseInstance(
    string Id,                 // OrganizationId
    string? EnvironmentId,     // Power Platform environment id (used by the Power Platform API and the player)
    string UniqueName,
    string? UrlName,
    string FriendlyName,
    string Url,                // https://org.crm.dynamics.com
    string? Region,
    string? Version,
    int OrganizationType,
    bool IsUserSysAdmin,
    int State);

/// <summary>Shared HTTP plumbing for Power Platform calls made as the signed-in user.</summary>
public static class PowerPlatformHttp
{
    public static readonly HttpClient Client = Create();

    private static HttpClient Create()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PowerPlatformHarness/1.0");
        return http;
    }

    public static async Task<(int Status, string Body)> GetAsync(string url, string token, CancellationToken ct, bool odata = false)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (odata)
        {
            req.Headers.Add("OData-MaxVersion", "4.0");
            req.Headers.Add("OData-Version", "4.0");
        }
        using var resp = await Client.SendAsync(req, ct);
        return ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync(ct));
    }

    /// <summary>The "error.message" of an OData / ARM style error body, or a trimmed body.</summary>
    public static string ErrorMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var m)) return m.GetString() ?? "Unknown error";
                if (err.ValueKind == JsonValueKind.String) return err.GetString() ?? "Unknown error";
            }
            if (doc.RootElement.TryGetProperty("message", out var msg)) return msg.GetString() ?? "Unknown error";
        }
        catch (JsonException) { }
        return body.Length > 240 ? body[..240] + "…" : body;
    }

    public static JsonElement Obj(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;
}

/// <summary>Global Discovery Service: every Dataverse environment the signed-in user can reach.</summary>
public static class GlobalDiscovery
{
    public static string[] Scopes(CloudEndpoints cloud) => Identity.Scopes.Dataverse(cloud.GlobalDiscovery);

    public static async Task<List<DataverseInstance>> ListAsync(AuthService auth, CancellationToken ct)
    {
        var cloud = auth.Cloud;
        var token = await auth.GetTokenAsync(Scopes(cloud), ct);
        const string select = "Id,EnvironmentId,UniqueName,UrlName,FriendlyName,Url,Region,Version,OrganizationType,IsUserSysAdmin,State";
        var (status, body) = await PowerPlatformHttp.GetAsync(
            $"{cloud.GlobalDiscovery}/api/discovery/v2.0/Instances?$select={select}", token, ct, odata: true);
        if (status is < 200 or > 299)
            throw new InvalidOperationException($"Global Discovery Service returned {status}: {PowerPlatformHttp.ErrorMessage(body)}");

        using var doc = JsonDocument.Parse(body);
        var list = new List<DataverseInstance>();
        foreach (var i in doc.RootElement.GetProperty("value").EnumerateArray())
        {
            list.Add(new DataverseInstance(
                Id: i.Str("Id") ?? "",
                EnvironmentId: i.Str("EnvironmentId"),
                UniqueName: i.Str("UniqueName") ?? "",
                UrlName: i.Str("UrlName"),
                FriendlyName: i.Str("FriendlyName") ?? i.Str("UniqueName") ?? "",
                Url: (i.Str("Url") ?? "").TrimEnd('/'),
                Region: i.Str("Region"),
                Version: i.Str("Version"),
                OrganizationType: i.TryGetProperty("OrganizationType", out var ot) && ot.ValueKind == JsonValueKind.Number ? ot.GetInt32() : 0,
                IsUserSysAdmin: i.TryGetProperty("IsUserSysAdmin", out var ad) && ad.ValueKind == JsonValueKind.True,
                State: i.TryGetProperty("State", out var st) && st.ValueKind == JsonValueKind.Number ? st.GetInt32() : 0));
        }
        return list;
    }
}
