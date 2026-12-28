using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;
using Bunit;
using Duende.IdentityModel.OidcClient.Browser;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Sales.Tablet.Core;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet.UnitTests;

/// <summary>A tablet with real files and screens. Only its key store, its browser and the servers are simulated.</summary>
internal sealed class TestTablet : HttpMessageHandler, ITabletSecrets, IBrowser
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _folder = Directory.CreateTempSubdirectory("tablet").FullName;
    private readonly Dictionary<string, string> _secrets = [];

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 28, 8, 0, 0, TimeSpan.Zero));
    public bool IsOnline { get; set; } = true;

    /// <summary>Who signs in next, or null when they close the page.</summary>
    public string? Rep { get; set; } = "colm";

    /// <summary>What the API answers a download with instead of the rep's day.</summary>
    public HttpStatusCode ApiStatus { get; set; } = HttpStatusCode.OK;

    /// <summary>Whether the identity server still accepts refresh tokens.</summary>
    public bool CanRenew { get; set; } = true;

    public Func<string, RepSnapshot> Day { get; set; }

    /// <summary>The access tokens that the API was asked with.</summary>
    public List<string> TokensUsed { get; } = [];

    /// <summary>The refresh tokens that the identity server was asked with.</summary>
    public List<string> Renewals { get; } = [];

    public string? SignInAddress { get; private set; }

    public TestTablet() => Day = rep => Days.Of(rep, Clock.GetUtcNow());

    /// <summary>Starts the app afresh, as after closing it, with what is on the tablet.</summary>
    public BunitContext Start()
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<TimeProvider>(Clock);
        context.Services.AddSingleton<ITabletSecrets>(this);
        context.Services.AddSingleton<IBrowser>(this);
        context.Services.AddTablet(
            new TabletSettings(new Uri("https://identity.test/"), new Uri("https://api.test/"), _folder), this);
        return context;
    }

    public void DamageSnapshots()
    {
        foreach (string file in Directory.GetFiles(_folder, "*", SearchOption.AllDirectories))
            File.WriteAllText(file, "{");
    }

    public Task<string?> ReadAsync(string key) => Task.FromResult(_secrets.GetValueOrDefault(key));

    public Task WriteAsync(string key, string value)
    {
        _secrets[key] = value;
        return Task.CompletedTask;
    }

    public Task<BrowserResult> InvokeAsync(BrowserOptions options, CancellationToken cancellationToken = default)
    {
        SignInAddress = options.StartUrl;
        string? state = HttpUtility.ParseQueryString(new Uri(options.StartUrl).Query)["state"];
        return Task.FromResult(Rep is null
            ? new BrowserResult { ResultType = BrowserResultType.UserCancel, Error = "UserCancel" }
            : new BrowserResult { Response = $"{options.EndUrl}?code=code&state={state}" });
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!IsOnline)
            throw new HttpRequestException("No connection.");

        switch (request.RequestUri!.AbsoluteUri)
        {
            case "https://identity.test/.well-known/openid-configuration":
                return Answer(new
                {
                    issuer = "https://identity.test",
                    authorization_endpoint = "https://identity.test/connect/authorize",
                    token_endpoint = "https://identity.test/connect/token",
                    userinfo_endpoint = "https://identity.test/connect/userinfo",
                    jwks_uri = "https://identity.test/jwks"
                });
            case "https://identity.test/jwks":
                return Answer(new { keys = Array.Empty<object>() });
            case "https://identity.test/connect/token":
                var form = HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(cancellationToken));
                if (form["refresh_token"] is { } used)
                {
                    Renewals.Add(used);
                    if (!CanRenew)
                        return Answer(new { error = "invalid_grant" }, HttpStatusCode.BadRequest);
                }

                return Answer(new
                {
                    access_token = $"access-{Rep}-{Renewals.Count}",
                    refresh_token = $"refresh-{Rep}-{Renewals.Count}",
                    id_token = IdentityToken(),
                    token_type = "Bearer",
                    expires_in = 3600
                });
            case "https://identity.test/connect/userinfo":
                return Answer(new { sub = Rep, name = $"{Rep} the rep" });
            case "https://api.test/api/v1/staff/rep/snapshots":
                TokensUsed.Add(request.Headers.Authorization!.Parameter!);
                return ApiStatus == HttpStatusCode.OK
                    ? Answer(Day(request.Headers.Authorization.Parameter!.Split('-')[1]))
                    : new HttpResponseMessage(ApiStatus);
            default:
                return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private string IdentityToken()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string payload = JsonSerializer.Serialize(new
        {
            iss = "https://identity.test", aud = TabletSettings.ClientId, sub = Rep, name = $"{Rep} the rep",
            iat = now.ToUnixTimeSeconds(), nbf = now.ToUnixTimeSeconds(), exp = now.AddMinutes(5).ToUnixTimeSeconds()
        });
        return $"{Encode("""{"alg":"none"}""")}.{Encode(payload)}.";
    }

    private static string Encode(string text) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static HttpResponseMessage Answer<T>(T body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json")
        };

    protected override void Dispose(bool disposing)
    {
        if (disposing && Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
        base.Dispose(disposing);
    }
}

internal static class Days
{
    private static readonly TownDto Rathdrum = new(1, "Rathdrum", "Wicklow", "East");
    private static readonly TownDto Arklow = new(2, "Arklow", "Wicklow", "East");

    /// <summary>A day with one scheduled visit, one that is overdue, and three locations.</summary>
    public static RepSnapshot Of(string rep, DateTimeOffset at)
    {
        DateOnly today = DateOnly.FromDateTime(at.DateTime);
        var due = new VisitDueDto(today.AddDays(-20), today.AddDays(5), "Open", false);
        var overdue = new VisitDueDto(today.AddDays(-40), today.AddDays(-3), "Open", true);
        return new RepSnapshot(
            Guid.NewGuid(),
            at,
            rep,
            $"{rep} the rep",
            new RepDayDto(
                today,
                [new TodaysVisitDto(1, "Murphy's Pharmacy", "Murphy Group", Rathdrum, due, null, false, null, null, null, [])],
                []),
            [new UpcomingVisitDto(2, "Harbour Chemist", "Byrne Ltd", "Arklow", overdue, null)],
            [],
            [],
            [
                Location(2, "Harbour Chemist", "Byrne Ltd", Arklow, overdue),
                Location(1, "Murphy's Pharmacy", "Murphy Group", Rathdrum, due),
                Location(3, "Old Mill Stores", "Murphy Group", Arklow) with
                {
                    MainContact = new RepMainContactDto("Mary Walsh", false)
                }
            ]);
    }

    public static SnapshotLocation Location(
        int id, string name, string customer, TownDto town, params VisitDueDto[] visitsDue) =>
        new(new RepLocationMatchDto(id, name, customer, town.Name, false, false, null, false), town, null, visitsDue);

    public static RepSnapshot WithLocations(this RepSnapshot day, int count) => day with
    {
        Locations = [.. Enumerable.Range(1, count).Select(i => Location(i, $"Shop {i:D4}", "Shops Ltd", Rathdrum))]
    };
}
