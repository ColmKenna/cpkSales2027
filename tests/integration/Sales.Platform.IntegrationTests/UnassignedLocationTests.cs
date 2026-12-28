using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Features.Directory;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class UnassignedLocationTests(StaffSite site) : IClassFixture<StaffSite>
{
    [GeneratedRegex(@"Brian Burke \(via Inline town\)")]
    private static partial Regex InlineTownOwnerPattern();

    [GeneratedRegex(@"Aoife Nolan \(assigned directly\)")]
    private static partial Regex DirectOwnerPattern();

    private const string Page = "/manager/territories/unassigned";
    private const string AreaPage = "/manager/my-area";
    private const string ManagerApi = "/api/v1/staff/manager";

    private sealed record Place(int Region, int County, int Town, int[] Locations, string RegionName);

    [Fact]
    public async Task Should_ListOnlyMyArea_When_IChooseACounty()
    {
        Place mine = await AddPlaceAsync("Mine", 2), other = await AddPlaceAsync("Other", 1);
        using HttpClient browser = Manager();
        Assert.Contains($@"href=""{Page}""", await ReadAsync(browser, "/manager/visits"));
        Assert.Contains($@"href=""{Page}""", await ReadAsync(browser, "/manager/territories"));
        string everything = await ReadAsync(browser, Page);
        Assert.Contains("You have not chosen your area", everything);
        Assert.Contains("Mine town, Mine county", everything);
        Assert.Contains("Other town, Other county", everything);

        string form = await ReadAsync(browser, AreaPage);
        Assert.Contains($"All of {mine.RegionName}", form);
        string saved = await FollowAsync(browser, Page, PostAsync(
            browser, AreaPage, form, ("Places", $"County-{mine.County}")));
        Assert.Contains("Your area is saved.", saved);
        Assert.Contains($"Your area: <strong>Mine county, {mine.RegionName}</strong>", saved);
        Assert.Contains("My area (2)", saved);
        Assert.Contains("2 Locations without a rep", saved);
        Assert.DoesNotContain("Other town", saved);
        Assert.Contains("Other town, Other county", await ReadAsync(browser, $"{Page}?everywhere=true"));
        Assert.Matches($@"value=""County-{mine.County}"" checked", await ReadAsync(browser, AreaPage));

        // Nobody else's list changes.
        using HttpClient colleague = Manager();
        Assert.Contains("Other town, Other county", await ReadAsync(colleague, Page));
        await AssertStatusAsync(HttpStatusCode.BadRequest, PostAsync(
            browser, AreaPage, form, ("Places", $"Town-{other.Town}")));
    }

    [Fact]
    public async Task Should_AssignOneShopThenTheWholeTown_When_ChoosingARepInTheList()
    {
        Place place = await AddPlaceAsync("Inline", 3);
        StaffSite.Account aoife = AddRep("Aoife Nolan"), brian = AddRep("Brian Burke");
        using HttpClient browser = Manager();
        await ChooseAreaAsync(browser, place);

        string shop = $"{Page}?assign=Location-{place.Locations[1]}";
        string form = await ReadAsync(browser, shop);
        Assert.Contains($"Aoife Nolan ({aoife.Email})", form);
        Assert.Contains("Assign 1 Location", form);
        Assert.Contains("Choose a rep.", await PostPageAsync(browser, shop, form, ("Count", "1")));
        Assert.Contains("This person is no longer a rep.", await PostPageAsync(
            browser, shop, form, ("Count", "1"), ("RepId", "nobody")));
        string saved = await FollowAsync(
            browser, Page, PostAsync(browser, shop, form, ("Count", "1"), ("RepId", aoife.Subject)));
        Assert.Contains("Assigned Inline shop 1, Inline town to Aoife Nolan.", saved);
        Assert.DoesNotContain("Inline shop 1</a>", saved);
        Assert.Contains("2 Locations without a rep", saved);
        Assert.Contains("not on this page of the list any more", await ReadAsync(browser, shop));

        string town = $"{Page}?assign=Town-{place.Town}";
        form = await ReadAsync(browser, town);
        Assert.Contains("Assign 2 Locations", form);
        saved = await FollowAsync(
            browser, Page, PostAsync(browser, town, form, ("Count", "2"), ("RepId", brian.Subject)));
        Assert.Contains("Assigned Inline town to Brian Burke: 2 Locations.", saved);
        Assert.Contains("Every Location in your area has a rep.", saved);

        string covered = Flat(await ReadAsync(browser, $"/manager/territories?townId={place.Town}"));
        Assert.Equal(2, InlineTownOwnerPattern().Count(covered));
        Assert.Single(DirectOwnerPattern().Matches(covered));
    }

    [Fact]
    public async Task Should_AssignNothingAndShowTheNewNumber_When_ALocationWasAddedSince()
    {
        Place place = await AddPlaceAsync("Race", 1);
        StaffSite.Account rep = AddRep("Aoife");
        using HttpClient browser = Manager();
        await ChooseAreaAsync(browser, place);
        string town = $"{Page}?assign=Town-{place.Town}", form = await ReadAsync(browser, town);
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            var customers = scope.ServiceProvider.GetRequiredService<CustomerStore>();
            int customer = (await customers.AddAsync("Race latecomer"))!.Id;
            await customers.AddLocationAsync(customer, "Late shop", place.Town);
        }

        string refused = await PostPageAsync(browser, town, form, ("Count", "1"), ("RepId", rep.Subject));

        Assert.Contains("so nothing was assigned", refused);
        Assert.Contains("Assign 2 Locations", refused);
        Assert.Contains("My area (2)", await ReadAsync(browser, Page));
    }

    [Theory]
    [InlineData(StaffRoles.Rep)]
    [InlineData(StaffRoles.HeadOffice)]
    [InlineData("SysAdmin")]
    public async Task Should_RefuseEveryRequest_When_CallerIsNotAManager(string role)
    {
        StaffSite.Account account = site.CreateAccount([role]);
        using HttpClient browser = site.Browser(account), api = site.Api(account);

        await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(Page));
        await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(AreaPage));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync($"{ManagerApi}/territories/unassigned"));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync($"{ManagerApi}/area"));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PutAsJsonAsync(
            $"{ManagerApi}/area", new { places = Array.Empty<object>() }));
    }

    [Fact]
    public async Task Should_RefuseUnusableRequests_When_APlaceIsUnknown()
    {
        using HttpClient browser = Manager(), api = site.Api(site.CreateAccount([StaffRoles.Manager]));

        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{Page}?after={int.MaxValue}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{Page}?assign=County-1"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PutAsJsonAsync($"{ManagerApi}/area", new { }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PutAsJsonAsync(
            $"{ManagerApi}/area", new { places = new[] { new { level = "Region", id = int.MaxValue } } }));
    }

    private HttpClient Manager() => site.Browser(site.CreateAccount([StaffRoles.Manager]));

    private StaffSite.Account AddRep(string name)
    {
        StaffSite.Account rep = site.CreateAccount([StaffRoles.Rep]);
        rep.Name = name;
        return rep;
    }

    private static async Task ChooseAreaAsync(HttpClient browser, Place place) =>
        await FollowAsync(browser, Page, PostAsync(
            browser, AreaPage, await ReadAsync(browser, AreaPage), ("Places", $"Region-{place.Region}")));

    private static async Task<string> FollowAsync(HttpClient browser, string page, Task<HttpResponseMessage> request)
    {
        using HttpResponseMessage response = await request;
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(page, response.Headers.Location!.OriginalString);
        return await ReadAsync(browser, page);
    }

    /// <summary>Adds a customer with this many locations, in a town, county and region of their own.</summary>
    private async Task<Place> AddPlaceAsync(string name, int locations)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var geography = scope.ServiceProvider.GetRequiredService<GeographyStore>();
        string regionName = $"{name} region";
        int region = (await geography.AddAsync(regionName, null, null)).Place!.Id;
        int county = (await geography.AddAsync($"{name} county", region, null)).Place!.Id;
        int town = (await geography.AddAsync($"{name} town", region, county)).Place!.Id;
        var customers = scope.ServiceProvider.GetRequiredService<CustomerStore>();
        int customer = (await customers.AddAsync($"{name} Group"))!.Id;
        List<int> ids = [];
        for (int i = 0; i < locations; i++)
            ids.Add((await customers.AddLocationAsync(customer, $"{name} shop {i}", town)).Location!.Id);
        return new Place(region, county, town, [.. ids], regionName);
    }
}
