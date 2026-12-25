using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class PlannerTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Page = "/rep/planner";
    private const string Endpoint = "/api/v1/staff/rep/planner";

    private static readonly DateOnly Today = new BusinessCalendar(TimeProvider.System).Today;

    [Fact]
    public async Task Should_ShowTheWeekBesideTheTownsAndTheMap_When_TheRepOpensThePlanner()
    {
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        await AddVisitAsync(shop, Today.AddDays(-20), Today.AddDays(-10), null);
        await AddVisitAsync(shop, Today.AddDays(-9), Today.AddDays(9), Today);
        using HttpClient browser = site.Browser(rep);
        Assert.Contains($@"href=""{Page}""", await ReadAsync(browser, "/rep/home"));

        string list = await ReadAsync(browser, Page);
        Assert.Contains($"{Name(Today)}</time> (today)", list);
        Assert.Equal(6, Regex.Count(list, "<p>No visits</p>"));
        Assert.Contains("<h3>Rathdrum, Wicklow</h3>", list);
        Assert.Contains($"<div>Overdue since {Today.AddDays(-10).ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture)}</div>", list);
        Assert.Contains($"<div>Scheduled for {Name(Today)}</div>", list);
        Assert.DoesNotContain(@"data-location=""" + shop + @""" aria-current", Flat(list));
        Assert.Equal(2, Regex.Count(list, $@"<a [^>]*data-location=""{shop}"""));

        // The selection stays in both halves, and in the links to the other view and week.
        string selected = Flat(await ReadAsync(browser, $"{Page}?selected={shop}"));
        Assert.Equal(2, Regex.Count(selected, $@"data-location=""{shop}"" aria-current=""true"""));
        Assert.Matches($@"href=""{Page}\?week=[\d-]+&view=Map&selected={shop}""", selected);

        string unplaced = await ReadAsync(browser, $"{Page}?view=Map&selected={shop}");
        Assert.Contains("Not on the map", unplaced);
        Assert.DoesNotContain(@"class=""map""", unplaced);

        await SetPositionAsync(shop, rep.Subject);
        string map = Flat(await ReadAsync(browser, $"{Page}?view=Map&selected={shop}"));
        Assert.DoesNotContain("Not on the map", map);
        Assert.Matches(
            $@"class=""day-mark pin day-{Today.DayOfWeek.ToString().ToLowerInvariant()}"" style=""left: 50.00%; top: 50.00%""" +
            $@"[^>]*aria-current=""true""[^>]*aria-label=""Murphy's Pharmacy, Rathdrum: {Name(Today)}"">(M|Tu|W|Th|F|Sa|Su)</a>",
            map);

        // The visit with a day is only in its own week, and the other one waits in every week.
        string next = Flat(await ReadAsync(browser, $"{Page}?week={Today.AddDays(7):yyyy-MM-dd}&view=Map"));
        Assert.Equal(7, Regex.Count(next, "<p>No visits</p>"));
        Assert.Contains(@"class=""day-mark pin day-none""", next);
        Assert.Contains("Murphy's Pharmacy, Rathdrum: no day yet", next);
        Assert.Contains(">This week</a>", next);
    }

    [Fact]
    public async Task Should_GiveTheVisitItsDay_When_TheRepSchedulesMovesAndTakesItOff()
    {
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        DateOnly monday = Today.AddDays(8 - (Today.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)Today.DayOfWeek));
        DateOnly tuesday = monday.AddDays(1), friday = monday.AddDays(4), saturday = monday.AddDays(5);
        await AddVisitAsync(shop, Today.AddDays(-9), monday.AddDays(3), null);
        await CloseAsync(shop, rep.Subject, saturday);
        using HttpClient browser = site.Browser(rep);
        string week = $"week={monday:yyyy-MM-dd}&view=List", schedule = $"{Page}?{week}&handler=Schedule";

        string page = Flat(await ReadAsync(browser, $"{Page}?{week}"));
        Assert.Contains($@"<li data-visit=""{shop}"">", page);
        Assert.Contains($@"<option value=""{tuesday:yyyy-MM-dd}"">{Name(tuesday)}</option>", page);
        Assert.Contains($"{Name(saturday)}: The Location is temporarily closed on this day.</option>", page);

        page = await FollowAsync(schedule, page, null, tuesday);
        Assert.Contains($"Murphy's Pharmacy is scheduled for {Name(tuesday)}.", page);
        Assert.Contains("No visits are waiting for a day.", page);
        Assert.Contains($@"<li data-visit=""{shop}"" data-from=""{tuesday:yyyy-MM-dd}"">", page);
        Assert.Equal(tuesday, await ScheduledOnAsync(shop));

        // The due date is Thursday, so Friday needs a confirmation.
        string question = Flat(await PostPageAsync(browser, schedule, page, Fields(tuesday, friday)));
        Assert.Contains(
            $"Murphy's Pharmacy is due by {monday.AddDays(3).ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture)}.", question);
        Assert.Equal(tuesday, await ScheduledOnAsync(shop));
        page = await FollowAsync(schedule, question, tuesday, friday, ("isLateConfirmed", "true"));
        Assert.Contains($"is scheduled for {Name(friday)}.", page);

        string refused = await PostPageAsync(browser, schedule, page, Fields(friday, saturday));
        Assert.Contains("The visit was not scheduled. The Location is temporarily closed on this day.", refused);
        string changed = await PostPageAsync(browser, schedule, page, Fields(tuesday, monday));
        Assert.Contains("This visit was moved, made or cancelled while you had this page open", changed);
        Assert.Equal(friday, await ScheduledOnAsync(shop));

        page = await FollowAsync($"{Page}?{week}&handler=Unschedule", page, friday, null);
        Assert.Contains("Murphy's Pharmacy is off its day and needs another.", page);
        Assert.Null(await ScheduledOnAsync(shop));

        // Another rep can't schedule it, and a day is needed.
        (StaffSite.Account other, _) = await site.AddRepAsync();
        using HttpClient stranger = site.Browser(other);
        string theirs = await ReadAsync(stranger, Page);
        await AssertStatusAsync(HttpStatusCode.NotFound, PostAsync(stranger, schedule, theirs, Fields(null, tuesday)));
        await AssertStatusAsync(HttpStatusCode.BadRequest, PostAsync(browser, schedule, page, Fields(null, null)));

        (string, string)[] Fields(DateOnly? from, DateOnly? day) =>
        [
            ("locationId", $"{shop}"), ("from", $"{from:yyyy-MM-dd}"), ("day", $"{day:yyyy-MM-dd}")
        ];

        async Task<string> FollowAsync(
            string action, string html, DateOnly? from, DateOnly? day, params (string, string)[] more)
        {
            using HttpResponseMessage response =
                await PostAsync(browser, action, html, [.. Fields(from, day), .. more]);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            string address = response.Headers.Location!.ToString();
            Assert.Equal($"{Page}?{week}&selected={shop}", address);
            return Flat(await ReadAsync(browser, address));
        }
    }

    [Fact]
    public async Task Should_BeEmpty_When_NothingIsDue()
    {
        (StaffSite.Account rep, _) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);

        Assert.Contains("No visits are waiting for a day.", await ReadAsync(browser, Page));
        Assert.Contains("No visits to show on the map this week.", await ReadAsync(browser, $"{Page}?view=Map"));
    }

    [Fact]
    public async Task Should_RefuseTheRequest_When_ItIsInvalidOrTheCallerIsNotARep()
    {
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.Rep]));
        await AssertStatusAsync(HttpStatusCode.BadRequest, browser.GetAsync($"{Page}?week=soon"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, browser.GetAsync($"{Page}?view=7"));

        StaffSite.Account manager = site.CreateAccount([StaffRoles.Manager, StaffRoles.HeadOffice]);
        using HttpClient other = site.Browser(manager), api = site.Api(manager), anonymous = site.Api();
        await AssertStatusAsync(HttpStatusCode.Forbidden, other.GetAsync(Page));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(Endpoint));
        await AssertStatusAsync(HttpStatusCode.Unauthorized, anonymous.GetAsync(Endpoint));
    }

    private static string Name(DateOnly day) => day.ToString("dddd d MMMM", CultureInfo.InvariantCulture);

    private static string Flat(string html) => Regex.Replace(html, @"\s+", " ");

    private async Task<DateOnly?> ScheduledOnAsync(int shop)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        return db.VisitDues.Single(due => due.LocationId == shop).ScheduledOn;
    }

    private async Task CloseAsync(int shop, string repId, DateOnly day)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        db.TemporaryClosures.Add(new TemporaryClosure
        {
            LocationId = shop, StartsOn = day, EndsOn = day, ChangedById = repId, RepId = repId,
            ChangedAtUtc = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
    }

    // Visits due come from a Visit Frequency in the site. Here they are saved directly, with the days that they need.
    private async Task AddVisitAsync(int shop, DateOnly startsOn, DateOnly endsOn, DateOnly? scheduledOn)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        db.VisitDues.Add(new VisitDue
        {
            LocationId = shop, StartsOn = startsOn, EndsOn = endsOn, State = VisitDueState.Open, ScheduledOn = scheduledOn
        });
        await db.SaveChangesAsync();
    }

    private async Task SetPositionAsync(int shop, string repId)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        db.LocationPositions.Add(new LocationPosition
        {
            LocationId = shop, Latitude = 52.9339, Longitude = -6.2244, AccuracyMetres = 10, RepId = repId,
            CapturedAtUtc = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
    }
}
