using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class PlannerTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Page = "/rep/planner";
    private const string Endpoint = "/api/v1/staff/rep/planner";
    private const string WorkingDays = "/manager/working-days";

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
        Assert.Contains($@"<li data-visit=""{shop}"" id=""visit-{shop}"">", page);
        Assert.Contains($@"<option value=""{tuesday:yyyy-MM-dd}"">{Name(tuesday)}</option>", page);
        Assert.Contains($"{Name(saturday)}: The Location is temporarily closed on this day.</option>", page);

        page = await FollowAsync(schedule, page, null, tuesday);
        Assert.Contains($"Murphy's Pharmacy is scheduled for {Name(tuesday)}.", page);
        Assert.Contains("No visits are waiting for a day.", page);
        Assert.Contains($@"<li data-visit=""{shop}"" data-from=""{tuesday:yyyy-MM-dd}"" id=""visit-{shop}-{tuesday:yyyy-MM-dd}"">", page);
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
        Assert.Contains("This visit was moved, made, cancelled or given to another rep while you had this page open", changed);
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
    public async Task Should_OfferTheRestOfTheTown_When_TheRepMovesAVisitToTheNextWeek()
    {
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        DateOnly monday = Today.AddDays(8 - (Today.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)Today.DayOfWeek));
        DateOnly tuesday = monday.AddDays(1), wednesday = monday.AddDays(2), next = monday.AddDays(9);
        int late = await AddShopAsync("Daly's"), closed = await AddShopAsync("Keogh's"), third = await AddShopAsync("Nolan's");
        foreach (int id in new[] { shop, closed, third })
            await AddVisitAsync(id, Today.AddDays(-9), monday.AddDays(20), tuesday);
        await AddVisitAsync(late, Today.AddDays(-9), monday.AddDays(3), tuesday);
        await CloseAsync(closed, rep.Subject, next);
        using HttpClient browser = site.Browser(rep);
        string week = $"week={monday:yyyy-MM-dd}&view=List", schedule = $"{Page}?{week}&handler=Schedule";
        string moveTown = $"{Page}?{week}&selected={shop}&handler=MoveTown";

        string page = Flat(await ReadAsync(browser, $"{Page}?{week}"));
        Assert.Contains($@"<option value=""{next:yyyy-MM-dd}"">{Name(next)}</option>", page);
        page = await FollowAsync(schedule, ("locationId", $"{shop}"), ("from", Iso(tuesday)), ("day", Iso(next)));
        Assert.Contains($"Move your other visits in Rathdrum to {Name(next)} too?", page);
        Assert.Matches($@"name=""locationIds"" value=""{third}"" checked=""checked"" />", page);
        Assert.Matches($@"name=""locationIds"" value=""{late}"" />", page);
        Assert.Contains($@"name=""lateIds"" value=""{late}""", page);
        Assert.Matches($@"name=""locationIds"" value=""{closed}"" disabled=""disabled"" />", page);
        Assert.DoesNotContain("town-move", await ReadAsync(browser, $"{Page}?{week}"));

        // The closed one, and the late one that nobody confirmed, stay where they are.
        page = await FollowAsync(moveTown, ("from", Iso(tuesday)), ("day", Iso(next)),
            ("locationIds", $"{third}"), ("locationIds", $"{closed}"), ("locationIds", $"{late}"));
        Assert.Contains($"1 more visit is scheduled for {Name(next)}.", page);
        Assert.Contains("2 visits were not moved. They may have been moved", page);
        Assert.Equal((next, next, tuesday, tuesday), (await ScheduledOnAsync(shop), await ScheduledOnAsync(third),
            await ScheduledOnAsync(closed), await ScheduledOnAsync(late)));

        page = await FollowAsync(moveTown, ("from", Iso(tuesday)), ("day", Iso(next)),
            ("locationIds", $"{late}"), ("lateIds", $"{late}"));
        Assert.DoesNotContain("not moved", page);
        Assert.Equal(next, await ScheduledOnAsync(late));
        page = await FollowAsync(moveTown, ("from", Iso(tuesday)), ("day", Iso(next)));
        Assert.Contains("No other visits were moved.", page);

        // They are in the order in which they moved. A visit without others in its town moves without an offer.
        string nextWeek = await ReadAsync(browser, $"{Page}?week={Iso(next)}");
        int[] places = [.. new[] { shop, third, late }.Select(id => nextWeek.IndexOf($@"data-location=""{id}""", StringComparison.Ordinal))];
        Assert.True(places[0] > 0 && places[0] < places[1] && places[1] < places[2]);
        page = await FollowAsync(schedule, ("locationId", $"{closed}"), ("from", Iso(tuesday)), ("day", Iso(wednesday)));
        Assert.DoesNotContain("town-move", page);
        await AssertStatusAsync(HttpStatusCode.BadRequest, PostAsync(browser, moveTown, page, ("from", Iso(tuesday))));

        static string Iso(DateOnly day) => $"{day:yyyy-MM-dd}";

        async Task<string> FollowAsync(string action, params (string, string)[] fields)
        {
            using HttpResponseMessage response = await PostAsync(browser, action, page, fields);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            return Flat(await ReadAsync(browser, response.Headers.Location!.ToString()));
        }

        async Task<int> AddShopAsync(string name)
        {
            int id;
            await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            {
                OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
                var first = db.Locations.Where(l => l.Id == shop).Select(l => new { l.CustomerId, l.TownId }).Single();
                id = (await new CustomerStore(db).AddLocationAsync(first.CustomerId, name, first.TownId)).Location!.Id;
            }

            await site.AssignAsync(id, rep.Subject);
            return id;
        }
    }

    [Fact]
    public async Task Should_ShowHowFullTheDayIs_When_ItsVisitsDoNotFit()
    {
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        rep.Name = "Aoife Byrne";
        await AddVisitAsync(shop, Today.AddDays(-9), Today.AddDays(9), Today);
        using HttpClient browser = site.Browser(rep), manager = site.Browser(site.CreateAccount([StaffRoles.Manager]));

        string page = Flat(await ReadAsync(browser, Page));
        Assert.Contains("<p>15m of 8h</p> <p>1 visit has no duration, so only its travel counts.</p>", page);
        Assert.Contains("Each day's total has 15m of travel for every visit.", page);

        Assert.Contains($@"href=""{WorkingDays}""", await ReadAsync(manager, "/manager/visits"));
        string form = await ReadAsync(manager, WorkingDays);
        foreach (string wrong in new[] { "", "0.5", "7.3", "24.25", "eight" })
            Assert.Contains("Enter 1 to 24 hours", await PostPageAsync(manager, WorkingDays, form, WorkingDay(wrong, "20")));
        foreach (string wrong in new[] { "", "-1", "2.5", "241" })
            Assert.Contains(
                "Enter a whole number of minutes from 0 to 240.",
                await PostPageAsync(manager, WorkingDays, form, WorkingDay("7.5", wrong)));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(manager, WorkingDays, form, WorkingDay("7.5", "20")));
        Assert.Contains(
            "Aoife Byrne has a Working Day of 7h 30m now, with 20m of travel for each visit.",
            await ReadAsync(manager, WorkingDays));

        // The rep's own duration makes the day too full, and the visit can still be moved and scheduled.
        string set = $"{Page}?handler=Duration";
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, set, page, Duration("480")));
        page = Flat(await ReadAsync(browser, Page));
        Assert.Contains($"Murphy's Pharmacy takes 8h on {Name(Today)}.", page);
        Assert.Contains(@"<p class=""notice"">8h 20m of 7h 30m · Over by 50m</p>", page);
        Assert.Contains("Rathdrum · 8h</div>", page);
        Assert.Contains("Nothing was saved. Enter a whole number of minutes from 5 to 480",
            await PostPageAsync(browser, set, page, Duration("4")));
        await AssertStatusAsync(HttpStatusCode.BadRequest, PostAsync(browser, set, page, Duration("long")));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, set, page, Duration("")));
        Assert.Contains($"takes its usual time on {Name(Today)}.", await ReadAsync(browser, Page));

        (string, string)[] WorkingDay(string hours, string travel) =>
            [("RepId", rep.Subject), ("Hours", hours), ("TravelMinutes", travel)];

        (string, string)[] Duration(string minutes) =>
            [("locationId", $"{shop}"), ("day", $"{Today:yyyy-MM-dd}"), ("minutes", minutes)];
    }

    [Fact]
    public async Task Should_RefuseTheWorkingDay_When_TheCallerOrTheRepIsWrong()
    {
        StaffSite.Account rep = site.CreateAccount([StaffRoles.Rep]), manager = site.CreateAccount([StaffRoles.Manager]);
        using HttpClient own = site.Api(rep), office = site.Api(site.CreateAccount([StaffRoles.HeadOffice])), api = site.Api(manager);
        const string path = "/api/v1/staff/manager/working-days";
        foreach (HttpClient other in new[] { own, office })
        {
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.GetAsync(path));
            await AssertStatusAsync(HttpStatusCode.Forbidden,
                other.PutAsJsonAsync($"{path}/{rep.Subject}", new { minutes = 480, travelMinutes = 0 }));
        }

        await AssertStatusAsync(HttpStatusCode.NotFound,
            api.PutAsJsonAsync($"{path}/{manager.Subject}", new { minutes = 480, travelMinutes = 0 }));
        foreach (object wrong in new object[]
                 {
                     new { minutes = 470, travelMinutes = 0 }, new { minutes = 480, travelMinutes = 241 },
                     new { minutes = 480 }, new { travelMinutes = 5 }
                 })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PutAsJsonAsync($"{path}/{rep.Subject}", wrong));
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
