using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class PlannedAbsenceTests(StaffSite site) : IClassFixture<StaffSite>
{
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
        Assert.Equal(3, Regex.Count(week, @"<p class=""notice"">Day off</p>"));
        Assert.Contains($"{Name(tuesday)}: You are off on this day.</option>", week);
        Assert.DoesNotContain($@"data-day=""{tuesday:yyyy-MM-dd}""", week);
        Assert.Contains($@"data-day=""{thursday:yyyy-MM-dd}""", week);
        Assert.Contains(
            "The visit was not scheduled. You are off on this day.",
            await PostPageAsync(browser, $"{planner}&handler=Schedule", week,
                ("locationId", $"{shop}"), ("day", $"{tuesday:yyyy-MM-dd}")));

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

        string Id(string html) => Regex.Match(
            html, @"<strong>Aoife Byrne</strong>.*?<form [^>]*action=""[^""]*\bid=(\d+)").Groups[1].Value;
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
        Assert.Contains("whole Working Day", await SendAsync(Form(rep, Monday, Monday, "8")));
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
        }

        await AssertStatusAsync(HttpStatusCode.Forbidden, page.GetAsync(Page));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            api.PostAsJsonAsync(Endpoint, new { repId = rep.Subject, startsOn = Monday }));
    }

    private static (string, string)[] Form(StaffSite.Account rep, DateOnly first, DateOnly last, string hours) =>
    [
        ("RepId", rep.Subject), ("StartsOn", $"{first:yyyy-MM-dd}"), ("EndsOn", $"{last:yyyy-MM-dd}"), ("Hours", hours)
    ];

    private static (string, string)[] Seen(DateOnly first, DateOnly last) =>
        [("seenStart", $"{first:yyyy-MM-dd}"), ("seenEnd", $"{last:yyyy-MM-dd}"), ("seenMinutes", "")];

    private static string Name(DateOnly day) => day.ToString("dddd d MMMM", CultureInfo.InvariantCulture);

    private static string Short(DateOnly day) => day.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture);

    private static string Flat(string html) => Regex.Replace(html, @"\s+", " ");

    private async Task AddVisitAsync(int shop, DateOnly scheduledOn)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        db.VisitDues.Add(new VisitDue
        {
            LocationId = shop, StartsOn = Today.AddDays(-5), EndsOn = Today.AddDays(20), State = VisitDueState.Open,
            ScheduledOn = scheduledOn
        });
        await db.SaveChangesAsync();
    }
}
