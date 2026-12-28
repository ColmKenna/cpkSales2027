using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class PlannedAbsenceTests(StaffSite site) : IClassFixture<StaffSite>
{
    [GeneratedRegex(@"<p class=""notice"">Day off</p>")]
    private static partial Regex DayOffPattern();

    [GeneratedRegex(@"<strong>Aoife Byrne</strong>.*?<form [^>]*action=""[^""]*\bid=(\d+)")]
    private static partial Regex AbsenceFormPattern();

    [GeneratedRegex(@"href=""([^""]+/visits)""")]
    private static partial Regex VisitsLinkPattern();

    [GeneratedRegex(@"<li id=""visit-(\d+)""")]
    private static partial Regex VisitRowPattern();

    private const string Page = "/manager/absences";
    private const string Endpoint = "/api/v1/staff/manager/absences";

    // A week that is still to come, so that every day of it can have visits.
    private static readonly DateOnly Today = new BusinessCalendar(TimeProvider.System).Today;
    private static readonly DateOnly Monday = Today.AddDays(8 - (Today.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)Today.DayOfWeek));

    [Fact]
    public async Task Should_BlockTheRepsPlanner_When_TheManagerRecordsAndExtendsAnAbsence()
    {
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        rep.Name = "Aoife Byrne";
        DateOnly tuesday = Monday.AddDays(1), wednesday = Monday.AddDays(2), thursday = Monday.AddDays(3);
        await AddVisitAsync(shop, tuesday);
        using HttpClient browser = site.Browser(rep), manager = site.Browser(site.CreateAccount([StaffRoles.Manager]));
        Assert.Contains($@"href=""{Page}""", await ReadAsync(manager, "/manager/visits"));
        string form = await ReadAsync(manager, Page), planner = $"/rep/planner?week={Monday:yyyy-MM-dd}";

        await SaveAsync(Fields(Monday, wednesday));
        string page = Flat(await ReadAsync(manager, Page));
        Assert.Contains(
            $"Aoife Byrne is off: {Short(Monday)} to {Short(wednesday)}. 1 visit was on these days and needs another day.", page);
        string week = Flat(await ReadAsync(browser, planner));
        Assert.Equal(3, DayOffPattern().Count(week));
        Assert.Contains($"{Name(tuesday)}: You are off on this day.</option>", week);
        Assert.DoesNotContain($@"data-day=""{tuesday:yyyy-MM-dd}""", week);
        Assert.Contains($@"data-day=""{thursday:yyyy-MM-dd}""", week);
        Assert.Contains(
            "The visit was not scheduled. You are off on this day.",
            await PostPageAsync(browser, $"{planner}&handler=Schedule", week,
                ("stop", $"{shop}"), ("day", $"{tuesday:yyyy-MM-dd}")));

        // Overlapping days are only added once the manager agrees.
        string offer = Flat(await PostPageAsync(manager, Page, form, Fields(wednesday, thursday)));
        Assert.Contains($"Aoife Byrne is already off: {Short(Monday)} to {Short(wednesday)}.", offer);
        Assert.Contains($"Nothing is saved yet. Extended, the absence is {Short(Monday)} to {Short(thursday)}.", offer);
        Assert.Contains("Extend existing</button>", offer);
        Assert.Contains($@"data-day=""{thursday:yyyy-MM-dd}""", Flat(await ReadAsync(browser, planner)));
        await SaveAsync(
        [
            .. Fields(wednesday, thursday), ("extendedStart", $"{Monday:yyyy-MM-dd}"),
            ("extendedEnd", $"{thursday:yyyy-MM-dd}"), ("extendedMinutes", "")
        ]);
        Assert.Equal(4, Regex.Count(await ReadAsync(browser, planner), ">Day off<"));
        string covered = Flat(await PostPageAsync(manager, Page, form, Fields(tuesday, tuesday)));
        Assert.Contains("so there is nothing to save.", covered);
        Assert.DoesNotContain("Extend existing", covered);

        // The absence that the page shows is the one that ends.
        string end = $"{Page}?id={Id(covered)}&handler=End";
        Assert.Contains(
            "This absence was changed or ended while you had this page open",
            await PostPageAsync(manager, end, covered, Seen(Monday, wednesday)));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(manager, end, covered, Seen(Monday, thursday)));
        Assert.DoesNotContain(">Day off<", await ReadAsync(browser, planner));

        (string, string)[] Fields(DateOnly first, DateOnly last) => Form(rep, first, last, "");

        async Task SaveAsync((string, string)[] fields) =>
            await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(manager, Page, form, fields));

        string Id(string html) => AbsenceFormPattern().Match(html).Groups[1].Value;
    }

    [Fact]
    public async Task Should_FlagTheAbsenceUntilEveryVisitIsDecided_When_VisitsAreAffected()
    {
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        (StaffSite.Account cover, _) = await site.AddRepAsync();
        (rep.Name, cover.Name) = ("Dara Quinn", "Emer Walsh");
        await AddVisitAsync(shop, Monday);
        await AddVisitAsync(shop, Monday.AddDays(1), startsDaysAgo: 40);
        using HttpClient manager = site.Browser(site.CreateAccount([StaffRoles.Manager]));
        using HttpClient browser = site.Browser(rep);
        string form = await ReadAsync(manager, Page);
        await AssertStatusAsync(
            HttpStatusCode.Redirect, PostAsync(manager, Page, form, Form(rep, Monday, Monday.AddDays(2), "")));
        string flagged = await ReadAbsenceAsync();
        Assert.Contains("Needs a decision:</strong> 2 of 2 visits", flagged);
        string path = VisitsLinkPattern().Match(flagged).Groups[1].Value;
        string page = Flat(await ReadAsync(manager, path));
        Assert.Contains($"Was scheduled for {Short(Monday)}", page);
        Assert.DoesNotContain($@"<option value=""{rep.Subject}""", page);
        string[] ids = [.. VisitRowPattern().Matches(page).Select(match => match.Groups[1].Value)];
        Assert.Equal(2, ids.Length);
        (string, string)[] seen =
            [("seenStart", $"{Monday:yyyy-MM-dd}"), ("seenEnd", $"{Monday.AddDays(2):yyyy-MM-dd}")];

        // One visit at a time, with what is wrong beside it.
        Assert.Contains("Choose what happens.", await SendAsync(("Decision", "")));
        Assert.Contains("Enter the new due date.", await SendAsync(("Decision", "Extend"), ("ExtendTo", "soon")));
        Assert.Contains(
            "The new due date must be after the absence.",
            await SendAsync(("Decision", "Extend"), ("ExtendTo", $"{Monday:yyyy-MM-dd}")));
        string missingCover = await SendAsync(("Decision", "Cover"));
        Assert.Contains("Choose who covers.", missingCover);
        Assert.Contains("name=\"CoveringRepId\" aria-invalid=\"true\"", missingCover);
        Assert.DoesNotContain("name=\"Decision\" required aria-invalid", missingCover);
        Assert.Contains(
            "Choose another rep to cover.", await SendAsync(("Decision", "Cover"), ("CoveringRepId", rep.Subject)));
        DateOnly later = Today.AddDays(30);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(manager, path, page,
            [.. seen, ("VisitIds", ids[0]), ("Decision", "Extend"), ("ExtendTo", $"{later:yyyy-MM-dd}")]));
        Assert.Contains("Saved for 1 visit: a later due date.", await ReadAsync(manager, path));
        Assert.Contains($"By {Short(later)}", Flat(await ReadAsync(browser, $"/rep/planner?week={Monday:yyyy-MM-dd}")));
        Assert.Contains("Needs a decision:</strong> 1 of 2 visits", await ReadAbsenceAsync());

        // The rest together, without touching the first.
        string all = $"{path}?handler=All";
        (string, string)[] both = [.. seen, ("VisitIds", ids[0]), ("VisitIds", ids[1])];
        Assert.Contains("Choose what happens.", await PostPageAsync(manager, all, page, both));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(manager, all, page,
            [.. both, ("Decision", "Cover"), ("CoveringRepId", cover.Subject)]));
        string done = Flat(await ReadAsync(manager, path));
        Assert.Contains("Saved for 1 visit: another rep covers, and can see it now. 1 visit left unchanged.", done);
        Assert.Contains("Every visit has a decision.", done);
        Assert.Contains($"<strong>Cover:</strong> Emer Walsh covers, until {Short(Today.AddDays(20))}", done);
        Assert.Contains($"<strong>Extend:</strong> Extended to {Short(later)}", done);
        string settled = await ReadAbsenceAsync();
        Assert.DoesNotContain("Needs a decision", settled);
        Assert.Contains("See decisions", settled);

        // The absence that the page shows is the one that is decided about.
        Assert.Contains("This absence was changed while you had this page open", await PostPageAsync(manager, path, page,
            ("seenStart", $"{Monday:yyyy-MM-dd}"), ("seenEnd", $"{Monday:yyyy-MM-dd}"), ("VisitIds", ids[0]),
            ("Decision", "Keep")));
        await AssertStatusAsync(HttpStatusCode.BadRequest, PostAsync(manager, path, page, ("Decision", "Keep")));
        await AssertStatusAsync(HttpStatusCode.NotFound, manager.GetAsync($"{Page}/999999/visits"));

        async Task<string> SendAsync(params (string, string)[] fields) =>
            Flat(await PostPageAsync(manager, path, page, [.. seen, ("VisitIds", ids[0]), .. fields]));

        async Task<string> ReadAbsenceAsync() =>
            Regex.Match(Flat(await ReadAsync(manager, Page)), "<strong>Dara Quinn</strong>.*?</li>").Value;
    }

    [Fact]
    public async Task Should_OpenTheLocationToTheCoveringRep_When_AManagerDecidesCover()
    {
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        (StaffSite.Account cover, _) = await site.AddRepAsync();
        StaffSite.Account away = site.CreateAccount([StaffRoles.Rep]);
        (rep.Name, cover.Name, away.Name) = ("Colm Kelly", "Aoife Nolan", "Brian Daly");
        await AddVisitAsync(shop, Monday);
        using HttpClient manager = site.Browser(site.CreateAccount([StaffRoles.Manager]));
        using HttpClient owner = site.Browser(rep), browser = site.Browser(cover);
        string form = await ReadAsync(manager, Page), hub = $"/rep/locations/{shop}";
        await AssertStatusAsync(HttpStatusCode.Redirect,
            PostAsync(manager, Page, form, Form(away, Today, Today.AddDays(40), "")));
        await AssertStatusAsync(HttpStatusCode.Redirect,
            PostAsync(manager, Page, form, Form(rep, Monday, Monday.AddDays(2), "")));
        string path = Regex.Match(
            Flat(await ReadAsync(manager, Page)), @"<strong>Colm Kelly</strong>.*?href=""([^""]+/visits)""").Groups[1].Value;
        string page = Flat(await ReadAsync(manager, path));
        string id = VisitRowPattern().Match(page).Groups[1].Value;
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync(hub));
        Assert.DoesNotContain("Covering for other reps", await ReadAsync(browser, "/rep/home"));

        // One who is off all that time can't cover.
        Assert.Contains($"· off {Short(Today)} to {Short(Today.AddDays(40))}</option>", page);
        Assert.Contains("The covering rep is off themselves until it is due.", await DecideAsync(path, away));
        Assert.Contains(
            "Nothing was saved. Murphy's Pharmacy, Rathdrum, Wicklow: The covering rep is off", await DecideAsync($"{path}?handler=All", away));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(manager, path, page, Fields(cover)));
        Assert.Contains("Other reps cover 1 visit", await ReadAsync(manager, Page));

        string until = Short(Today.AddDays(20));
        string home = Flat(await ReadAsync(browser, "/rep/home"));
        Assert.Contains($"<strong>Covering for Colm Kelly</strong> until {until}", home);
        Assert.Contains($"Visit due: By {until} · No day yet", home);
        Assert.Contains($"Covering for Colm Kelly until {until}.", await ReadAsync(browser, hub));
        Assert.Contains("· Covering for Colm Kelly", await ReadAsync(browser, "/rep/locations"));
        foreach (string open in new[] { "calls/new", "orders" })
            await AssertStatusAsync(HttpStatusCode.OK, browser.GetAsync($"{hub}/{open}"));

        // The covering rep chooses the day, and the owner sees it but can't.
        string planner = $"/rep/planner?week={Monday:yyyy-MM-dd}", week = await ReadAsync(browser, planner);
        Assert.Contains("<strong>Covering for Colm Kelly</strong>", week);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, $"{planner}&handler=Schedule", week,
            ("stop", $"{shop}"), ("day", $"{Monday:yyyy-MM-dd}")));
        Assert.Contains($"Scheduled for {Name(Monday)}", await ReadAsync(browser, "/rep/home"));
        string own = await ReadAsync(owner, planner);
        Assert.Contains($"Aoife Nolan covers until {until} · Scheduled for {Name(Monday)}", own);
        Assert.DoesNotContain(@"name=""stop"" value=", own);
        Assert.Contains("given to another rep", await PostPageAsync(owner, $"{planner}&handler=Schedule", own,
            ("stop", $"{shop}"), ("from", $"{Monday:yyyy-MM-dd}"), ("day", $"{Monday.AddDays(4):yyyy-MM-dd}")));

        (string, string)[] Fields(StaffSite.Account who) =>
        [
            ("seenStart", $"{Monday:yyyy-MM-dd}"), ("seenEnd", $"{Monday.AddDays(2):yyyy-MM-dd}"), ("VisitIds", id),
            ("Decision", "Cover"), ("CoveringRepId", who.Subject)
        ];

        async Task<string> DecideAsync(string address, StaffSite.Account who) =>
            Flat(await PostPageAsync(manager, address, page, Fields(who)));
    }

    [Fact]
    public async Task Should_TellTheCoveringRepsManager_When_AnotherManagerDecidesCover()
    {
        const string overview = "/manager/visits", heading = "<h2>Covering for another team</h2>";
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        (StaffSite.Account cover, int ownShop) = await site.AddRepAsync();
        (rep.Name, cover.Name) = ("Orla Kerr", "Niall Shaw");
        await AddVisitAsync(shop, Monday);
        using HttpClient manager = site.Browser(site.CreateAccount([StaffRoles.Manager]));
        StaffSite.Account fiona = site.CreateAccount([StaffRoles.Manager]);
        using HttpClient hers = site.Browser(fiona), api = site.Api(fiona), other = site.Api(rep);
        await AssertStatusAsync(HttpStatusCode.Redirect,
            PostAsync(manager, Page, await ReadAsync(manager, Page), Form(rep, Monday, Monday.AddDays(2), "")));
        string path = Regex.Match(
            Flat(await ReadAsync(manager, Page)), @"<strong>Orla Kerr</strong>.*?href=""([^""]+/visits)""").Groups[1].Value;
        string page = await ReadAsync(manager, path);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(manager, path, page,
            ("seenStart", $"{Monday:yyyy-MM-dd}"), ("seenEnd", $"{Monday.AddDays(2):yyyy-MM-dd}"),
            ("VisitIds", VisitRowPattern().Match(page).Groups[1].Value),
            ("Decision", "Cover"), ("CoveringRepId", cover.Subject)));

        // Nobody can say who her reps are until she chooses her area.
        string before = await ReadAsync(hers, overview);
        Assert.Contains(@"<a href=""/manager/my-area"">Choose your area</a>", before);
        Assert.DoesNotContain(heading, before);
        await AssertStatusAsync(HttpStatusCode.OK, api.PutAsJsonAsync("/api/v1/staff/manager/area", new
        {
            places = new[] { new { level = "County", id = await ReadCountyAsync(ownShop) } }
        }));

        string told = Flat(await ReadAsync(hers, overview));
        Assert.Contains(heading, told);
        Assert.Contains("<strong>Niall Shaw</strong> covers 1 visit for <strong>Orla Kerr</strong>", told);
        Assert.Contains($"<li>Murphy's Pharmacy, Rathdrum, Wicklow: until {Short(Today.AddDays(20))}</li>", told);
        Assert.Contains($@"href=""{path}""", told);
        Assert.DoesNotContain("Choose your area", told);
        Assert.DoesNotContain(heading, await ReadAsync(manager, overview));
        await AssertStatusAsync(HttpStatusCode.Forbidden, other.GetAsync("/api/v1/staff/manager/team-covers"));
    }

    [Fact]
    public async Task Should_ShortenTheWorkingDay_When_TheRepIsOffForPartOfADay()
    {
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        await AddVisitAsync(shop, Monday);
        using HttpClient browser = site.Browser(rep), manager = site.Browser(site.CreateAccount([StaffRoles.Manager]));
        string form = await ReadAsync(manager, Page);

        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(manager, Page, form, Form(rep, Monday, Monday, "3.5")));
        Assert.Contains($"is off: 3h 30m on {Short(Monday)}.", await ReadAsync(manager, Page));
        string week = Flat(await ReadAsync(browser, $"/rep/planner?week={Monday:yyyy-MM-dd}"));
        Assert.Contains(@"<p class=""notice"">Off for 3h 30m</p> <p>15m of 4h 30m</p>", week);

        string change = await PostPageAsync(manager, Page, form, Form(rep, Monday, Monday, "2"));
        Assert.Contains($"Changed, the absence is 2h on {Short(Monday)}.", change);
        Assert.Contains("Change existing</button>", change);
    }

    [Fact]
    public async Task Should_SayWhatIsWrong_When_TheFormIsIncompleteOrTheDaysAreWrong()
    {
        StaffSite.Account rep = site.CreateAccount([StaffRoles.Rep]), manager = site.CreateAccount([StaffRoles.Manager]);
        using HttpClient browser = site.Browser(manager);
        string form = await ReadAsync(browser, Page);

        Assert.Contains("Choose a rep.", await SendAsync(("StartsOn", $"{Monday:yyyy-MM-dd}")));
        Assert.Contains("Enter the first and the last day off.", await SendAsync(("RepId", rep.Subject), ("StartsOn", "soon")));
        Assert.Contains(
            "The last day off can't be before the first.", await SendAsync(Form(rep, Monday, Monday.AddDays(-1), "")));
        foreach (string hours in new[] { "some", "0", "3.1", "-2", "99999999999999999999999999999" })
            Assert.Contains("Enter the hours off in quarters of an hour", await SendAsync(Form(rep, Monday, Monday, hours)));
        string invalidHours = await SendAsync(Form(rep, Monday, Monday, "8"));
        Assert.Contains("whole Working Day", invalidHours);
        Assert.Contains("aria-invalid=\"true\" aria-describedby=\"hours-hint absence-problem\"", invalidHours);
        Assert.DoesNotContain("aria-describedby=\"absence-problem\"", invalidHours);
        await AssertStatusAsync(HttpStatusCode.NotFound, PostAsync(browser, Page, form, Form(manager, Monday, Monday, "")));
        await AssertStatusAsync(HttpStatusCode.BadRequest, PostAsync(browser, $"{Page}?id=1&handler=End", form));

        Task<string> SendAsync(params (string, string)[] fields) => PostPageAsync(browser, Page, form, fields);
    }

    [Fact]
    public async Task Should_RefuseTheRequest_When_TheCallerIsNotAManager()
    {
        StaffSite.Account rep = site.CreateAccount([StaffRoles.Rep]);
        using HttpClient own = site.Api(rep), office = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient page = site.Browser(rep), api = site.Api(site.CreateAccount([StaffRoles.Manager]));
        foreach (HttpClient other in new[] { own, office })
        {
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.GetAsync(Endpoint));
            await AssertStatusAsync(HttpStatusCode.Forbidden,
                other.PostAsJsonAsync(Endpoint, new { repId = rep.Subject, startsOn = Monday, endsOn = Monday }));
            await AssertStatusAsync(HttpStatusCode.Forbidden,
                other.DeleteAsync($"{Endpoint}/1?startsOn={Monday:yyyy-MM-dd}&endsOn={Monday:yyyy-MM-dd}"));
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.GetAsync($"{Endpoint}/1/visits"));
            await AssertStatusAsync(HttpStatusCode.Forbidden,
                other.PutAsJsonAsync($"{Endpoint}/1/visits", new { visitIds = new[] { 1 }, decision = "Keep" }));
        }

        await AssertStatusAsync(HttpStatusCode.Forbidden, page.GetAsync(Page));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            api.PostAsJsonAsync(Endpoint, new { repId = rep.Subject, startsOn = Monday }));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            api.PutAsJsonAsync($"{Endpoint}/1/visits", new { visitIds = new[] { 1 }, decision = "Keep" }));
    }

    private static (string, string)[] Form(StaffSite.Account rep, DateOnly first, DateOnly last, string hours) =>
    [
        ("RepId", rep.Subject), ("StartsOn", $"{first:yyyy-MM-dd}"), ("EndsOn", $"{last:yyyy-MM-dd}"), ("Hours", hours)
    ];

    private static (string, string)[] Seen(DateOnly first, DateOnly last) =>
        [("seenStart", $"{first:yyyy-MM-dd}"), ("seenEnd", $"{last:yyyy-MM-dd}"), ("seenMinutes", "")];

    private static string Name(DateOnly day) => day.ToString("dddd d MMMM", CultureInfo.InvariantCulture);

    private static string Short(DateOnly day) => day.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture);

    private async Task<int> ReadCountyAsync(int shop)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Locations
            .Where(location => location.Id == shop).Select(location => location.Town.CountyId).SingleAsync();
    }

    private async Task AddVisitAsync(int shop, DateOnly scheduledOn, int startsDaysAgo = 5)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        db.VisitDues.Add(new VisitDue
        {
            LocationId = shop, StartsOn = Today.AddDays(-startsDaysAgo), EndsOn = Today.AddDays(20), State = VisitDueState.Open,
            ScheduledOn = scheduledOn
        });
        await db.SaveChangesAsync();
    }
}
