using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Features.Directory;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class DirectoryTypeTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string HeadOfficeApi = "/api/v1/staff/head-office";

    [Theory]
    [InlineData("location-types", (int)DirectoryTypeKind.Locations, "Location Type", "Used by 1 Location")]
    [InlineData("contact-types", (int)DirectoryTypeKind.Contacts, "Contact Type", "Used by 1 contact")]
    public async Task Should_OfferArchiveInsteadOfDelete_When_ATypeIsUsed(
        string list, int kindValue, string singular, string usage)
    {
        var kind = (DirectoryTypeKind)kindValue;
        string page = $"/head-office/{list}";
        int used = await AddTypeAsync(kind, "Used kind"), spare = await AddTypeAsync(kind, "Spare kind");
        (int customer, int location) = await AddLocationAsync($"{singular} Group");
        await UseAsync(kind, customer, location, used);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        Assert.Contains($@"href=""{page}""", await browser.GetStringAsync("/head-office/worklist"));

        string html = await ReadAsync(browser, page);
        Assert.Contains($"Used kind · {usage}", html);
        Assert.Contains(@"Archive<span class=""sr-only"">: Used kind</span>", html);
        Assert.DoesNotContain(@"Delete<span class=""sr-only"">: Used kind</span>", html);
        Assert.Contains(@"Delete<span class=""sr-only"">: Spare kind</span>", html);

        // Opening the question changes nothing, and only the answer that fits the type is offered.
        string archive = await ReadAsync(browser, $"{page}?confirmId={used}");
        Assert.Contains("Archive Used kind?", archive);
        Assert.DoesNotContain("handler=Delete", archive);
        string delete = await ReadAsync(browser, $"{page}?confirmId={spare}");
        Assert.Contains("Delete Spare kind?", delete);

        await SendAsync("Delete", spare);
        Assert.Contains("Deleted Spare kind.", await ReadAsync(browser, page));
        await SendAsync("Archive", used);
        string archived = await ReadAsync(browser, page);
        Assert.Contains("Archived Used kind.", archived);
        Assert.Contains(@"Un-archive<span class=""sr-only"">: Used kind</span>", archived);
        Assert.DoesNotContain(@"Delete<span class=""sr-only"">: Used kind</span>", archived);
        await SendAsync("Unarchive", used);
        Assert.Contains("Used kind is active again.", await ReadAsync(browser, page));

        // The page was still open when the type came into use.
        Assert.Contains($"has just been given this {singular}, so it was not deleted.",
            await PostPageAsync(browser, $"{page}?handler=Delete", html, ("typeId", $"{used}")));

        Task SendAsync(string handler, int type) => AssertStatusAsync(
            HttpStatusCode.Redirect, PostAsync(browser, $"{page}?handler={handler}", html, ("typeId", $"{type}")));
    }

    [Fact]
    public async Task Should_KeepTheArchivedTypeOnlyWhereItIs_When_ChoosingALocationsType()
    {
        int kiosk = await AddTypeAsync(DirectoryTypeKind.Locations, "Kiosk");
        (int customer, int location) = await AddLocationAsync("Kiosk Group");
        (int otherCustomer, int other) = await AddLocationAsync("Late Group");
        await UseAsync(DirectoryTypeKind.Locations, customer, location, kiosk);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string otherForm = $"{PageOf(otherCustomer, other)}/setup";
        string early = await ReadAsync(browser, otherForm);
        Assert.Contains(">Kiosk</option>", early);
        await ArchiveAsync(DirectoryTypeKind.Locations, kiosk);

        Assert.Contains(
            $@"<option value=""{kiosk}"" selected=""selected"">Kiosk (archived)</option>",
            await ReadAsync(browser, $"{PageOf(customer, location)}/setup"));
        await AssertStatusAsync(
            HttpStatusCode.Redirect, PostAsync(browser, otherForm, early, ("Chosen.TypeId", $"{kiosk}")));
        string refused = await ReadAsync(browser, otherForm);
        Assert.Contains("so nothing was saved.", refused);
        Assert.DoesNotContain("Kiosk", refused);
    }

    [Fact]
    public async Task Should_ShowAndChangeAContactsType_When_FollowingTheForms()
    {
        int owner = await AddTypeAsync(DirectoryTypeKind.Contacts, "Shop owner");
        int buyer = await AddTypeAsync(DirectoryTypeKind.Contacts, "Shop buyer");
        (int customer, int location) = await AddLocationAsync("Contact Group");
        string page = PageOf(customer, location);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string html = await ReadAsync(browser, page);

        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, $"{page}?handler=Add", html, ("Name", "Mary Walsh"), ("TypeId", $"{owner}")));
        Assert.Contains("Mary Walsh · Shop owner", await ReadAsync(browser, page));
        int mary = await FindContactAsync(customer, location);
        string question = await ReadAsync(browser, $"{page}?typingId={mary}");
        Assert.Contains("Contact Type of Mary Walsh", question);
        Assert.Contains($@"<option value=""{owner}"" selected=""selected"">Shop owner</option>", question);

        await SetAsync($"{buyer}");
        string changed = await ReadAsync(browser, page);
        Assert.Contains("Mary Walsh now has the Contact Type Shop buyer at every location", changed);
        Assert.Contains("Mary Walsh · Shop buyer", changed);

        await ArchiveAsync(DirectoryTypeKind.Contacts, buyer);
        Assert.Contains(
            $@"<option value=""{buyer}"" selected=""selected"">Shop buyer (archived)</option>",
            await ReadAsync(browser, $"{page}?typingId={mary}"));
        await SetAsync("");
        Assert.Contains("Mary Walsh has no Contact Type now.", await ReadAsync(browser, page));

        string late = await PostPageAsync(browser, $"{page}?handler=SetType", html,
            ("ContactId", $"{mary}"), ("TypeId", $"{buyer}"));
        Assert.Contains("Someone else has just archived or deleted that Contact Type", late);
        Assert.Contains("Contact Type of Mary Walsh", late);
        string refused = await PostPageAsync(browser, $"{page}?handler=Add", html,
            ("Name", "John Byrne"), ("TypeId", $"{buyer}"));
        Assert.Contains("This Contact Type was archived or deleted. Choose another.", refused);
        Assert.Contains(@"value=""John Byrne""", refused);

        // What cannot be read is not taken for none.
        await AssertStatusAsync(HttpStatusCode.BadRequest, PostAsync(
            browser, $"{page}?handler=SetType", html, ("ContactId", $"{mary}"), ("TypeId", "many")));

        Task SetAsync(string type) => AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, $"{page}?handler=SetType", html, ("ContactId", $"{mary}"), ("TypeId", type)));
    }

    [Theory]
    [InlineData(StaffRoles.Rep)]
    [InlineData(StaffRoles.Manager)]
    [InlineData("SysAdmin")]
    public async Task Should_RefuseEveryRequest_When_CallerIsNotHeadOffice(string role)
    {
        StaffSite.Account account = site.CreateAccount([role]);
        using HttpClient browser = site.Browser(account), api = site.Api(account);

        await AssertStatusAsync(
            HttpStatusCode.Forbidden,
            api.PutAsJsonAsync($"{HeadOfficeApi}/customers/1/locations/1/contacts/1/type", new { }));
        foreach (string list in new[] { "location-types", "contact-types" })
        {
            string path = $"{HeadOfficeApi}/{list}";
            await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync($"/head-office/{list}"));
            await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(path));
            await AssertStatusAsync(HttpStatusCode.Forbidden, api.PostAsJsonAsync(path, new { name = "Refused" }));
            await AssertStatusAsync(
                HttpStatusCode.Forbidden, api.PutAsJsonAsync($"{path}/1/archived", new { isArchived = true }));
            await AssertStatusAsync(HttpStatusCode.Forbidden, api.DeleteAsync($"{path}/1"));
        }
    }

    private static string PageOf(int customer, int location) =>
        $"/head-office/customers/{customer}/locations/{location}";

    private Task<int> AddTypeAsync(DirectoryTypeKind kind, string name) => RunAsync(async services =>
        (await services.GetRequiredService<DirectoryTypeStore>().AddAsync(kind, name))!.Id);

    private Task ArchiveAsync(DirectoryTypeKind kind, int type) => RunAsync(services =>
        services.GetRequiredService<DirectoryTypeStore>().SetArchivedAsync(kind, type, true));

    private Task<int> FindContactAsync(int customer, int location) => RunAsync(async services =>
        Assert.Single((await services.GetRequiredService<ContactStore>().FindLocationAsync(customer, location))!
            .Contacts).Id);

    private async Task UseAsync(DirectoryTypeKind kind, int customer, int location, int type)
    {
        if (kind == DirectoryTypeKind.Contacts)
            Assert.Equal(AddContactStatus.Added, (await RunAsync(services => services
                .GetRequiredService<ContactStore>().AddAsync(customer, location, "Mary Walsh", type))).Status);
        else
            Assert.Equal(SetLocationSetupStatus.Saved, await RunAsync(services => services
                .GetRequiredService<LocationSetupStore>().SetAsync(
                    customer, location, new LocationSetup(type, [], null), new LocationSetup(null, [], null))));
    }

    /// <summary>Adds a customer with one location, in a town and region of its own.</summary>
    private Task<(int Customer, int Location)> AddLocationAsync(string customer) => RunAsync(async services =>
    {
        var geography = services.GetRequiredService<GeographyStore>();
        int region = (await geography.AddAsync($"{customer} region", null, null)).Place!.Id;
        int county = (await geography.AddAsync("County", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Town", region, county)).Place!.Id;
        var customers = services.GetRequiredService<CustomerStore>();
        int id = (await customers.AddAsync(customer))!.Id;
        return (id, (await customers.AddLocationAsync(id, $"{customer} shop", town)).Location!.Id);
    });

    private async Task<T> RunAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }
}
