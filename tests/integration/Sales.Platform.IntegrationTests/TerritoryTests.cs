using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class TerritoryTests(StaffSite site) : IClassFixture<StaffSite>
{
    [GeneratedRegex(@"Aoife \(via Rathdrum\)")]
    private static partial Regex RathdrumOwnerPattern();

    [GeneratedRegex(@"href=""([^""]+)"">Next page</a>")]
    private static partial Regex NextPageLinkPattern();

    private const string Territories = "/api/v1/staff/manager/territories";
    private const string Page = "/manager/territories";

    private sealed record Area(int RegionId, int CountyId, int RathdrumId, int ArklowId, int CustomerId);

    [GeneratedRegex(@"name=""(Moving\[\d+\]\.\w+|RepId)"" value=""([^""]*)""")]
    private static partial Regex HiddenField();

    [GeneratedRegex(@"<[^>]+>|\s+")]
    private static partial Regex TagsAndSpace();

    [GeneratedRegex(@"<nav class=""path"" aria-label=""Breadcrumb"">([\s\S]*?)</nav>")]
    private static partial Regex BreadcrumbNav();

    [Fact]
    public async Task Should_PreviewThenMoveOnlyTheTown_When_ItsCountyHasAnotherRep()
    {
        Area area = await AddAreaAsync(rathdrum: 23, arklow: 1);
        StaffSite.Account colm = AddRep("Colm");
        StaffSite.Account aoife = AddRep("Aoife");
        using HttpClient browser = Manager();
        Assert.Contains($@"href=""{Page}""", await browser.GetStringAsync("/manager/visits"));
        await AssignAsync(browser, $"{Page}/county/{area.CountyId}", colm);

        string town = $"{Page}/town/{area.RathdrumId}";
        string preview = await browser.GetStringAsync($"{town}?repId={aoife.Subject}");
        Assert.Contains("23 Locations move from Colm to Aoife", Text(preview));
        string towns = $"{Page}?regionId={area.RegionId}&countyId={area.CountyId}";
        Assert.DoesNotContain("Aoife", await browser.GetStringAsync(towns));

        using HttpResponseMessage confirmed = await ConfirmAsync(browser, town, preview);
        Assert.Equal(HttpStatusCode.Redirect, confirmed.StatusCode);
        Assert.Equal(towns, confirmed.Headers.Location!.OriginalString);
        string saved = Text(await browser.GetStringAsync(towns));
        Assert.Contains("Assigned Rathdrum to Aoife.", saved);
        Assert.Contains("Rathdrum Aoife (assigned directly)", saved);
        Assert.Contains("Arklow Colm (via Wicklow)", saved);

        string rathdrum = Text(await browser.GetStringAsync($"{Page}?townId={area.RathdrumId}"));
        Assert.Equal(23, RathdrumOwnerPattern().Count(rathdrum));
        Assert.Contains("Shop 00 (Murphy", rathdrum);
        Assert.Contains("Colm (via Wicklow)", Text(await browser.GetStringAsync($"{Page}?townId={area.ArklowId}")));
    }

    [Fact]
    public async Task Should_AssignOneLocationAndReportItAsAnException_When_ItsTownIsAssignedLater()
    {
        Area area = await AddAreaAsync(rathdrum: 3, arklow: 0);
        StaffSite.Account colm = AddRep("Colm");
        StaffSite.Account aoife = AddRep("Aoife");
        int shop = await FirstLocationAsync(area.RathdrumId);
        using HttpClient browser = Manager();

        string location = $"{Page}/location/{shop}";
        Assert.Contains(
            "1 Location moves from Unassigned to Aoife",
            Text(await browser.GetStringAsync($"{location}?repId={aoife.Subject}")));
        await AssignAsync(browser, location, aoife);
        string preview = Text(await browser.GetStringAsync($"{Page}/town/{area.RathdrumId}?repId={colm.Subject}"));

        Assert.Contains("2 Locations move from Unassigned to Colm", preview);
        Assert.Contains("1 Location stays with Aoife through a more specific assignment", preview);
        string again = Text(await browser.GetStringAsync($"{location}?repId={aoife.Subject}"));
        Assert.Contains("Aoife is already assigned to Shop 00", again);
        Assert.DoesNotContain("Assign to Aoife", again);
    }

    [Fact]
    public async Task Should_ShowTheOwnerItsSourceAndTheHistory_When_OpeningALocation()
    {
        Area area = await AddAreaAsync(rathdrum: 1, arklow: 0);
        StaffSite.Account colm = AddRep("Colm");
        StaffSite.Account aoife = AddRep("Aoife");
        int shop = await FirstLocationAsync(area.RathdrumId);
        string coverage = $"{Page}/location/{shop}/coverage";
        using HttpClient browser = Manager();
        string town = await browser.GetStringAsync($"{Page}?townId={area.RathdrumId}");
        Assert.Contains($@"href=""{coverage}""", town);
        string unassigned = Text(await browser.GetStringAsync(coverage));
        Assert.Contains("Effective owner: Unassigned", unassigned);
        Assert.Contains("Nobody has been assigned to this Location", unassigned);

        await AssignAsync(browser, $"{Page}/county/{area.CountyId}", colm);
        await AssignAsync(browser, $"{Page}/town/{area.RathdrumId}", aoife);

        string page = Text(await browser.GetStringAsync(coverage));
        Assert.Contains("Effective owner: Aoife (via Rathdrum)", page);
        const string time = @"\d+ \w{3} \d{4}, \d\d:\d\d";
        Assert.Matches(
            $@"Aoife Owner now Rathdrum \(Town\) {time} Still assigned " +
            $@"Colm Owner before Wicklow \(County\) {time} Still assigned", page);
        Assert.DoesNotContain("Town moves", page);
    }

    [Fact]
    public async Task Should_AssignNothingAndShowTheNewImpact_When_LocationsChangedAfterThePreview()
    {
        Area area = await AddAreaAsync(rathdrum: 1, arklow: 0);
        StaffSite.Account aoife = AddRep("Aoife");
        using HttpClient browser = Manager();
        string town = $"{Page}/town/{area.RathdrumId}";
        string preview = await browser.GetStringAsync($"{town}?repId={aoife.Subject}");
        await AddLocationsAsync(area.CustomerId, area.RathdrumId, 1, "Late");

        using HttpResponseMessage refused = await ConfirmAsync(browser, town, preview);
        string html = await refused.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains("so nothing was assigned", html);
        Assert.Contains("2 Locations move from Unassigned to Aoife", Text(html));
        Assert.Equal(0, await CountAssignmentsAsync(area.RathdrumId));

        using HttpResponseMessage confirmed = await ConfirmAsync(browser, town, html);
        Assert.Equal(HttpStatusCode.Redirect, confirmed.StatusCode);
        Assert.Equal(1, await CountAssignmentsAsync(area.RathdrumId));
    }

    [Fact]
    public async Task Should_AskForSomeoneElse_When_TheChosenPersonStopsBeingARep()
    {
        Area area = await AddAreaAsync(rathdrum: 1, arklow: 0);
        StaffSite.Account aoife = AddRep("Aoife");
        using HttpClient browser = Manager();
        string town = $"{Page}/town/{area.RathdrumId}";
        string preview = await browser.GetStringAsync($"{town}?repId={aoife.Subject}");
        Assert.Contains($"Aoife ({aoife.Email})", preview);
        aoife.Roles = [];

        using HttpResponseMessage refused = await ConfirmAsync(browser, town, preview);
        string html = await refused.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains("This person is no longer a rep.", html);
        Assert.DoesNotContain(aoife.Email, html);
        Assert.Equal(0, await CountAssignmentsAsync(area.RathdrumId));
    }

    [Fact]
    public async Task Should_RefuseReadsAndAssignments_When_TheCallerIsNotAManager()
    {
        Area area = await AddAreaAsync(rathdrum: 0, arklow: 0);
        StaffSite.Account rep = AddRep("Aoife");
        string assignment = $"{Territories}/town/{area.RathdrumId}/assignment";
        foreach (string role in new[] { "Field Salesperson", "Head Office User", "SysAdmin" })
        {
            StaffSite.Account caller = site.CreateAccount([role]);
            using HttpClient api = site.Api(caller);
            using HttpClient browser = site.Browser(caller);

            await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(Territories));
            await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(assignment));
            await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync($"{Territories}/locations/1/coverage"));
            await AssertStatusAsync(
                HttpStatusCode.Forbidden,
                api.PutAsJsonAsync(assignment, new { repId = rep.Subject, moving = Array.Empty<object>() }));
            await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(Page));
        }

        Assert.Equal(0, await CountAssignmentsAsync(area.RathdrumId));
    }

    [Fact]
    public async Task Should_RefuseUnusableRequests_When_CallingTheApi()
    {
        Area area = await AddAreaAsync(rathdrum: 0, arklow: 0);
        StaffSite.Account rep = AddRep("Aoife");
        using HttpClient api = site.Api(site.CreateAccount(["Sales Manager"]));
        using HttpClient browser = Manager();
        var valid = new { repId = rep.Subject, moving = Array.Empty<object>() };

        await AssertStatusAsync(HttpStatusCode.NotFound, api.GetAsync($"{Territories}/town/99999/assignment"));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.PutAsJsonAsync($"{Territories}/town/99999/assignment", valid));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.PutAsJsonAsync($"{Territories}/7/1/assignment", valid));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.GetAsync($"{Territories}?countyId={area.CountyId}"));
        await AssertStatusAsync(
            HttpStatusCode.BadRequest,
            api.PutAsJsonAsync($"{Territories}/town/{area.RathdrumId}/assignment", new { repId = rep.Subject }));
        await AssertStatusAsync(
            HttpStatusCode.BadRequest,
            api.PutAsJsonAsync($"{Territories}/town/{area.RathdrumId}/assignment", valid with { repId = "nobody" }));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{Page}/town/99999"));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{Page}/planet/1"));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{Page}/location/99999/coverage"));
    }

    [Fact]
    public async Task Should_KeepTheTown_When_FollowingLocationPages()
    {
        Area area = await AddAreaAsync(rathdrum: 51, arklow: 0);
        using HttpClient browser = Manager();

        string first = await browser.GetStringAsync($"{Page}?townId={area.RathdrumId}");
        string next = NextPageLinkPattern().Match(first).Groups[1].Value;
        string last = await browser.GetStringAsync(WebUtility.HtmlDecode(next));

        Assert.DoesNotContain("Shop 50", first);
        Assert.Contains("Shop 50", last);
        Assert.Contains("Locations in Rathdrum", last);
        Assert.DoesNotContain("Next page", last);
    }

    [Fact]
    public async Task Should_LabelTheVisitsBreadcrumbConsistently_When_ViewingTerritoryPages()
    {
        Area area = await AddAreaAsync(rathdrum: 1, arklow: 0);
        using HttpClient browser = Manager();

        string territories = await browser.GetStringAsync(Page);
        string assign = await browser.GetStringAsync($"{Page}/town/{area.RathdrumId}");

        foreach (string html in new[] { territories, assign })
        {
            Match breadcrumb = BreadcrumbNav().Match(html);
            Assert.True(breadcrumb.Success);
            Assert.Contains(@"<a href=""/manager/visits"">Visit planning</a>", breadcrumb.Groups[1].Value);
        }
    }

    private HttpClient Manager() => site.Browser(site.CreateAccount(["Sales Manager"]));

    private StaffSite.Account AddRep(string name)
    {
        StaffSite.Account rep = site.CreateAccount(["Field Salesperson"]);
        rep.Name = name;
        return rep;
    }

    private static string Text(string html) =>
        Flat(WebUtility.HtmlDecode(TagsAndSpace().Replace(html, " ")));

    private static async Task AssignAsync(HttpClient browser, string page, StaffSite.Account rep)
    {
        string preview = await browser.GetStringAsync($"{page}?repId={rep.Subject}");
        using HttpResponseMessage response = await ConfirmAsync(browser, page, preview);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient browser, string page, string html) =>
        PostAsync(browser, page, html,
            [.. HiddenField().Matches(html).Select(field => (field.Groups[1].Value, field.Groups[2].Value))]);

    private async Task<T> WithDbAsync<T>(Func<OrderingDbContext, Task<T>> action)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<OrderingDbContext>());
    }

    private Task<int> CountAssignmentsAsync(int townId) =>
        WithDbAsync(db => db.TerritoryAssignments.CountAsync(assignment => assignment.TownId == townId));

    private Task<int> FirstLocationAsync(int townId) =>
        WithDbAsync(db => db.Locations.Where(l => l.TownId == townId).OrderBy(l => l.Name).Select(l => l.Id).FirstAsync());

    private async Task<Area> AddAreaAsync(int rathdrum, int arklow)
    {
        Area area = await WithDbAsync(async db =>
        {
            var geography = new GeographyStore(db);
            int region = (await geography.AddAsync($"Leinster {Guid.NewGuid():N}", null, null)).Place!.Id;
            int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
            return new Area(
                region,
                county,
                (await geography.AddAsync("Rathdrum", region, county)).Place!.Id,
                (await geography.AddAsync("Arklow", region, county)).Place!.Id,
                (await new CustomerStore(db).AddAsync($"Murphy {Guid.NewGuid():N}"))!.Id);
        });
        await AddLocationsAsync(area.CustomerId, area.RathdrumId, rathdrum, "Shop");
        await AddLocationsAsync(area.CustomerId, area.ArklowId, arklow, "Shop");
        return area;
    }

    private Task<bool> AddLocationsAsync(int customerId, int townId, int count, string name) => WithDbAsync(async db =>
    {
        for (int i = 0; i < count; i++)
            await new CustomerStore(db).AddLocationAsync(customerId, $"{name} {i:D2}", townId);
        return true;
    });
}
