using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class VisitPlanTests(StaffSite site) : IClassFixture<StaffSite>
{
    private static readonly DateOnly CycleStart = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3);
    private static readonly string Typed = CycleStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static readonly string Shown = CycleStart.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture);

    [Fact]
    public async Task Should_BeatTheLocationProfile_When_AManagerSetsTheVisits()
    {
        (int shop, int customer, string profile) = await AddShopAsync("Beaten profile");
        using HttpClient manager = site.Browser(site.CreateAccount([StaffRoles.Manager]));
        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string coverage = CoverageOf(shop), form = FormOf(shop);

        string before = await ReadAsync(manager, coverage);
        Assert.Contains("<dd>Every 4 weeks (from Beaten profile)</dd>", before);
        Assert.Contains("<dd>30 minutes (from Beaten profile)</dd>", before);
        Assert.Contains($@"href=""{form}""", before);

        string html = await ReadAsync(manager, form);
        using HttpResponseMessage saved = await PostAsync(manager, form, html,
            ("EveryWeeks", "2"), ("Minutes", "45"), ("CycleStart", Typed));
        Assert.Equal(coverage, saved.Headers.Location?.OriginalString);

        string after = await ReadAsync(manager, coverage);
        Assert.Contains("The visits here are saved.", after);
        string location = await ReadAsync(office, $"/head-office/customers/{customer}/locations/{shop}");
        foreach (string page in new[] { after, location })
        {
            Assert.Contains("<dd>Every 2 weeks (set for this Location)</dd>", page);
            Assert.Contains("<dd>45 minutes (set for this Location)</dd>", page);
            Assert.Contains($"<dd>{Shown}</dd>", page);
        }

        string filled = await ReadAsync(manager, form);
        Assert.Contains("<dd>Every 4 weeks (from Beaten profile)</dd>", filled);
        Assert.Contains($@"name=""Seen.CycleStart"" value=""{Typed}""", filled);
        Assert.Contains($@"name=""CycleStart"" value=""{Typed}""", filled);

        // Head Office is told that the change does not reach the Location.
        string question = await PostPageAsync(office, $"{profile}?handler=Visits", await ReadAsync(office, profile),
            ("EveryWeeks", "1"), ("Minutes", "60"));
        Assert.Contains("No Location is affected", question);
        Assert.Contains("a Sales Manager set the visits there.", question);

        // Empty boxes go back to the profile.
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(manager, form, filled,
            ("Seen.EveryWeeks", "2"), ("Seen.Minutes", "45"), ("Seen.CycleStart", Typed)));
        string back = await ReadAsync(manager, coverage);
        Assert.Contains("The visits here follow the Location Profiles now.", back);
        Assert.Contains("<dd>Every 4 weeks (from Beaten profile)</dd>", back);
    }

    [Fact]
    public async Task Should_KeepWhatWasTyped_When_ItCannotBeSaved()
    {
        (int shop, _, _) = await AddShopAsync("Typed profile");
        using HttpClient manager = site.Browser(site.CreateAccount([StaffRoles.Manager]));
        string form = FormOf(shop), html = await ReadAsync(manager, form);

        string wrong = await PostPageAsync(manager, form, html, ("EveryWeeks", "two"), ("Minutes", "4"));
        Assert.Contains("Enter a whole number of weeks from 1 to 52, or leave this empty.", wrong);
        Assert.Contains("Enter a whole number of minutes from 5 to 480, or leave this empty.", wrong);
        Assert.Contains(@"name=""EveryWeeks"" value=""two""", wrong);

        string missing = await PostPageAsync(manager, form, html, ("EveryWeeks", "2"), ("Minutes", "45"));
        Assert.Contains("Enter the day from which to count the weeks between visits.", missing);
        Assert.Contains(@"name=""Minutes"" value=""45""", missing);
        string far = await PostPageAsync(manager, form, html, ("EveryWeeks", "2"), ("CycleStart", "2001-01-01"));
        Assert.Contains("The Cycle Start must be within a year from today.", far);
        Assert.Contains(@"name=""CycleStart"" value=""2001-01-01""", far);
        string unreadable = await PostPageAsync(manager, form, html, ("Minutes", "45"), ("CycleStart", "soon"));
        Assert.Contains(@"aria-invalid=""true""", unreadable);

        Assert.Contains("<dd>Every 4 weeks (from Typed profile)</dd>", await ReadAsync(manager, CoverageOf(shop)));
    }

    [Fact]
    public async Task Should_ShowWhatIsSaved_When_SomeoneElseChangedTheVisits()
    {
        (int shop, _, _) = await AddShopAsync("Busy profile");
        using HttpClient manager = site.Browser(site.CreateAccount([StaffRoles.Manager]));
        string form = FormOf(shop), html = await ReadAsync(manager, form);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(manager, form, html, ("Minutes", "50")));

        string late = await PostPageAsync(manager, form, html, ("Minutes", "70"));
        Assert.Contains("so nothing was saved.", late.ReplaceLineEndings(" "));
        Assert.Contains(@"name=""Minutes"" value=""50""", late);
        Assert.Contains(@"name=""Seen.Minutes"" value=""50""", late);

        await AssertStatusAsync(HttpStatusCode.BadRequest,
            PostAsync(manager, form, html, ("Minutes", "70"), ("Seen.Minutes", "many")));
        await AssertStatusAsync(HttpStatusCode.NotFound, manager.GetAsync(FormOf(999999)));
    }

    [Fact]
    public async Task Should_RefuseBadRequests_When_CallingTheApi()
    {
        (int shop, _, _) = await AddShopAsync("Api profile");
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.Manager]));
        string path = ApiOf(shop);

        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PutAsJsonAsync(path, new { minutes = 45 }));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            api.PutAsJsonAsync(path, new { minutes = 481, replaces = new { } }));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            api.PutAsJsonAsync(path, new { everyWeeks = 2, replaces = new { } }));
        await AssertStatusAsync(HttpStatusCode.OK, api.PutAsJsonAsync(path, new { minutes = 45, replaces = new { } }));
        await AssertStatusAsync(HttpStatusCode.Conflict,
            api.PutAsJsonAsync(path, new { minutes = 60, replaces = new { } }));
        await AssertStatusAsync(HttpStatusCode.NotFound,
            api.PutAsJsonAsync(ApiOf(999999), new { minutes = 45, replaces = new { } }));
    }

    [Theory]
    [InlineData(StaffRoles.Rep)]
    [InlineData(StaffRoles.HeadOffice)]
    [InlineData("SysAdmin")]
    public async Task Should_RefuseEveryRequest_When_CallerIsNotAManager(string role)
    {
        StaffSite.Account account = site.CreateAccount([role]);
        using HttpClient browser = site.Browser(account), api = site.Api(account);

        await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(FormOf(1)));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(ApiOf(1)));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PutAsJsonAsync(ApiOf(1), new { replaces = new { } }));
    }

    private static string CoverageOf(int shop) => $"/manager/territories/location/{shop}/coverage";

    private static string FormOf(int shop) => $"/manager/territories/location/{shop}/visits";

    private static string ApiOf(int shop) => $"/api/v1/staff/manager/territories/locations/{shop}/visits";

    /// <summary>Adds a location with a profile that asks for 30 minutes every 4 weeks.</summary>
    private async Task<(int Shop, int Customer, string ProfilePage)> AddShopAsync(string profileName)
    {
        (_, int shop) = await site.AddRepAsync();
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        var profiles = new LocationProfileStore(db);
        int profile = (await profiles.AddAsync(profileName))!.Id;
        await profiles.SetVisitsAsync(profile, 4, 30, new LocationProfileImpact(0, 0));
        db.LocationProfileLinks.Add(new LocationProfileLink { LocationId = shop, ProfileId = profile });
        await db.SaveChangesAsync();
        int customer = await db.Locations.Where(l => l.Id == shop).Select(l => l.CustomerId).SingleAsync();
        return (shop, customer, $"/head-office/location-profiles/{profile}");
    }
}
