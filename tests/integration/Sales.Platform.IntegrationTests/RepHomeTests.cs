using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using Sales.Web.Pages.Staff.Rep;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class RepHomeTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Page = "/rep/home";
    private const string Endpoint = "/api/v1/staff/rep/home";

    [GeneratedRegex(@"<[^>]+>|\s+")]
    private static partial Regex TagsAndSpace();

    [Fact]
    public async Task Should_ShowOnlyTheSignedInRepsDay_When_BothRepsRecordedSomething()
    {
        StaffSite.Account colm = site.CreateAccount(["Field Salesperson"]);
        StaffSite.Account aoife = site.CreateAccount(["Field Salesperson"]);
        (int visitOrder, int phoneOrder) = await RecordDayAsync(colm.Subject);

        using HttpClient browser = site.Browser(colm);
        string html = Text(await browser.GetStringAsync(Page));
        Assert.Contains(
            $"Murphy's Rathdrum Murphy Group, Rathdrum In-person Call View Call Order {visitOrder}: Pending", html);
        Assert.Contains($"Murphy's Rathdrum Murphy Group, Rathdrum Order {phoneOrder}: Draft", html);
        Assert.DoesNotContain("You have no Calls or Orders today", html);

        using HttpClient other = site.Browser(aoife);
        string empty = Text(await other.GetStringAsync(Page));
        Assert.Contains("You have no Calls or Orders today.", empty);
        Assert.DoesNotContain("Murphy", empty);
    }

    [Fact]
    public async Task Should_ShowTheVisitsAsDone_When_TheRepMadeThemToday()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        DateOnly today = new BusinessCalendar(TimeProvider.System).Today;
        await AddVisitAsync(location, today.AddDays(-3), today.AddDays(5), null);
        using HttpClient browser = site.Browser(rep);
        string upcoming = Text(await browser.GetStringAsync(Page));
        Assert.Contains("You have no visits scheduled for today.", upcoming);
        Assert.Contains("Due within 14 days (1)", upcoming);
        Assert.Contains($"By {Short(today.AddDays(5))} · No day yet", upcoming);

        await AddVisitAsync(location, today.AddDays(-20), today.AddDays(-4), today);
        string planned = Text(await browser.GetStringAsync(Page));
        Assert.Contains($"Visit due: Overdue since {Short(today.AddDays(-4))}", planned);
        Assert.Contains("No other visits are overdue or due within 14 days.", planned);
        Assert.DoesNotContain("Done", planned);

        string callPage = $"/rep/locations/{location}/calls/new";
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, callPage, await ReadAsync(browser, callPage), ("SubmissionId", $"{Guid.NewGuid()}"),
            ("Channel", "InPerson"), ("PitchNotes", "Pitched"), ("confirmed", "true")));

        string made = Text(await browser.GetStringAsync(Page));
        Assert.Matches(@"Done at \d\d:\d\d In-person Call View Call Other Calls and Orders You have no other", made);
        Assert.DoesNotContain("Visit due:", made);
    }

    [Fact]
    public async Task Should_KeepTheRestBehindALink_When_ManyVisitsAreOverdue()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        DateOnly today = new BusinessCalendar(TimeProvider.System).Today;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            Location first = (await db.Locations.FindAsync([location], TestContext.Current.CancellationToken))!;
            Location[] more =
            [
                .. Enumerable.Range(1, HomeModel.FirstVisits + 1).Select(i => new Location
                {
                    CustomerId = first.CustomerId, TownId = first.TownId, Name = $"Shop {i:D2}",
                    NormalizedName = $"SHOP {i:D2}"
                })
            ];
            db.Locations.AddRange(more);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            foreach (Location shop in more)
            {
                db.TerritoryAssignments.Add(new TerritoryAssignment
                {
                    LocationId = shop.Id, RepId = rep.Subject, AssignedAtUtc = DateTimeOffset.UtcNow,
                    AssignedById = "manager"
                });
                db.VisitDues.Add(new VisitDue
                {
                    LocationId = shop.Id, StartsOn = today.AddDays(-9), EndsOn = today.AddDays(-2),
                    State = VisitDueState.Open
                });
            }

            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        using HttpClient browser = site.Browser(rep);
        string home = Text(await browser.GetStringAsync(Page));

        Assert.Contains($"Overdue ({HomeModel.FirstVisits + 1})", home);
        Assert.Matches("Shop 10 .*Show 1 more Shop 11 ", home);
    }

    [Fact]
    public async Task Should_KeepTheVisitSequence_When_TheRepMovesAVisit()
    {
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        DateOnly today = new BusinessCalendar(TimeProvider.System).Today;
        int second;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            Location first = (await db.Locations.FindAsync([shop], TestContext.Current.CancellationToken))!;
            second = (await new CustomerStore(db).AddLocationAsync(first.CustomerId, "Zoe's", first.TownId)).Location!.Id;
        }

        await site.AssignAsync(second, rep.Subject);
        await AddVisitAsync(shop, today.AddDays(-3), today.AddDays(5), today);
        using HttpClient browser = site.Browser(rep);
        Assert.DoesNotContain("Move up", await browser.GetStringAsync(Page));
        await AddVisitAsync(second, today.AddDays(-3), today.AddDays(5), today);
        string page = await ReadAsync(browser, Page);
        Assert.Matches("1\\. <a .*2\\. <a [^>]*>Zoe's</a>", page.ReplaceLineEndings(" "));

        page = await MoveAsync(second, $"{shop}", $"{today:yyyy-MM-dd}", $"visit-{second}-down", "&isUp=true");
        Assert.Contains("Zoe's is now visit 1 of 2.", page);
        Assert.Matches("1\\. <a [^>]*>Zoe's</a>.*2\\. <a ", page.ReplaceLineEndings(" "));
        page = await MoveAsync(second, "", $"{today:yyyy-MM-dd}", $"visit-{second}-up", "&isUp=false");
        Assert.Contains("Zoe's is now visit 2 of 2.", page);
        page = await MoveAsync(second, $"{shop}", $"{today:yyyy-MM-dd}", $"visit-{second}");

        // The page was opened yesterday.
        page = await MoveAsync(second, $"{shop}", $"{today.AddDays(-1):yyyy-MM-dd}", "today");
        Assert.Contains("nothing was moved", page);
        Assert.DoesNotContain("is now visit", page);
        await AssertStatusAsync(HttpStatusCode.BadRequest, PostAsync(
            browser, $"{Page}?handler=Sequence", page, ("locationId", $"{second}")));

        async Task<string> MoveAsync(int location, string before, string day, string place, string button = "")
        {
            using HttpResponseMessage response = await PostAsync(browser, $"{Page}?handler=Sequence{button}", page,
                ("locationId", $"{location}"), ("beforeId", before), ("day", day));
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal($"{Page}#{place}", response.Headers.Location!.ToString());
            return await ReadAsync(browser, Page);
        }
    }

    [Fact]
    public async Task Should_RefuseTheDay_When_TheCallerIsNotARep()
    {
        using HttpClient anonymous = site.Api();
        await AssertStatusAsync(HttpStatusCode.Unauthorized, anonymous.GetAsync(Endpoint));

        using HttpClient manager = site.Api(site.CreateAccount(["Sales Manager", "Head Office User"]));
        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.GetAsync(Endpoint));
        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.PutAsJsonAsync($"{Endpoint}/visits/1/sequence", new { }));

        StaffSite.Account former = site.CreateAccount(["Field Salesperson"]);
        using HttpClient browser = site.Browser(former);
        await AssertStatusAsync(HttpStatusCode.OK, browser.GetAsync(Page));
        former.Roles = [];
        await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(Page));
    }

    private static string Short(DateOnly day) => day.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture);

    private static string Text(string html) =>
        TagsAndSpace().Replace(WebUtility.HtmlDecode(TagsAndSpace().Replace(html, " ")), " ");

    private async Task AddVisitAsync(int location, DateOnly startsOn, DateOnly endsOn, DateOnly? scheduledOn)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        db.VisitDues.Add(new VisitDue
        {
            LocationId = location, StartsOn = startsOn, EndsOn = endsOn, State = VisitDueState.Open,
            ScheduledOn = scheduledOn
        });
        await db.SaveChangesAsync();
    }

    // Nothing in the site records these yet, so they are saved directly.
    private async Task<(int VisitOrder, int PhoneOrder)> RecordDayAsync(string repId)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int location = (await customers.AddLocationAsync(customer, "Murphy's Rathdrum", town)).Location!.Id;
        await new RepStore(db).SaveAsync(new StaffMember(repId, "Colm", null));

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var visit = new Call
        {
            SubmissionId = Guid.NewGuid(),
            LocationId = location, RepId = repId, Channel = CallChannel.InPerson, CapturedAtUtc = now
        };
        LocationOrder visitOrder = Order(LocationOrderState.Pending, visit);
        LocationOrder phoneOrder = Order(LocationOrderState.Draft, null);
        db.AddRange(visit, visitOrder, phoneOrder);
        await db.SaveChangesAsync();
        return (visitOrder.Id, phoneOrder.Id);

        LocationOrder Order(LocationOrderState state, Call? call) => new()
        {
            LocationId = location, RepId = repId, Call = call, State = state, CapturedAtUtc = now
        };
    }
}
