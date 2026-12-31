using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class TownMoveTests(StaffSite site) : IClassFixture<StaffSite>
{
    private sealed record Setup(
        int Region, int Wicklow, int Wexford, int Arklow, int Customer, int Shop, StaffSite.Account Colm);

    [GeneratedRegex(@"name=""(CountyId|Agreed\.\w+)""(?: value=""([^""]*)"")?")]
    private static partial Regex HiddenField();

    [Fact]
    public async Task Should_ShowTheImpactBeforeMovingTheTown_When_TheCountiesHaveDifferentReps()
    {
        Setup setup = await AddAsync(locations: 23);
        using HttpClient office = Office();
        string town = $"/head-office/geography/towns/{setup.Arklow}";
        Assert.Contains($@"href=""{town}/move""", await ReadAsync(office, town));
        Assert.Contains($@"<option value=""{setup.Wexford}"">Wexford</option>", await ReadAsync(office, $"{town}/move"));

        string preview = await ReadAsync(office, $"{town}/move?countyId={setup.Wexford}");
        Assert.Contains("23 Locations move to Wexford", preview);
        Assert.Contains("Primary Rep changes from Colm to Brian", preview);
        Assert.Contains(">Wicklow</a>", await ReadAsync(office, town));

        using HttpResponseMessage moved = await ConfirmAsync(office, town, preview);
        Assert.Equal(HttpStatusCode.Redirect, moved.StatusCode);
        string saved = await ReadAsync(office, moved.Headers.Location!.OriginalString);
        Assert.Contains("Moved Arklow to Wexford.", saved);
        Assert.Contains(">Wexford</a>", saved);

        using HttpClient manager = site.Browser(site.CreateAccount(["Sales Manager"]));
        string coverage = await ReadAsync(manager, $"/manager/territories/location/{setup.Shop}/coverage");
        Assert.Contains("Effective owner: <strong>Brian (via Wexford)</strong>", coverage);
        Assert.Contains("Arklow moved from Wicklow to Wexford on", coverage);

        // The rep who had it keeps read-only access, as after any other change of owner.
        using HttpClient colm = site.Browser(setup.Colm);
        Assert.Contains("No longer assigned to you", await ReadAsync(colm, $"/rep/locations/{setup.Shop}"));
    }

    [Fact]
    public async Task Should_MoveNothingAndShowTheNewImpact_When_LocationsChangedAfterThePreview()
    {
        Setup setup = await AddAsync(locations: 1);
        using HttpClient office = Office();
        string town = $"/head-office/geography/towns/{setup.Arklow}";
        string preview = await ReadAsync(office, $"{town}/move?countyId={setup.Wexford}");
        Assert.Contains("1 Location moves to Wexford", preview);
        await site.WithDbAsync(db => new CustomerStore(db).AddLocationAsync(setup.Customer, "Late", setup.Arklow));

        using HttpResponseMessage refused = await ConfirmAsync(office, town, preview);
        string html = WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains("so nothing was moved", html);
        Assert.Contains("2 Locations move to Wexford", html);
        Assert.Contains(">Wicklow</a>", await ReadAsync(office, town));
    }

    [Fact]
    public async Task Should_OfferArchiveInsteadOfDelete_When_TheTownHasLocations()
    {
        Setup setup = await AddAsync(locations: 1);
        using HttpClient office = Office();
        string town = $"/head-office/geography/towns/{setup.Arklow}";
        Assert.DoesNotContain("Delete", await ReadAsync(office, town));
        string question = await ReadAsync(office, $"{town}?confirm=true");
        Assert.Contains("Archive Arklow?", question);
        Assert.DoesNotContain("Delete", question);

        using HttpResponseMessage refused = await PostAsync(office, $"{town}?handler=Delete", question);
        Assert.Contains("so it was not deleted", WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync()));
        string customer = $"/head-office/customers/{setup.Customer}";
        string open = await ReadAsync(office, $"{customer}?town=Arklow");
        using HttpResponseMessage archived = await PostAsync(office, $"{town}?handler=Archive", question);
        Assert.Equal(HttpStatusCode.Redirect, archived.StatusCode);

        string page = await ReadAsync(office, town);
        Assert.Contains("Archived Arklow.", page);
        Assert.Contains("Un-archive", page);
        Assert.Contains("Arklow (archived)", await ReadAsync(
            office, $"/head-office/geography?regionId={setup.Region}&countyId={setup.Wicklow}"));
        Assert.DoesNotContain($@"<option value=""{setup.Arklow}""", await ReadAsync(office, $"{customer}?town=Arklow"));
        Assert.Contains("Shop 00", await ReadAsync(office, customer));

        // The form was open since before the town was archived.
        Assert.Contains($@"<option value=""{setup.Arklow}""", open);
        Assert.Contains("This town can't take new locations any more", await PostPageAsync(
            office, $"{customer}?town=Arklow", open, ("TownId", $"{setup.Arklow}"), ("Name", "New shop")));

        using HttpResponseMessage active = await PostAsync(office, $"{town}?handler=Unarchive", page);
        Assert.Contains("Arklow is active again.", await ReadAsync(office, active.Headers.Location!.OriginalString));
        Assert.Contains($@"<option value=""{setup.Arklow}""", await ReadAsync(office, $"{customer}?town=Arklow"));
    }

    [Fact]
    public async Task Should_SayWhyTheLocationWasNotAdded_When_TheArchivedTownWasTheOnlyMatch()
    {
        string name = $"Arklow {Guid.NewGuid():N}";
        Setup setup = await AddAsync(locations: 1, name);
        using HttpClient office = Office();
        string town = $"/head-office/geography/towns/{setup.Arklow}";
        string customer = $"/head-office/customers/{setup.Customer}?town={Uri.EscapeDataString(name)}";
        const string problem = "This town can't take new locations any more. Choose another.";

        string open = await ReadAsync(office, customer);
        using HttpResponseMessage archived = await PostAsync(
            office, $"{town}?handler=Archive", await ReadAsync(office, $"{town}?confirm=true"));
        Assert.Equal(HttpStatusCode.Redirect, archived.StatusCode);

        string page = await PostPageAsync(office, customer, open, ("TownId", $"{setup.Arklow}"), ("Name", "New shop"));
        Assert.Contains($@"role=""alert"">{problem}<", page);
        Assert.Contains("No active town starts with", page);
        // A search that finds nothing has no problem to report.
        Assert.DoesNotContain(problem, await ReadAsync(office, customer));
    }

    [Fact]
    public async Task Should_AskThenDelete_When_NothingDependsOnTheTown()
    {
        Setup setup = await AddAsync(locations: 0);
        using HttpClient office = Office();
        string town = $"/head-office/geography/towns/{setup.Arklow}";
        string question = await ReadAsync(office, $"{town}?confirm=true");
        Assert.Contains("Delete Arklow?", question);

        using HttpResponseMessage deleted = await PostAsync(office, $"{town}?handler=Delete", question);

        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
        string list = await ReadAsync(office, deleted.Headers.Location!.OriginalString);
        Assert.Contains("Deleted Arklow.", list);
        Assert.Contains("Towns in Wicklow", list);
        await AssertStatusAsync(HttpStatusCode.NotFound, office.GetAsync(town));
    }

    [Fact]
    public async Task Should_RefuseUnusableRequests_When_CallingTheApi()
    {
        Setup setup = await AddAsync(locations: 0);
        string town = $"/api/v1/staff/head-office/geography/towns/{setup.Arklow}";
        var agreed = new { fromCountyId = setup.Wicklow, locations = 0, following = 0 };
        using HttpClient office = site.Api(site.CreateAccount(["Head Office User"]));
        using HttpClient manager = site.Api(site.CreateAccount(["Sales Manager"]));

        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.GetAsync($"{town}/move"));
        await AssertStatusAsync(
            HttpStatusCode.Forbidden, manager.PutAsJsonAsync($"{town}/county", new { countyId = setup.Wexford, agreed }));
        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.DeleteAsync(town));
        await AssertStatusAsync(HttpStatusCode.NotFound, office.GetAsync($"{town}/move?countyId={int.MaxValue}"));
        await AssertStatusAsync(
            HttpStatusCode.BadRequest, office.PutAsJsonAsync($"{town}/county", new { countyId = setup.Wexford }));
        await AssertStatusAsync(
            HttpStatusCode.NotFound, office.PutAsJsonAsync($"{town}/county", new { countyId = int.MaxValue, agreed }));
        await AssertStatusAsync(
            HttpStatusCode.Conflict, office.PutAsJsonAsync($"{town}/county", new { countyId = setup.Wexford, agreed }));
    }

    private HttpClient Office() => site.Browser(site.CreateAccount(["Head Office User"]));

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient office, string town, string html) =>
        PostAsync(office, $"{town}/move", html,
            [.. HiddenField().Matches(html).Select(field => (field.Groups[1].Value, field.Groups[2].Value))]);

    /// <summary>Adds a town in Wicklow, which is Colm's, beside Wexford, which is Brian's.</summary>
    private async Task<Setup> AddAsync(int locations, string town = "Arklow")
    {
        StaffSite.Account colm = site.CreateAccount(["Field Salesperson"]);
        StaffSite.Account brian = site.CreateAccount(["Field Salesperson"]);
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        CoverageStore coverage = scope.ServiceProvider.GetRequiredService<CoverageStore>();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync($"Leinster {Guid.NewGuid():N}", null, null)).Place!.Id;
        int wicklow = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int wexford = (await geography.AddAsync("Wexford", region, null)).Place!.Id;
        int arklow = (await geography.AddAsync(town, region, wicklow)).Place!.Id;
        await AssignAsync(wicklow, new StaffMember(colm.Subject, "Colm", null));
        await AssignAsync(wexford, new StaffMember(brian.Subject, "Brian", null));

        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync($"Murphy {Guid.NewGuid():N}"))!.Id;
        int shop = 0;
        for (int i = 0; i < locations; i++)
            shop = (await customers.AddLocationAsync(customer, $"Shop {i:D2}", arklow)).Location!.Id;
        return new Setup(region, wicklow, wexford, arklow, customer, shop, colm);

        async Task AssignAsync(int county, StaffMember rep) => Assert.Equal(
            AssignStatus.Assigned,
            await coverage.AssignAsync(new PlaceKey(CoverageLevel.County, county), rep, "manager", []));
    }
}
