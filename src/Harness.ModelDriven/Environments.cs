using System.Net;
using System.Text.Json;
using Harness.Shell;
using Harness.Shell.Identity;
using Microsoft.Identity.Client;

namespace Harness.ModelDriven;

public enum EnvStatus { Unknown, Checking, Ready, AppMissing, NoAccess, SignInRequired, Error }

/// <summary>A Dataverse environment as returned by the Global Discovery Service, plus harness state.</summary>
public sealed class EnvironmentInfo
{
    // From GDS (Instance entity)
    public string Id { get; set; } = "";                 // OrganizationId
    public string? EnvironmentId { get; set; }
    public string UniqueName { get; set; } = "";
    public string? UrlName { get; set; }
    public string FriendlyName { get; set; } = "";
    public string Url { get; set; } = "";                // https://org.crm.dynamics.com
    public string? ApiUrl { get; set; }
    public string? Region { get; set; }
    public string? Version { get; set; }
    public string? Purpose { get; set; }
    public int OrganizationType { get; set; }
    public bool IsUserSysAdmin { get; set; }
    public int State { get; set; }

    // Presentation (from appsettings "environments")
    public string? Label { get; set; }
    public string Color { get; set; } = "#6366F1";
    public string Group { get; set; } = "";

    // App check
    public EnvStatus Status { get; set; } = EnvStatus.Unknown;
    public bool Checking { get; set; }
    public string? StatusDetail { get; set; }
    public Guid? AppModuleId { get; set; }
    public string? AppName { get; set; }
    public DateTimeOffset? CheckedAt { get; set; }

    public string Host => Uri.TryCreate(Url, UriKind.Absolute, out var u) ? u.Host : Url;
    public bool CanOpen => Status is EnvStatus.Ready or EnvStatus.Unknown or EnvStatus.Error or EnvStatus.SignInRequired;
}

public sealed record EnvCheck(EnvStatus Status, string? Detail, Guid? AppModuleId = null, string? AppName = null);

public interface IEnvironmentSource
{
    /// <summary>Scopes requested by the "Sign in with Microsoft" button.</summary>
    string[] SignInScopes { get; }
    Task<List<EnvironmentInfo>> ListAsync(CancellationToken ct);
    Task<EnvCheck> CheckAsync(EnvironmentInfo env, CancellationToken ct);
    string BuildAppUrl(EnvironmentInfo env);
}

/// <summary>Global Discovery Service + Dataverse Web API, called as the signed-in user.</summary>
public sealed class GdsEnvironmentSource : IEnvironmentSource
{
    private readonly HarnessOptions _options;
    private readonly AuthService _auth;

    public GdsEnvironmentSource(HarnessOptions options, AuthService auth)
    {
        _options = options;
        _auth = auth;
    }

    public string[] SignInScopes => GlobalDiscovery.Scopes(_auth.Cloud);

    public async Task<List<EnvironmentInfo>> ListAsync(CancellationToken ct) =>
        (await GlobalDiscovery.ListAsync(_auth, ct)).Select(i => new EnvironmentInfo
        {
            Id = i.Id,
            EnvironmentId = i.EnvironmentId,
            UniqueName = i.UniqueName,
            UrlName = i.UrlName,
            FriendlyName = i.FriendlyName,
            Url = i.Url,
            Region = i.Region,
            Version = i.Version,
            OrganizationType = i.OrganizationType,
            IsUserSysAdmin = i.IsUserSysAdmin,
            State = i.State,
        }).ToList();

    public async Task<EnvCheck> CheckAsync(EnvironmentInfo env, CancellationToken ct)
    {
        string token;
        try { token = await _auth.GetTokenAsync(Scopes.Dataverse(env.Url), ct); }
        catch (MsalUiRequiredException ex) { return new(EnvStatus.SignInRequired, ex.Message); }

        var app = _options.App;
        string filter = app.AppId is Guid id
            ? $"appmoduleid eq {id}"
            : $"uniquename eq '{(app.UniqueName ?? "").Replace("'", "''")}'";
        var url = $"{env.Url}/api/data/v9.2/appmodules?$select=appmoduleid,name,uniquename&$filter={Uri.EscapeDataString(filter)}";

        var (status, body) = await PowerPlatformHttp.GetAsync(url, token, ct, odata: true);
        if (status is (int)HttpStatusCode.Unauthorized or (int)HttpStatusCode.Forbidden)
            return new(EnvStatus.NoAccess, PowerPlatformHttp.ErrorMessage(body));
        if (status is < 200 or > 299)
            return new(EnvStatus.Error, $"{status}: {PowerPlatformHttp.ErrorMessage(body)}");

        using var doc = JsonDocument.Parse(body);
        var first = doc.RootElement.GetProperty("value").EnumerateArray().FirstOrDefault();
        if (first.ValueKind != JsonValueKind.Object)
            return new(EnvStatus.AppMissing, $"'{app.UniqueName ?? app.AppId?.ToString()}' is not installed in this environment.");

        Guid? moduleId = Guid.TryParse(first.Str("appmoduleid"), out var g) ? g : null;
        return new(EnvStatus.Ready, null, moduleId, first.Str("name"));
    }

    public string BuildAppUrl(EnvironmentInfo env)
    {
        var app = _options.App;
        if (app.AppId is Guid id) return $"{env.Url}/main.aspx?appid={id}";
        if (!string.IsNullOrWhiteSpace(app.UniqueName)) return $"{env.Url}/main.aspx?appname={Uri.EscapeDataString(app.UniqueName)}";
        if (env.AppModuleId is Guid found) return $"{env.Url}/main.aspx?appid={found}";
        return $"{env.Url}/main.aspx";
    }
}

/// <summary>Offline demo: 24 synthetic environments and a mock app page.</summary>
public sealed class DemoEnvironmentSource : IEnvironmentSource
{
    private readonly HarnessOptions _options;
    public DemoEnvironmentSource(HarnessOptions options) => _options = options;

    public string[] SignInScopes => ["https://globaldisco.crm.dynamics.com/user_impersonation"];

    private static readonly (string Name, string Url, string Region)[] Seeds =
    [
        ("US East", "contoso-use", "NA"), ("US West", "contoso-usw", "NA"),
        ("US Central", "contoso-usc", "NA"), ("Canada", "contoso-ca", "CAN"),
        ("Mexico", "contoso-mx", "SAM"), ("Brazil", "contoso-br", "SAM"),
        ("UK", "contoso-uk", "GBR"), ("Ireland", "contoso-ie", "EMEA"),
        ("Germany", "contoso-de", "GER"), ("France", "contoso-fr", "FRA"),
        ("Nordics", "contoso-nordics", "NOR"), ("Switzerland", "contoso-ch", "CHE"),
        ("Spain & Portugal", "contoso-iberia", "EMEA"), ("Italy", "contoso-it", "EMEA"),
        ("Middle East", "contoso-me", "UAE"), ("South Africa", "contoso-za", "ZAF"),
        ("India", "contoso-in", "IND"), ("Japan", "contoso-jp", "JPN"),
        ("Korea", "contoso-kr", "KOR"), ("Singapore", "contoso-sg", "APJ"),
        ("Australia", "contoso-au", "OCE"), ("New Zealand", "contoso-nz", "OCE"),
        ("Finance Shared Services", "contoso-fss", "NA"), ("Global HQ", "contoso-hq", "NA"),
    ];

    public async Task<List<EnvironmentInfo>> ListAsync(CancellationToken ct)
    {
        await Task.Delay(700, ct);
        var rnd = new Random(42);
        return Seeds.Select((s, i) => new EnvironmentInfo
        {
            Id = new Guid(i + 1, 0, 0, new byte[8]).ToString(),
            EnvironmentId = $"Default-{i:00}-demo",
            UniqueName = $"unq{s.Url.Replace("-", "")}",
            UrlName = s.Url,
            FriendlyName = $"ProCntrl SL · {s.Name}",
            Url = $"https://{s.Url}.crm.dynamics.com",
            Region = s.Region,
            Version = $"9.2.26{rnd.Next(10, 99)}.{rnd.Next(100, 999)}",
            OrganizationType = 0,
            IsUserSysAdmin = i % 7 == 0,
        }).ToList();
    }

    public async Task<EnvCheck> CheckAsync(EnvironmentInfo env, CancellationToken ct)
    {
        var rnd = new Random(env.Id.GetHashCode());
        await Task.Delay(rnd.Next(300, 2200), ct);
        return env.UrlName switch
        {
            "contoso-kr" or "contoso-nz" => new(EnvStatus.AppMissing, $"'{_options.App.UniqueName}' is not installed in this environment."),
            "contoso-fss" => new(EnvStatus.NoAccess, "The user is not a member of the organization."),
            _ => new(EnvStatus.Ready, null, Guid.NewGuid(), _options.App.DisplayName),
        };
    }

    public string BuildAppUrl(EnvironmentInfo env) =>
        $"{Harness.Shell.WebViewHost.UiOrigin}/demo/mda.html?env={Uri.EscapeDataString(env.FriendlyName)}" +
        $"&host={Uri.EscapeDataString(env.Host)}&color={Uri.EscapeDataString(env.Color)}&app={Uri.EscapeDataString(_options.App.DisplayName)}";
}
