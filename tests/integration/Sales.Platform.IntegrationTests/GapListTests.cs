using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Features.Directory;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class GapListTests(StaffSite site) : IClassFixture<StaffSite>
{
    [GeneratedRegex(@"ReplacesId"" value=""(\d+)""")]
    private static partial Regex ReplacementValuePattern();

    private const string Page = "/head-office/gap-lists";
    private const string HeadOfficeApi = "/api/v1/staff/head-office";

    [Fact]
    public async Task Should_ReplaceTheMainContactAndStayOnTheList_When_TheyAreInactive()
    {
        Shop shop = await AddShopAsync("Contact Group");
        Shop branch = await AddShopAsync("Contact Branches", "Branch one", "Branch two");
        int mary, ann;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            var contacts = scope.ServiceProvider.GetRequiredService<ContactStore>();
            mary = await AddInactiveAsync(contacts, shop.Customer, shop.Locations[0], "Mary Walsh");
            await AddInactiveAsync(contacts, branch.Customer, branch.Locations[0], "Tom Kelly");
            ann = (await contacts.AddAsync(branch.Customer, branch.Locations[1], "Ann Doyle")).Contact!.Id;
        }

        using HttpClient browser = HeadOffice();
        Assert.Contains($@"href=""{Page}""", await ReadAsync(browser, "/head-office/worklist"));
        string list = await ReadAsync(browser, Page);
        Assert.Contains("Mary Walsh (inactive) — replacement needed", list);
        Assert.Contains("Inactive Main Contact (2)", list);

        string path = FixPath("InactiveMainContact", shop.Locations[0]);
        string form = await ReadAsync(browser, path);
        Assert.Contains("Who replaces Mary Walsh as main contact?", form);
        (string, string)[] known = [("CustomerId", $"{shop.Customer}"), ("ReplacesId", $"{mary}")];
        string post = $"{path}&handler=Contact";
        Assert.Contains("Choose a contact or enter a new name.", await PostPageAsync(browser, post, form, known));
        Assert.Contains("This customer already has a contact with this name.",
            await PostPageAsync(browser, post, form, [.. known, ("Name", "mary walsh")]));
        string saved = await FollowAsync(browser, "InactiveMainContact",
            PostAsync(browser, post, form, [.. known, ("Name", "John Byrne")]));
        Assert.Contains("John Byrne is now the main contact.", saved);
        Assert.DoesNotContain("Mary Walsh", saved);

        // Someone from another location of the customer gets linked here as well.
        path = FixPath("InactiveMainContact", branch.Locations[0]);
        form = await ReadAsync(browser, path);
        Assert.Contains(@"<optgroup label=""Others at Contact Branches"">", form);
        int tom = int.Parse(ReplacementValuePattern().Match(form).Groups[1].Value);
        (string, string)[] choice =
            [("CustomerId", $"{branch.Customer}"), ("ReplacesId", $"{tom}"), ("ContactId", $"{ann}")];
        Assert.Contains("not both", await PostPageAsync(
            browser, $"{path}&handler=Contact", form, [.. choice, ("Name", "Someone")]));
        saved = await FollowAsync(
            browser, "InactiveMainContact", PostAsync(browser, $"{path}&handler=Contact", form, choice));
        Assert.Contains("Ann Doyle is now the main contact.", saved);
        Assert.Contains("No Location has this gap.", saved);
        Assert.Contains("That Location is not on this page of the list any more.", await ReadAsync(browser, path));
    }

    [Fact]
    public async Task Should_KeepTheTypeAndMasterLocation_When_GivingProfiles()
    {
        Shop shop = await AddShopAsync("Profile Group", "Profile shop", "Profile master");
        int profile;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            profile = (await scope.ServiceProvider.GetRequiredService<LocationProfileStore>().AddAsync("Seaside"))!.Id;
            await scope.ServiceProvider.GetRequiredService<LocationSetupStore>().SetAsync(shop.Customer,
                shop.Locations[0], new LocationSetup(null, [], shop.Locations[1]), new LocationSetup(null, [], null));
        }

        using HttpClient browser = HeadOffice();
        string path = FixPath("NoProfile", shop.Locations[0]), post = $"{path}&handler=Profiles";
        string form = await ReadAsync(browser, path);
        (string, string) customer = ("CustomerId", $"{shop.Customer}");
        Assert.Contains("Choose at least one Location Profile.", await PostPageAsync(browser, post, form, customer));

        string saved = await FollowAsync(
            browser, "NoProfile", PostAsync(browser, post, form, customer, ("ProfileIds", $"{profile}")));
        Assert.Contains("Seaside saved.", saved);
        Assert.DoesNotContain("Profile shop, Profile Group town, County</a>", saved);
        Assert.Contains("Profile master, Profile Group town, County</a>", saved);
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            LocationSetup setup = (await scope.ServiceProvider.GetRequiredService<LocationSetupStore>()
                .FindAsync(shop.Customer, shop.Locations[0]))!.Saved;
            Assert.Equal(shop.Locations[1], setup.MasterLocationId);
            Assert.Equal([profile], setup.ProfileIds);
        }

        Assert.Contains("Someone else has just chosen its Location Profiles", await PostPageAsync(
            browser, post, form, customer, ("ProfileIds", $"{profile}")));
    }

    [Fact]
    public async Task Should_LetOnlyASalesManagerChooseARep_When_ALocationHasNone()
    {
        Shop shop = await AddShopAsync("Rep Group");
        StaffSite.Account rep = site.CreateAccount([StaffRoles.Rep]);
        rep.Name = "Aoife Nolan";
        string path = FixPath("NoRep", shop.Locations[0]), post = $"{path}&handler=Rep";
        (string, string)[] choice = [("CustomerId", $"{shop.Customer}"), ("RepId", rep.Subject)];

        using HttpClient office = HeadOffice();
        string html = await ReadAsync(office, path);
        Assert.Contains("Rep Group shop, Rep Group town, County", html);
        Assert.Contains("A Sales Manager assigns reps, under Territories.", html);
        Assert.DoesNotContain("Aoife Nolan", html);
        Assert.DoesNotContain(rep.Email, html);
        await AssertStatusAsync(HttpStatusCode.Forbidden, PostAsync(office, post, await TokenPageAsync(office), choice));

        using HttpClient both = site.Browser(site.CreateAccount([StaffRoles.HeadOffice, StaffRoles.Manager]));
        string form = await ReadAsync(both, path);
        Assert.Contains($"Aoife Nolan ({rep.Email})", form);
        Assert.Contains("Choose a rep.", await PostPageAsync(both, post, form, choice[0]));
        Assert.Contains("This person is no longer a rep.",
            await PostPageAsync(both, post, form, choice[0], ("RepId", "nobody")));
        string saved = await FollowAsync(both, "NoRep", PostAsync(both, post, form, choice));
        Assert.Contains("assigned to Aoife Nolan.", saved);
        Assert.DoesNotContain("Rep Group shop, Rep Group town, County</a>", saved);

        StaffSite.Account other = site.CreateAccount([StaffRoles.Rep]);
        Assert.Contains("Someone else has just assigned a rep",
            await PostPageAsync(both, post, form, choice[0], ("RepId", other.Subject)));
    }

    [Fact]
    public async Task Should_AskAboutAFarPositionAndShowItToTheRep_When_HeadOfficeEntersOne()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        int customer, town;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Sales.Api.Data.OrderingDbContext>();
            Location saved = db.Locations.Single(l => l.Id == location);
            (customer, town) = (saved.CustomerId, saved.TownId);
            await scope.ServiceProvider.GetRequiredService<GeographyStore>()
                .SetTownPositionAsync(town, new GeoPosition(52.9329, -6.2244));
        }

        using HttpClient browser = HeadOffice();
        string path = FixPath("UnconfirmedPosition", location), post = $"{path}&handler=Position";
        string form = await ReadAsync(browser, path);
        (string, string) known = ("CustomerId", $"{customer}");
        Assert.Contains("Enter the latitude, a comma and the longitude",
            await PostPageAsync(browser, post, form, known, ("Position", "Rathdrum")));

        string asked = await PostPageAsync(browser, post, form, known, ("Position", "52.7941, -6.1649"));
        Assert.Contains("52.7941, -6.1649 is about 16 km from Rathdrum. Nothing is saved yet.", asked);
        await FollowAsync(browser, "UnconfirmedPosition", PostAsync(
            browser, post, asked, known, ("Position", "52.7941, -6.1649"), ("IsConfirmed", "true")));

        using HttpClient repBrowser = site.Browser(rep);
        string hub = await ReadAsync(repBrowser, $"/rep/locations/{location}");
        Assert.Matches(@"<strong>Entered from a map</strong>, [^<]+ by Head Office<br />52.79410, -6.16490</p>", hub);
        Assert.Contains("Set location from GPS", hub);
        Assert.Contains("yours was not saved", await PostPageAsync(
            browser, post, form, known, ("Position", "52.9339, -6.2244")));

        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        string position = $"{HeadOfficeApi}/customers/{customer}/locations/{location}/position";
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PutAsJsonAsync(position, new { latitude = 52.9 }));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.PutAsJsonAsync(
            $"{HeadOfficeApi}/customers/{customer}/locations/{int.MaxValue}/position",
            new { latitude = 52.9, longitude = -6.2 }));
    }

    [Theory]
    [InlineData(StaffRoles.Rep)]
    [InlineData(StaffRoles.Manager)]
    [InlineData("SysAdmin")]
    public async Task Should_RefuseEveryRequest_When_CallerIsNotHeadOffice(string role)
    {
        StaffSite.Account account = site.CreateAccount([role]);
        using HttpClient browser = site.Browser(account), api = site.Api(account);

        await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(Page));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync($"{HeadOfficeApi}/location-gaps/NoRep"));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PutAsJsonAsync(
            $"{HeadOfficeApi}/customers/1/locations/1/position", new { latitude = 52.9, longitude = -6.2 }));
    }

    [Fact]
    public async Task Should_AnswerNotFound_When_TheGapOrPlaceInTheListIsUnknown()
    {
        using HttpClient browser = HeadOffice();
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));

        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{Page}?gap=Nothing"));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{Page}?after={int.MaxValue}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.GetAsync($"{HeadOfficeApi}/location-gaps/9"));
    }

    private HttpClient HeadOffice() => site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

    private static string FixPath(string gap, int location) => $"{Page}?gap={gap}&fix={location}";

    /// <summary>A page with a form, for sending one that the list does not offer.</summary>
    private static Task<string> TokenPageAsync(HttpClient browser) => ReadAsync(browser, "/head-office/location-types");

    private static async Task<string> FollowAsync(HttpClient browser, string gap, Task<HttpResponseMessage> request)
    {
        using HttpResponseMessage response = await request;
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"{Page}?gap={gap}", response.Headers.Location!.OriginalString, ignoreCase: true);
        return await ReadAsync(browser, response.Headers.Location.OriginalString);
    }

    private static async Task<int> AddInactiveAsync(ContactStore contacts, int customer, int location, string name)
    {
        int id = (await contacts.AddAsync(customer, location, name)).Contact!.Id;
        await contacts.SetActiveAsync(customer, location, id, isActive: false);
        return id;
    }

    private sealed record Shop(int Customer, int[] Locations);

    /// <summary>Adds a customer with these locations, or one named after it, in a town and region of its own.</summary>
    private async Task<Shop> AddShopAsync(string customer, params string[] names)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var geography = scope.ServiceProvider.GetRequiredService<GeographyStore>();
        int region = (await geography.AddAsync($"{customer} region", null, null)).Place!.Id;
        int county = (await geography.AddAsync("County", region, null)).Place!.Id;
        int town = (await geography.AddAsync($"{customer} town", region, county)).Place!.Id;
        var customers = scope.ServiceProvider.GetRequiredService<CustomerStore>();
        int id = (await customers.AddAsync(customer))!.Id;
        List<int> locations = [];
        foreach (string name in names.DefaultIfEmpty($"{customer} shop"))
            locations.Add((await customers.AddLocationAsync(id, name, town)).Location!.Id);
        return new Shop(id, [.. locations]);
    }
}
