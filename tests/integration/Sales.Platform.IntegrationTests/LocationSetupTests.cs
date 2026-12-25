using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class LocationSetupTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string TypesPage = "/head-office/location-types";
    private const string HeadOfficeApi = "/api/v1/staff/head-office";

    [Fact]
    public async Task Should_AddATypeOnce_When_FollowingTheForm()
    {
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        Assert.Contains($@"href=""{TypesPage}""", await browser.GetStringAsync("/head-office/worklist"));
        string html = await ReadAsync(browser, TypesPage);

        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, $"{TypesPage}?handler=Add", html, ("Name", " Pharmacy ")));
        string saved = await ReadAsync(browser, TypesPage);
        Assert.Contains("Added Pharmacy.", saved);
        Assert.Contains("Pharmacy · Not used", saved);
        string taken = await PostPageAsync(browser, $"{TypesPage}?handler=Add", html, ("Name", "PHARMACY"));
        Assert.Contains("Another Location Type already has this name. It may be archived.", taken);
        Assert.Contains(@"value=""PHARMACY""", taken);
        Assert.Contains("Enter a name.", await PostPageAsync(browser, $"{TypesPage}?handler=Add", html, ("Name", " ")));
    }

    [Fact]
    public async Task Should_ShowResolvedDefaults_When_ALocationGetsTwoProfiles()
    {
        Guid product = (await site.AddProductsAsync("Resolved balm"))[0];
        int type = await AddTypeAsync("Village shop");
        int large = await AddProfileAsync("Large pharmacy", 2, 30, product, 6m);
        int rural = await AddProfileAsync("Rural", 4, 30, product, 3m);
        (int customer, int[] locations) = await AddLocationsAsync("Murphy Group", "Murphy's Rathdrum", "Murphy's Arklow");
        string page = PageOf(customer, locations[0]), form = $"{page}/setup", master = PageOf(customer, locations[1]);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        string before = await ReadAsync(browser, page);
        Assert.Contains($@"href=""{form}""", before);
        Assert.Contains("None yet. They come from the Location Profiles of this location.", before);
        string html = await ReadAsync(browser, form);
        Assert.Contains($@"<option value=""{locations[1]}"">Murphy's Arklow, Murphy Group town, County</option>", html);
        Assert.DoesNotContain(">Murphy's Rathdrum, Murphy Group town, County</option>", html);

        using HttpResponseMessage saved = await PostAsync(browser, form, html,
            ("Chosen.TypeId", $"{type}"), ("Chosen.ProfileIds", $"{large}"), ("Chosen.ProfileIds", $"{rural}"),
            ("Chosen.MasterLocationId", $"{locations[1]}"));
        Assert.Equal(page, saved.Headers.Location?.OriginalString);

        string after = await ReadAsync(browser, page);
        Assert.Contains("The type, Location Profiles and Master Location are saved.", after);
        Assert.Contains("<dd>Village shop</dd>", after);
        Assert.Contains("<dd>Every 2 weeks (from Large pharmacy)</dd>", after);
        Assert.Contains("<dd>30 minutes (from Large pharmacy and Rural)</dd>", after);
        Assert.Matches(@"Resolved balm</a></td>\s*<td[^>]*>[^<]+</td>\s*<td>6</td>\s*<td[^>]*>Large pharmacy</td>", after);
        Assert.Contains($@"<a href=""{master}"">Murphy's Arklow, Murphy Group town, County</a>", after);

        string filled = await ReadAsync(browser, form);
        Assert.Contains($@"<option value=""{type}"" selected=""selected"">Village shop</option>", filled);
        Assert.Contains($@"name=""Chosen.ProfileIds"" value=""{rural}"" checked=""checked""", filled);
        Assert.Contains($@"name=""Replaces.MasterLocationId"" value=""{locations[1]}""", filled);

        // The master names its branch, and offers no Master Location of its own.
        Assert.Contains("Branches (1)", await ReadAsync(browser, master));
        string masterForm = await ReadAsync(browser, $"{master}/setup");
        Assert.Contains("This is the Master Location of 1 Location", masterForm);
        Assert.DoesNotContain("Chosen.MasterLocationId", masterForm);
    }

    [Fact]
    public async Task Should_SaveNothingAndShowWhatIsSaved_When_SomeoneElseChangedTheLocation()
    {
        int first = await AddTypeAsync("First type"), second = await AddTypeAsync("Second type");
        (int customer, int[] locations) = await AddLocationsAsync("Busy Group", "Busy shop");
        string form = $"{PageOf(customer, locations[0])}/setup";
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string html = await ReadAsync(browser, form);
        Assert.Contains("Busy Group has no other location that can be the Master Location.", html);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, form, html, ("Chosen.TypeId", $"{first}")));

        using HttpResponseMessage late = await PostAsync(browser, form, html, ("Chosen.TypeId", $"{second}"));
        Assert.Equal(form, late.Headers.Location?.OriginalString);
        string again = await ReadAsync(browser, form);
        Assert.Contains("so nothing was saved.", again);
        Assert.Contains($@"<option value=""{first}"" selected=""selected"">", again);

        // What cannot be read is not taken for none.
        await AssertStatusAsync(HttpStatusCode.BadRequest, PostAsync(browser, form, again, ("Chosen.TypeId", "many")));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{PageOf(customer, 999999)}/setup"));
    }

    [Fact]
    public async Task Should_RefuseTheMasterLocation_When_ItBelongsToAnotherCustomer()
    {
        (int customer, int[] locations) = await AddLocationsAsync("Own Group", "Own shop", "Own branch");
        (_, int[] strangers) = await AddLocationsAsync("Other Group", "Other shop");
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        string path = $"{HeadOfficeApi}/customers/{customer}/locations/{locations[0]}/setup";

        using HttpResponseMessage refused = await SetAsync(path, new { masterLocationId = strangers[0], replaces = new { } });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("Choose another Location of the same Customer.", await refused.Content.ReadAsStringAsync());
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            SetAsync(path, new { masterLocationId = locations[0], replaces = new { } }));
        await AssertStatusAsync(HttpStatusCode.Conflict, SetAsync(path, new { typeId = 999999, replaces = new { } }));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            SetAsync(path, new { profileIds = new[] { 999999 }, replaces = new { } }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, SetAsync(path, new { masterLocationId = locations[1] }));

        await AssertStatusAsync(HttpStatusCode.OK,
            SetAsync(path, new { masterLocationId = locations[1], replaces = new { } }));
        await AssertStatusAsync(HttpStatusCode.Conflict, SetAsync(
            $"{HeadOfficeApi}/customers/{customer}/locations/{locations[1]}/setup",
            new { masterLocationId = locations[0], replaces = new { } }));

        Task<HttpResponseMessage> SetAsync(string location, object setup) => api.PutAsJsonAsync(location, setup);
    }

    [Theory]
    [InlineData(StaffRoles.Rep)]
    [InlineData(StaffRoles.Manager)]
    [InlineData("SysAdmin")]
    public async Task Should_RefuseEveryRequest_When_CallerIsNotHeadOffice(string role)
    {
        StaffSite.Account account = site.CreateAccount([role]);
        using HttpClient browser = site.Browser(account), api = site.Api(account);
        const string location = $"{HeadOfficeApi}/customers/1/locations/1", types = $"{HeadOfficeApi}/location-types";

        foreach (string page in new[] { TypesPage, $"{PageOf(1, 1)}/setup" })
            await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(page));
        foreach (string path in new[] { types, $"{location}/overview", $"{location}/setup" })
            await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(path));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PostAsJsonAsync(types, new { name = "Refused" }));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PutAsJsonAsync($"{location}/setup", new { }));
    }

    private static string PageOf(int customer, int location) =>
        $"/head-office/customers/{customer}/locations/{location}";

    private async Task<int> AddTypeAsync(string name)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<DirectoryTypeStore>()
            .AddAsync(DirectoryTypeKind.Locations, name))!.Id;
    }

    private async Task<int> AddProfileAsync(string name, int everyWeeks, int minutes, Guid product, decimal threshold)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var profiles = scope.ServiceProvider.GetRequiredService<LocationProfileStore>();
        int profile = (await profiles.AddAsync(name))!.Id;
        var nobody = new LocationProfileImpact(0, 0);
        await profiles.SetVisitsAsync(profile, everyWeeks, minutes, nobody);
        await profiles.SetThresholdAsync(profile, product, threshold, UnitOfMeasure.Each, nobody);
        return profile;
    }

    /// <summary>Adds a customer with these locations, all in a town and region of its own.</summary>
    private async Task<(int Customer, int[] Locations)> AddLocationsAsync(string customer, params string[] names)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var geography = scope.ServiceProvider.GetRequiredService<GeographyStore>();
        int region = (await geography.AddAsync($"{customer} region", null, null)).Place!.Id;
        int county = (await geography.AddAsync("County", region, null)).Place!.Id;
        int town = (await geography.AddAsync($"{customer} town", region, county)).Place!.Id;
        var customers = scope.ServiceProvider.GetRequiredService<CustomerStore>();
        int id = (await customers.AddAsync(customer))!.Id;
        List<int> locations = [];
        foreach (string name in names)
            locations.Add((await customers.AddLocationAsync(id, name, town)).Location!.Id);
        return (id, [.. locations]);
    }
}
