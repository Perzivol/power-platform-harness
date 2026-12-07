using System.Text.Json;
using Harness.Shell;
using Harness.Shell.Identity;

namespace Harness.CodeApps;

/// <summary>A Power Platform environment searched for code apps.</summary>
public sealed class AppEnvironment
{
    public string Id { get; set; } = "";              // Power Platform environment id
    public string Name { get; set; } = "";
    public string? Url { get; set; }                  // Dataverse URL, when it has one
    public string? Region { get; set; }
    public string Color { get; set; } = "#6366F1";
    public bool IsAdmin { get; set; }
}

/// <summary>A published app the signed-in user can open.</summary>
public sealed class PublishedApp
{
    public string Id { get; set; } = "";              // app id (the "name" in the API)
    public string DisplayName { get; set; } = "";
    public string? Description { get; set; }
    public string? AppType { get; set; }
    public string EnvironmentId { get; set; } = "";
    public string EnvironmentName { get; set; } = "";
    public string EnvironmentColor { get; set; } = "#6366F1";
    public string? Owner { get; set; }
    public DateTimeOffset? LastModified { get; set; }
    public string? ImageUrl { get; set; }
    public string? BackgroundColor { get; set; }
    public string PlayUrl { get; set; } = "";
}

public sealed record EnvAppsResult(List<PublishedApp> Apps, string? Error, bool NoAccess = false);

public interface IAppSource
{
    string[] SignInScopes { get; }
    Task<List<AppEnvironment>> ListEnvironmentsAsync(CancellationToken ct);
    Task<EnvAppsResult> ListAppsAsync(AppEnvironment env, CancellationToken ct);
}

/// <summary>
/// Real tenant: Global Discovery Service for the environments the user is a member of, then the
/// Power Platform API ("Apps - Get Apps", delegated PowerApps.Apps.Read) for the apps the user can open
/// in each, filtered to code apps by app type.
/// </summary>
public sealed class PowerPlatformAppSource : IAppSource
{
    private const string AppsApiVersion = "2022-03-01-preview";
    private readonly CodeAppsOptions _options;
    private readonly AuthService _auth;

    public PowerPlatformAppSource(CodeAppsOptions options, AuthService auth)
    {
        _options = options;
        _auth = auth;
    }

    public string[] SignInScopes => GlobalDiscovery.Scopes(_auth.Cloud);

    public async Task<List<AppEnvironment>> ListEnvironmentsAsync(CancellationToken ct)
    {
        var c = _options.Catalog;
        var found = (await GlobalDiscovery.ListAsync(_auth, ct))
            .Where(i => i.State == 0 && !string.IsNullOrEmpty(i.EnvironmentId))
            .Where(i => c.IncludeEnvironments.Count == 0 || c.IncludeEnvironments.Any(k => Matches(i, k)))
            .Where(i => !c.ExcludeEnvironments.Any(k => Matches(i, k)))
            .Select(i => new AppEnvironment
            {
                Id = i.EnvironmentId!,
                Name = i.FriendlyName,
                Url = i.Url,
                Region = i.Region,
                IsAdmin = i.IsUserSysAdmin,
            })
            .ToList();

        foreach (var id in c.ExtraEnvironmentIds.Where(id => !found.Any(f => f.Id.Equals(id, StringComparison.OrdinalIgnoreCase))))
            found.Add(new AppEnvironment { Id = id, Name = id });
        return found;
    }

    public async Task<EnvAppsResult> ListAppsAsync(AppEnvironment env, CancellationToken ct)
    {
        var token = await _auth.GetTokenAsync(Scopes.PowerPlatformApi(_auth.Cloud), ct);
        var apps = new List<PublishedApp>();
        string? url = $"{_auth.Cloud.PowerPlatformApi}/powerapps/environments/{Uri.EscapeDataString(env.Id)}/apps?api-version={AppsApiVersion}";

        for (int page = 0; url is not null && page < 20; page++)
        {
            var (status, body) = await PowerPlatformHttp.GetAsync(url, token, ct);
            if (status is 401 or 403) return new(apps, PowerPlatformHttp.ErrorMessage(body), NoAccess: true);
            if (status == 404) return new(apps, null); // environment without Power Apps
            if (status is < 200 or > 299) return new(apps, $"{status}: {PowerPlatformHttp.ErrorMessage(body)}");

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in value.EnumerateArray())
                {
                    var app = Parse(a, env);
                    if (app is not null && IsWanted(app)) apps.Add(app);
                }
            }
            url = doc.RootElement.Str("nextLink") ?? doc.RootElement.Str("@odata.nextLink");
        }
        return new(apps, null);
    }

    private bool IsWanted(PublishedApp app)
    {
        var types = _options.Catalog.AppTypes;
        return types.Count == 0 || types.Any(t => string.Equals(t, app.AppType, StringComparison.OrdinalIgnoreCase));
    }

    private PublishedApp? Parse(JsonElement a, AppEnvironment env)
    {
        var id = a.Str("name");
        var p = a.Obj("properties");
        if (id is null || p.ValueKind != JsonValueKind.Object) return null;

        var appType = p.Str("appType") ?? a.Str("appType");
        var images = p.Obj("appUris").Obj("imageUris");
        var image = images.ValueKind == JsonValueKind.Array ? images.EnumerateArray().Select(i => i.GetString()).FirstOrDefault(s => !string.IsNullOrEmpty(s)) : null;
        DateTimeOffset? modified = DateTimeOffset.TryParse(p.Str("lastModifiedTime"), out var m) ? m : null;

        var play = p.Str("appOpenUri");
        if (string.IsNullOrEmpty(play))
        {
            var tenant = _auth.User?.TenantId;
            play = $"{_auth.Cloud.PlayerHost}/play/e/{Uri.EscapeDataString(env.Id)}/a/{Uri.EscapeDataString(id)}" +
                   (tenant is null ? "" : $"?tenantId={tenant}");
        }

        return new PublishedApp
        {
            Id = id,
            DisplayName = p.Str("displayName") ?? id,
            Description = p.Str("description"),
            AppType = appType,
            EnvironmentId = env.Id,
            EnvironmentName = env.Name,
            EnvironmentColor = env.Color,
            Owner = p.Obj("owner").Str("displayName") ?? p.Obj("createdBy").Str("displayName"),
            LastModified = modified,
            ImageUrl = image,
            BackgroundColor = p.Str("backgroundColor"),
            PlayUrl = play,
        };
    }

    private static bool Matches(DataverseInstance i, string key) =>
        key.Equals(i.EnvironmentId, StringComparison.OrdinalIgnoreCase) ||
        key.Equals(i.UniqueName, StringComparison.OrdinalIgnoreCase) ||
        key.Equals(i.UrlName, StringComparison.OrdinalIgnoreCase) ||
        (Uri.TryCreate(i.Url, UriKind.Absolute, out var u) && key.Equals(u.Host, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Offline demo: a handful of environments with sample code apps.</summary>
public sealed class DemoAppSource : IAppSource
{
    public string[] SignInScopes => ["https://globaldisco.crm.dynamics.com/user_impersonation"];

    private static readonly (string Id, string Name, string Region)[] Envs =
    [
        ("d1", "Contoso · North America", "NA"), ("d2", "Contoso · Europe", "EMEA"),
        ("d3", "Contoso · Asia Pacific", "APJ"), ("d4", "Finance Shared Services", "NA"),
        ("d5", "HR & People", "NA"), ("d6", "Innovation Sandbox", "NA"), ("d7", "Legal (restricted)", "NA"),
    ];

    private static readonly (string Env, string Name, string Desc, string Owner, int DaysAgo)[] Apps =
    [
        ("d1", "Field Inspections", "Capture site inspections with photos and signatures, even offline.", "Priya Natarajan", 2),
        ("d1", "Fleet Maintenance", "Track vehicle service schedules, defects and work orders.", "Marcus Lee", 9),
        ("d1", "Safety Observations", "Report hazards and near misses in under a minute.", "Priya Natarajan", 21),
        ("d1", "Shift Handover", "Structured handover notes between plant shifts.", "Dana Ortiz", 1),
        ("d2", "Field Inspections", "EU edition with GDPR-compliant photo retention.", "Lukas Becker", 5),
        ("d2", "Visitor Badges", "Pre-register visitors and print badges at reception.", "Sophie Martin", 33),
        ("d2", "Quality Audits", "ISO 9001 audit checklists with findings and actions.", "Lukas Becker", 12),
        ("d3", "Inventory Counts", "Cycle counts with barcode scanning and variance review.", "Kenji Sato", 4),
        ("d3", "Vendor Onboarding", "Collect supplier documents and route them for approval.", "Mei Lin", 60),
        ("d4", "Expense Tracker", "Submit receipts, track approvals and reimbursements.", "Alex Rivera", 3),
        ("d4", "Capex Requests", "Capital expenditure requests with multi-level approval.", "Grace Kim", 15),
        ("d5", "Training Tracker", "Assign courses and see team certification status.", "Omar Haddad", 7),
        ("d5", "Time Off Planner", "Request leave and see the team calendar.", "Omar Haddad", 40),
        ("d6", "Copilot Prompt Gallery", "Share and rate prompts that work for our teams.", "Alex Rivera", 0),
    ];

    public async Task<List<AppEnvironment>> ListEnvironmentsAsync(CancellationToken ct)
    {
        await Task.Delay(600, ct);
        return Envs.Select(e => new AppEnvironment
        {
            Id = $"00000000-0000-0000-0000-0000000000{e.Id[1..].PadLeft(2, '0')}",
            Name = e.Name,
            Region = e.Region,
            Url = $"https://contoso-{e.Id}.crm.dynamics.com",
        }).ToList();
    }

    public async Task<EnvAppsResult> ListAppsAsync(AppEnvironment env, CancellationToken ct)
    {
        var key = "d" + int.Parse(env.Id[^2..]);
        await Task.Delay(new Random(key.GetHashCode()).Next(350, 1800), ct);
        if (key == "d7") return new([], "You don't have permission to list apps in this environment.", NoAccess: true);

        var list = Apps.Where(a => a.Env == key).Select((a, i) => new PublishedApp
        {
            Id = $"{key}-app-{i}",
            DisplayName = a.Name,
            Description = a.Desc,
            AppType = "CodeApp",
            EnvironmentId = env.Id,
            EnvironmentName = env.Name,
            EnvironmentColor = env.Color,
            Owner = a.Owner,
            LastModified = DateTimeOffset.Now.AddDays(-a.DaysAgo).AddHours(-i),
            PlayUrl = $"{WebViewHost.UiOrigin}/demo/codeapp.html?name={Uri.EscapeDataString(a.Name)}" +
                      $"&env={Uri.EscapeDataString(env.Name)}&color={Uri.EscapeDataString(env.Color)}",
        }).ToList();
        return new(list, null);
    }
}
