using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;
using AngleSharp.Dom;
using Bunit;
using Duende.IdentityModel.OidcClient.Browser;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Sales.Tablet.Core;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Prices;
using Sales.Tablet.Core.Prospecting;
using App = Sales.Tablet.Core.App;

namespace Sales.Tablet.UnitTests;

/// <summary>A tablet with real files and screens. Only its key store, its browser and the servers are simulated.</summary>
internal sealed class TestTablet : HttpMessageHandler, ITabletSecrets, ITabletDevice, IBrowser
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _folder = Directory.CreateTempSubdirectory("tablet").FullName;
    private readonly Dictionary<string, string> _secrets = [];

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 28, 8, 0, 0, TimeSpan.Zero));

    public bool IsOnline
    {
        get;
        set
        {
            field = value;
            ConnectionChanged?.Invoke();
        }
    } = true;

    public bool HasConnection => IsOnline;
    public event Action? ConnectionChanged;

    /// <summary>The pages that the app opened in the browser.</summary>
    public List<string> Opened { get; } = [];

    /// <summary>What the API answers a Call with, given how many it was sent so far. Null when it saves it.</summary>
    public Func<int, HttpStatusCode?> CallStatus { get; set; } = _ => null;

    /// <summary>Runs when the API has saved a Call and is about to say so.</summary>
    public Action AfterCall { get; set; } = () => { };

    /// <summary>What the API says had changed since a Call was recorded.</summary>
    public string[] Changes { get; set; } = [];

    /// <summary>Every request with a Call, whatever the answer was.</summary>
    public List<(string Path, JsonElement Call)> CallsSent { get; } = [];

    /// <summary>
    ///     The Location that the API says a Prospect has after a Call or an Order there, or null when Head Office closed it.
    /// </summary>
    public int? ProspectLocation { get; set; }

    /// <summary>The Calls that the API has, each once, by submission id.</summary>
    public Dictionary<Guid, int> CallsSaved { get; } = [];

    /// <summary>What the API answers an Order with, given how many it was sent so far. Null when it saves it.</summary>
    public Func<int, HttpStatusCode?> OrderStatus { get; set; } = _ => null;

    /// <summary>Runs when the API has saved an Order and is about to say so.</summary>
    public Action AfterOrder { get; set; } = () => { };

    /// <summary>The products that the API says the cut-off will take off.</summary>
    public Guid[] OffSale { get; set; } = [];

    /// <summary>Every request with an Order, whatever the answer was.</summary>
    public List<(string Path, JsonElement Order)> OrdersSent { get; } = [];

    /// <summary>The Orders that the API has, each once, by submission id.</summary>
    public Dictionary<Guid, int> OrdersSaved { get; } = [];

    /// <summary>What the API answers each kind of prospecting work or position with, by what its address ends with.</summary>
    public Dictionary<string, HttpStatusCode> Refusals { get; } = [];

    /// <summary>Why the API says that a visit that was moved stays as the office has it.</summary>
    public string[] Conflicts { get; set; } = [];

    /// <summary>Every request with a Lead, a Prospect, a position or a moved visit, whatever the answer was.</summary>
    public List<(string Path, JsonElement Work)> OthersSent { get; } = [];

    /// <summary>
    ///     Runs before the API looks at anything that the rep recorded. It can take a while or fail, and it can return what
    ///     the API answers instead of saving it.
    /// </summary>
    public Func<HttpRequestMessage, Task<HttpStatusCode?>>? Uploading { get; set; }

    /// <summary>The products that the API says more is ordered of than there is.</summary>
    public Guid[] Oversold { get; set; } = [];

    /// <summary>The customers' requests for online ordering that the API has.</summary>
    public List<CustomerRequest> Requests { get; } = [];

    /// <summary>How often the app asked for those.</summary>
    public int RequestReads { get; private set; }

    /// <summary>Where the tablet is, or why it can't tell.</summary>
    public PositionResult Position { get; set; } = new(PositionStatus.NotFound);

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

    /// <summary>The refresh tokens that the app told the identity server to end.</summary>
    public List<string> Revoked { get; } = [];

    public string? SignInAddress { get; private set; }

    public TestTablet() => Day = rep => Days.Of(rep, Clock.GetUtcNow());

    /// <summary>Starts the app afresh, as after closing it, with what is on the tablet.</summary>
    public BunitContext Start()
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<TimeProvider>(Clock);
        context.Services.AddSingleton<ITabletSecrets>(this);
        context.Services.AddSingleton<ITabletDevice>(this);
        context.Services.AddSingleton<IBrowser>(this);
        context.Services.AddTablet(
            new TabletSettings(
                new Uri("https://identity.test/"), new Uri("https://api.test/"), new Uri("https://website.test/"), _folder),
            this);
        return context;
    }

    /// <param name="folder">Where the app keeps them: snapshots, or a kind of work such as calls.</param>
    public void Damage(string folder)
    {
        foreach (string file in Files(folder))
            File.WriteAllText(file, "{");
    }

    /// <summary>Lets the app save nothing more of a kind, as when the tablet is full.</summary>
    public void FillUp(string folder)
    {
        string path = Path.Combine(_folder, folder);
        Directory.Delete(path, recursive: true);
        File.WriteAllText(path, "");
    }

    public string[] Files(string folder) =>
        Directory.GetFiles(Path.Combine(_folder, folder), "*", SearchOption.AllDirectories);

    public Task OpenAsync(Uri address)
    {
        Opened.Add(address.AbsoluteUri);
        return Task.CompletedTask;
    }

    public Task<PositionResult> ReadPositionAsync() => Task.FromResult(Position);

    public Task<string?> ReadAsync(string key) => Task.FromResult(_secrets.GetValueOrDefault(key));

    public Task WriteAsync(string key, string value)
    {
        _secrets[key] = value;
        return Task.CompletedTask;
    }

    public void Delete(string key) => _secrets.Remove(key);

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
            throw new HttpRequestException(HttpRequestError.ConnectionError, "No connection.");

        if (Uploading is { } uploading && request.Method == HttpMethod.Post &&
            request.RequestUri!.AbsolutePath is var path && path.StartsWith("/api/v1/staff/rep/", StringComparison.Ordinal) &&
            !path.EndsWith("/snapshots", StringComparison.Ordinal) && await uploading(request) is { } instead)
            return new HttpResponseMessage(instead);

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
            case "https://identity.test/connect/revocation":
                Revoked.Add(HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(cancellationToken))["token"]!);
                return new HttpResponseMessage(HttpStatusCode.OK);
            case "https://identity.test/connect/userinfo":
                return Answer(new { sub = Rep, name = $"{Rep} the rep" });
            case "https://api.test/api/v1/staff/rep/snapshots":
                TokensUsed.Add(request.Headers.Authorization!.Parameter!);
                return ApiStatus == HttpStatusCode.OK
                    ? Answer(Day(request.Headers.Authorization.Parameter!.Split('-')[1]))
                    : new HttpResponseMessage(ApiStatus);
            case "https://api.test/api/v1/staff/rep/online-ordering":
                RequestReads++;
                return Answer(Requests);
            case { } address when address.EndsWith("/captured-invitations", StringComparison.Ordinal):
                HttpResponseMessage answer = await SaveOtherAsync(request, "captured-invitations", cancellationToken);
                if (answer.IsSuccessStatusCode)
                    Requests.RemoveAll(asked => address.Contains($"/{asked.ContactId}/", StringComparison.Ordinal));
                return answer;
            case { } address when address.EndsWith("/captured-orders", StringComparison.Ordinal):
                return await SaveOrderAsync(request, cancellationToken);
            case { } address when Path.GetFileName(address) is "leads" or "lead-updates" or "prospects" or "prospect-updates" or "positions" or "visit-moves" or "sequence"
                or "captured-told" or "captured-closures" or "captured-durations" or "captured-decisions"
                or "captured-branch-orders" or "captured-account-requests" or "captured-reverts":
                return await SaveOtherAsync(request, Path.GetFileName(address), cancellationToken);
            case { } address when address.EndsWith("/calls", StringComparison.Ordinal):
                return await SaveCallAsync(request, cancellationToken);
            default:
                return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private async Task<HttpResponseMessage> SaveCallAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        JsonElement call = JsonElement.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
        CallsSent.Add((request.RequestUri!.AbsolutePath, call));
        if (CallStatus(CallsSent.Count) is { } status)
            return new HttpResponseMessage(status);

        Guid submission = call.GetProperty("submissionId").GetGuid();
        CallsSaved.TryAdd(submission, 700 + CallsSaved.Count);
        AfterCall();
        return Answer(new { id = CallsSaved[submission], channel = "Phone", changes = Changes, locationId = LocationOf(request) });
    }

    private async Task<HttpResponseMessage> SaveOrderAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        JsonElement order = JsonElement.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
        OrdersSent.Add((request.RequestUri!.AbsolutePath, order));
        if (OrderStatus(OrdersSent.Count) is { } status)
            return new HttpResponseMessage(status);

        Guid submission = order.GetProperty("submissionId").GetGuid();
        OrdersSaved.TryAdd(submission, 900 + OrdersSaved.Count);
        AfterOrder();
        return Answer(new
        {
            id = OrdersSaved[submission],
            cutOffAt = new DateTimeOffset(2026, 12, 28, 17, 0, 0, TimeSpan.Zero),
            changes = Changes,
            offSaleIds = OffSale,
            oversoldIds = Oversold,
            locationId = LocationOf(request)
        });
    }

    private int? LocationOf(HttpRequestMessage request) =>
        request.RequestUri!.AbsolutePath.Contains("/prospects/", StringComparison.Ordinal) ? ProspectLocation : null;

    private async Task<HttpResponseMessage> SaveOtherAsync(
        HttpRequestMessage request, string kind, CancellationToken cancellationToken)
    {
        OthersSent.Add((
            request.RequestUri!.AbsolutePath,
            JsonElement.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))));
        return Refusals.TryGetValue(kind, out HttpStatusCode status)
            ? new HttpResponseMessage(status)
            : Answer(new { id = 1100 + OthersSent.Count, changes = Changes, conflicts = Conflicts });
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

internal static class Names
{
    /// <summary>
    ///     A rep who speaks to the tablet says the words on a button. It only finds the button when its name has those words, and
    ///     best when the name starts with them.
    /// </summary>
    public static void AssertStartWithTheirText(IRenderedComponent<App> screen)
    {
        IReadOnlyList<IElement> named = screen.FindAll("button[aria-label], a[aria-label]");
        Assert.NotEmpty(named);
        Assert.All(named, control => Assert.StartsWith(control.TextContent.Trim(), control.GetAttribute("aria-label")));
    }
}

internal static class Days
{
    /// <summary>The Active Lead that ends with the name of one town.</summary>
    public static readonly Guid NewChemist = Guid.NewGuid();
    public static readonly Guid BayVet = Guid.NewGuid();

    private static readonly TownDto Rathdrum = new(1, "Rathdrum", "Wicklow", "East");
    private static readonly TownDto Arklow = new(2, "Arklow", "Wicklow", "East");

    public static readonly SnapshotProduct Plasters = new(Guid.NewGuid(), "PLA-1", "Plasters", "Each", 2, "Active", null,
        4m, 1m, 1m, null, false, []);
    public static readonly SnapshotProduct Cream = new(Guid.NewGuid(), "CRE-1", "Hand Cream", "Each", 3, "Active", null,
        10m, 1m, 1m, null, false, [new PriceStepDto(12m, 8m)]);
    public static readonly SnapshotProduct Gauze = new(Guid.NewGuid(), "GAU-1", "Gauze Roll", "Metre", 2, "Active", null,
        2m, 0.5m, 0.5m, null, false, []);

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
                Location(1, "Murphy's Pharmacy", "Murphy Group", Rathdrum, due) with
                {
                    LastCheckedAt = at.AddDays(-14),
                    Suggested =
                    [
                        new SuggestedProductDto(Cream.Id, Cream.Sku, Cream.Name, true, 4, "Each", false, false),
                        new SuggestedProductDto(Plasters.Id, Plasters.Sku, Plasters.Name, false, null, "Each", false, true)
                    ],
                    LowStock = 0,
                    RecentCalls =
                    [
                        new SnapshotCall(
                            55, "InPerson", at.AddDays(-14), "Aoife Byrne", false, "Wants a new display.",
                            [new StockEntryDto(Cream.Id, 4, false, "Each")], ["Rival cream at the till."])
                    ]
                },
                Location(3, "Old Mill Stores", "Murphy Group", Arklow) with
                {
                    MainContact = new RepMainContactDto("Mary Walsh", false)
                }
            ],
            [Gauze, Cream, Plasters],
            [new RepCategoryDto(1, ["Health"]), new RepCategoryDto(2, ["Health", "First Aid"]), new RepCategoryDto(3, ["Skin"])],
            [[new LowStockLevelDto(Cream.Id, 5, "Each")]],
            new SnapshotPricing(10m, 10, 3m, [], []),
            [],
            [
                new OpenLead(NewChemist, "New chemist, Main Street Arklow", "Mentioned by Murphy's", null, today.AddDays(-2), null, null),
                new OpenLead(Guid.NewGuid(), "Vet opening in spring", "Newspaper", today.AddDays(30), today.AddDays(-9), null, null),
                new OpenLead(Guid.NewGuid(), "Garden centre, Ashford", "Seen from the road", null, today.AddDays(-90), null, 9)
            ],
            [Arklow, new TownDto(3, "Ashford", "Kerry", "South"), new TownDto(4, "Ashford", "Wicklow", "East"), Rathdrum],
            new PlannerDto(
                today,
                today.AddDays(-(((int)today.DayOfWeek + 6) % 7)),
                new WorkingDayDto(450, 15),
                [
                    Stop(2, "Harbour Chemist", "Byrne Ltd", Arklow, null, Visit(62, overdue, today)),
                    Stop(1, "Murphy's Pharmacy", "Murphy Group", Rathdrum, 30, Visit(61, due, today) with { ScheduledOn = today })
                ]),
            new TimeOnly(16, 0))
        {
            Ranges = [new RepRangeDto(8, "Christmas"), new RepRangeDto(9, "Summer")],
            Prospects =
            [
                new OpenProspect(
                    BayVet, "Bay Vet", Arklow, today.AddDays(-12), new ProspectDetailsDto("1 Bay Road", null, null),
                    [
                        new ProspectRatingDto("Medium", "New owner", today.AddDays(-5)),
                        new ProspectRatingDto("High", null, today.AddDays(-12))
                    ],
                    ["Rival flea drops"], "Ask for Tom", null)
                {
                    SellingNotes = [new SavedNote("Rival flea drops", NoteLink.Category, [], ["Health", "First Aid"], null)]
                }
            ],
            LocationTypes = [new TypeChoiceDto(21, "Pharmacy", false), new TypeChoiceDto(22, "Vet", false)]
        };
    }

    /// <summary>What the planner has of a location with its usual visits.</summary>
    public static PlannedLocationDto Stop(
        int id, string name, string customer, TownDto town, int? minutes, params PlannedVisitDto[] visits) =>
        new(new LocationDto(id, name, town), customer, null, null, null, minutes, visits);

    /// <summary>A visit that needs a day.</summary>
    public static PlannedVisitDto Visit(int id, VisitDueDto due, DateOnly today) =>
        new(due.StartsOn, due.EndsOn, due.State, due.EndsOn < today, null, true) { Id = id };

    /// <summary>Changes one stop of the planner.</summary>
    public static RepSnapshot Plan(this RepSnapshot day, VisitStopDto stop, Func<PlannedLocationDto, PlannedLocationDto> change) =>
        day.Plan(planner => [.. planner.Locations.Select(row => row.Stop == stop ? change(row) : row)], day.Planner.Absences);

    /// <summary>Changes the planner. It is made anew, because it works out its towns once.</summary>
    public static RepSnapshot Plan(
        this RepSnapshot day,
        Func<PlannerDto, PlannedLocationDto[]> locations,
        AbsentDaysDto[]? absences = null,
        ScheduleConflictDto[]? conflicts = null) => day with
    {
        Planner = new PlannerDto(
            day.Planner.Today, day.Planner.WeekStartsOn, day.Planner.WorkingDay, locations(day.Planner))
        {
            Absences = absences ?? [], Conflicts = conflicts ?? []
        }
    };

    public static SnapshotLocation Location(
        int id, string name, string customer, TownDto town, params VisitDueDto[] visitsDue) =>
        new(new RepLocationMatchDto(id, name, customer, town.Name, false, false, null, false), town, null, visitsDue,
            [], [], null, [], null, [], customer == "Byrne Ltd" ? 20 : 10, [], [], [], null, new PositionDto(52.9, -6.2), null);

    /// <summary>Changes one location of a day.</summary>
    public static RepSnapshot With(this RepSnapshot day, int id, Func<SnapshotLocation, SnapshotLocation> change) =>
        day with { Locations = [.. day.Locations.Select(row => row.Match.Id == id ? change(row) : row)] };

    /// <summary>Changes one product of a day.</summary>
    public static RepSnapshot With(this RepSnapshot day, SnapshotProduct product, Func<SnapshotProduct, SnapshotProduct> change) =>
        day with { Products = [.. day.Products.Select(row => row.Id == product.Id ? change(row) : row)] };

    /// <summary>Adds a promotion for everyone, from the day before this one on.</summary>
    public static RepSnapshot With(
        this RepSnapshot day, PromotionTermsDto terms, Func<SnapshotPromotion, SnapshotPromotion>? change = null)
    {
        var added = new SnapshotPromotion(
            day.Pricing.Promotions.Length + 1, terms, day.Today.Date.AddDays(-1), null, true, [], [], [], null, []);
        return day with
        {
            Pricing = day.Pricing with { Promotions = [.. day.Pricing.Promotions, change?.Invoke(added) ?? added] }
        };
    }

    public static RepSnapshot WithLocations(this RepSnapshot day, int count) => day with
    {
        Locations = [.. Enumerable.Range(1, count).Select(i => Location(i, $"Shop {i:D4}", "Shops Ltd", Rathdrum))]
    };
}
