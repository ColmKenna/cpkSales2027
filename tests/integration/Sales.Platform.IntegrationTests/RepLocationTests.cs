using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class RepLocationTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Page = "/rep/locations";
    private const string Endpoint = "/api/v1/staff/rep/locations";

    [Fact]
    public async Task Should_FindOpenAndLoseTheLocation_When_ItIsAssignedAndThenReassigned()
    {
        StaffSite.Account colm = site.CreateAccount(["Field Salesperson"]);
        StaffSite.Account aoife = site.CreateAccount(["Field Salesperson"]);
        PlaceKey shop = await AddLocationAsync();
        await AssignAsync(shop, colm.Subject);
        int order = await RecordOrderAsync(shop, colm.Subject);
        string hubPath = $"{Page}/{shop.Id}";
        using HttpClient browser = site.Browser(colm);

        Assert.Contains($@"href=""{Page}""", await ReadAsync(browser, "/rep/home"));
        Assert.Contains($@"href=""{hubPath}""", await ReadAsync(browser, "/rep/home"));
        string found = await ReadAsync(browser, $"{Page}?search=murphy+rathdrum");
        Assert.Contains($@"href=""{hubPath}""", found);
        Assert.Contains("<strong>Murphy's Pharmacy</strong>", found);
        Assert.Contains(">1 Location<", found);

        string missing = await ReadAsync(browser, $"{Page}?search=Arklow");
        Assert.Contains("No assigned locations match 'Arklow'", missing);
        Assert.Contains("Only Locations that are assigned to you can be searched.", missing);

        string hub = await ReadAsync(browser, hubPath);
        Assert.Contains("<h1>Murphy's Pharmacy</h1>", hub);
        Assert.Contains("Rathdrum, Wicklow, Leinster", hub);
        Assert.Contains("Main contact: <strong>Mary Walsh</strong> (active)", hub);
        Assert.Contains($"Order {order}: <strong>Pending</strong>", hub);
        Assert.DoesNotContain("No longer assigned to you", hub);
        Assert.DoesNotContain("replacement needed", hub);
        await RetireMainContactAsync(shop);
        Assert.Contains("Mary Walsh (inactive) \u2014 replacement needed", await ReadAsync(browser, hubPath));

        using HttpClient other = site.Browser(aoife);
        await AssertStatusAsync(HttpStatusCode.NotFound, other.GetAsync(hubPath));

        await AssignAsync(shop, aoife.Subject);
        string former = await ReadAsync(browser, hubPath);
        Assert.Contains("No longer assigned to you", former);
        Assert.Contains($"Order {order}: <strong>Pending</strong>", former);
        Assert.DoesNotContain("Record Call", former);
        Assert.Contains("No Locations are assigned to you", await ReadAsync(browser, Page));
        Assert.Contains($"Order {order}: <strong>Pending</strong>", await ReadAsync(other, hubPath));
    }

    [Fact]
    public async Task Should_RefuseLocations_When_TheCallerIsNotARepOrTheSearchIsInvalid()
    {
        using HttpClient anonymous = site.Api();
        await AssertStatusAsync(HttpStatusCode.Unauthorized, anonymous.GetAsync(Endpoint));
        using HttpClient manager = site.Api(site.CreateAccount(["Sales Manager", "Head Office User"]));
        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.GetAsync(Endpoint));
        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.GetAsync($"{Endpoint}/1"));

        StaffSite.Account rep = site.CreateAccount(["Field Salesperson"]);
        using HttpClient api = site.Api(rep);
        string tooLong = new('a', 101);
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.GetAsync($"{Endpoint}?search={tooLong}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.GetAsync($"{Endpoint}?after={int.MaxValue}"));
        using HttpClient browser = site.Browser(rep);
        await AssertStatusAsync(HttpStatusCode.BadRequest, browser.GetAsync($"{Page}?search={tooLong}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{Page}/{int.MaxValue}"));
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_ContinuingAfterALocationTheRepDoesNotOwn()
    {
        StaffSite.Account colm = site.CreateAccount(["Field Salesperson"]);
        StaffSite.Account aoife = site.CreateAccount(["Field Salesperson"]);
        (PlaceKey owned, PlaceKey foreign, PlaceKey unassigned) = await AddScopedLocationsAsync();
        await AssignAsync(owned, colm.Subject);
        await AssignAsync(foreign, aoife.Subject);

        using HttpClient api = site.Api(colm);
        await AssertStatusAsync(HttpStatusCode.OK, api.GetAsync($"{Endpoint}?after={owned.Id}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.GetAsync($"{Endpoint}?after={foreign.Id}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.GetAsync($"{Endpoint}?after={unassigned.Id}"));
    }

    private async Task<(PlaceKey Owned, PlaceKey Foreign, PlaceKey Unassigned)> AddScopedLocationsAsync()
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Munster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Cork", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Kinsale", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Byrne Group"))!.Id;
        int owned = (await customers.AddLocationAsync(customer, "Byrne's Pharmacy", town)).Location!.Id;
        int foreign = (await customers.AddLocationAsync(customer, "Harbour Pharmacy", town)).Location!.Id;
        int unassigned = (await customers.AddLocationAsync(customer, "Pier Pharmacy", town)).Location!.Id;
        return (
            new PlaceKey(CoverageLevel.Location, owned),
            new PlaceKey(CoverageLevel.Location, foreign),
            new PlaceKey(CoverageLevel.Location, unassigned));
    }

    private async Task<PlaceKey> AddLocationAsync()
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int location = (await customers.AddLocationAsync(customer, "Murphy's Pharmacy", town)).Location!.Id;
        await new ContactStore(db).AddAsync(customer, location, "Mary Walsh");
        return new PlaceKey(CoverageLevel.Location, location);
    }

    private async Task RetireMainContactAsync(PlaceKey location)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        Location shop = await db.Locations.SingleAsync(l => l.Id == location.Id);
        SetContactActiveResult result = await new ContactStore(db).SetActiveAsync(
            shop.CustomerId, shop.Id, shop.MainContactId!.Value, false);
        Assert.Equal(SetContactActiveStatus.Saved, result.Status);
    }

    private async Task AssignAsync(PlaceKey place, string repId)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        CoverageStore coverage = scope.ServiceProvider.GetRequiredService<CoverageStore>();
        AssignmentImpact impact = (await coverage.PreviewAsync(place, repId))!;
        Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
            place,
            new StaffMember(repId, "Rep", null),
            "manager",
            [.. impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count))]));
    }

    // Nothing in the site records orders yet, so this one is saved directly.
    private async Task<int> RecordOrderAsync(PlaceKey location, string repId)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        var order = new LocationOrder
        {
            LocationId = location.Id,
            RepId = repId,
            State = LocationOrderState.Pending,
            CapturedAtUtc = DateTimeOffset.UtcNow
        };
        db.LocationOrders.Add(order);
        await db.SaveChangesAsync();
        return order.Id;
    }
}
