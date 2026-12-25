using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class TemporaryClosureTests(StaffSite site) : IClassFixture<StaffSite>
{
    private readonly DateOnly _today = new BusinessCalendar(TimeProvider.System).Today;

    [Fact]
    public async Task Should_ShowTheClosureToBothAndKeepOrdersOpen_When_HeadOfficeRecordsItAndTheRepExtendsIt()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient office = site.Browser(site.CreateAccount(["Head Office User"]));
        using HttpClient browser = site.Browser(rep);
        string page = await FindPageAsync(location);
        string hub = $"/rep/locations/{location}";
        Assert.Contains("None recorded.", await ReadAsync(browser, hub));

        string recorded = await SaveAsync(office, page, await ReadAsync(office, page), _today, _today.AddDays(7), null);
        Assert.Contains("The closure was saved.", recorded);
        Assert.Contains($"Closed until {Show(_today.AddDays(7))}", recorded);
        Assert.Contains("by Head Office", recorded);

        string seen = await ReadAsync(browser, hub);
        Assert.Contains($"<strong>Closed until {Show(_today.AddDays(7))}</strong>", seen);
        Assert.Contains("You can still record Calls and take Orders.", seen);
        Assert.Contains($@"name=""SeenEndsOn"" value=""{Iso(_today.AddDays(7))}""", seen);
        string extended = await SaveAsync(
            browser, hub, seen, _today, _today.AddDays(14), (_today, _today.AddDays(7)));
        Assert.Contains($"Closed until {Show(_today.AddDays(14))}", extended);
        Assert.Contains("by you", extended);
        Assert.Contains("by a rep", await ReadAsync(office, page));

        // Orders and Calls carry on.
        Assert.Contains("New Order", extended);
        Assert.Contains("Order Pad", await ReadAsync(browser, $"{hub}/orders"));

        string reopened = await FollowAsync(browser, hub, await PostAsync(browser, $"{hub}?handler=Reopen", extended,
            ("SeenStartsOn", Iso(_today)), ("SeenEndsOn", Iso(_today.AddDays(14)))));
        Assert.Contains("The closure was ended.", reopened);
        Assert.Contains("None recorded.", reopened);
    }

    [Fact]
    public async Task Should_SayWhatIsWrongAndKeepWhatWasEntered_When_TheDaysCannotBeSaved()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        using HttpClient office = site.Browser(site.CreateAccount(["Head Office User"]));

        foreach ((HttpClient reader, string path) in
                 new[] { (browser, $"/rep/locations/{location}"), (office, await FindPageAsync(location)) })
        {
            string html = await ReadAsync(reader, path);
            string refused = await PostPageAsync(reader, $"{path}?handler=Closure", html,
                ("StartsOn", Iso(_today.AddDays(5))), ("EndsOn", Iso(_today.AddDays(4))));
            Assert.Contains("The last day closed can't be before the first.", refused);
            Assert.Contains($@"value=""{Iso(_today.AddDays(5))}""", refused);
            Assert.Contains("None recorded.", refused);

            string missing = await PostPageAsync(reader, $"{path}?handler=Closure", html,
                ("StartsOn", Iso(_today)), ("EndsOn", "soon"));
            Assert.Contains("Enter the first and the last day closed.", missing);
        }
    }

    [Fact]
    public async Task Should_ShowWhatIsRecordedNow_When_SomeoneChangedItSince()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        string hub = $"/rep/locations/{location}";
        string first = await ReadAsync(browser, hub);
        string saved = await SaveAsync(browser, hub, first, _today.AddDays(2), _today.AddDays(3), null);
        Assert.Contains($"Will be closed from {Show(_today.AddDays(2))} until {Show(_today.AddDays(3))}", saved);
        Assert.Contains("Cancel this closure", saved);

        string html = await PostPageAsync(browser, $"{hub}?handler=Closure", first,
            ("StartsOn", Iso(_today)), ("EndsOn", Iso(_today.AddDays(9))));

        Assert.Contains("The closure was changed or ended while you had this page open", html);
        Assert.Contains("Will be closed from", html);
        Assert.DoesNotContain(Iso(_today.AddDays(9)), html);
    }

    [Fact]
    public async Task Should_RefuseTheCaller_When_TheLocationIsNotTheirs()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        (StaffSite.Account other, _) = await site.AddRepAsync();
        string repPath = $"/api/v1/staff/rep/locations/{location}/closure";
        string officePath = $"/api/v1/staff{await FindPageAsync(location)}/closure";
        var body = new { closure = new { startsOn = _today, endsOn = _today.AddDays(3) } };
        using HttpClient api = site.Api(rep);
        using HttpClient otherApi = site.Api(other);
        using HttpClient office = site.Api(site.CreateAccount(["Head Office User"]));

        await AssertStatusAsync(HttpStatusCode.NotFound, otherApi.PutAsJsonAsync(repPath, body));
        await AssertStatusAsync(HttpStatusCode.Forbidden, office.PutAsJsonAsync(repPath, body));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PutAsJsonAsync(officePath, body));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(officePath));
        await AssertStatusAsync(HttpStatusCode.NotFound,
            office.GetAsync($"/api/v1/staff/head-office/customers/{int.MaxValue}/locations/{location}/closure"));
        await AssertStatusAsync(HttpStatusCode.OK, api.PutAsJsonAsync(repPath, body));
        await AssertStatusAsync(HttpStatusCode.Conflict, office.PutAsJsonAsync(
            officePath, new { closure = new { startsOn = _today, endsOn = _today.AddDays(9) } }));

        // The former owner no longer sees it.
        await site.AssignAsync(location, other.Subject);
        using HttpClient former = site.Browser(rep);
        Assert.DoesNotContain("Temporary closure", await ReadAsync(former, $"/rep/locations/{location}"));
        using HttpClient current = site.Browser(other);
        Assert.Contains("by Rep", await ReadAsync(current, $"/rep/locations/{location}"));
    }

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Show(DateOnly day) => day.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    private async Task<string> FindPageAsync(int location)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        int customer = await db.Locations.Where(l => l.Id == location).Select(l => l.CustomerId).SingleAsync();
        return $"/head-office/customers/{customer}/locations/{location}";
    }

    private static async Task<string> SaveAsync(
        HttpClient browser, string path, string html, DateOnly first, DateOnly last, (DateOnly, DateOnly)? seen) =>
        await FollowAsync(browser, path, await PostAsync(browser, $"{path}?handler=Closure", html,
            ("StartsOn", Iso(first)), ("EndsOn", Iso(last)),
            ("SeenStartsOn", seen is { } from ? Iso(from.Item1) : ""),
            ("SeenEndsOn", seen is { } to ? Iso(to.Item2) : "")));

    private static async Task<string> FollowAsync(HttpClient browser, string path, HttpResponseMessage response)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal($"{path}#closure", response.Headers.Location!.OriginalString);
        }

        return await ReadAsync(browser, path);
    }
}
