using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features;
using Sales.Api.Features.Directory;

namespace Sales.Api.UnitTests;

public sealed class CustomerStoreTests : IAsyncLifetime
{
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CustomerStore _store = null!;
    private int _regionId;
    private int _countyId;
    private TownSummary _rathdrum = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _store = new CustomerStore(_db);
        _regionId = await AddPlaceAsync("Leinster");
        _countyId = await AddPlaceAsync("Wicklow", _regionId);
        _rathdrum = await AddTownAsync("Rathdrum");
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_ReadLocationWithItsTownCountyAndRegion_When_AddedToACustomer()
    {
        CustomerSummary customer = await AddCustomerAsync("Murphy Group");

        AddLocationResult added = await _store.AddLocationAsync(customer.Id, "Murphy's Pharmacy", _rathdrum.Id);

        await using OrderingDbContext other = _database.CreateContext();
        CustomerDetails? details = await new CustomerStore(other).FindAsync(customer.Id, null);
        Assert.Equal(AddLocationStatus.Added, added.Status);
        Assert.Equal(customer, details!.Customer);
        Assert.Equal(added.Location, Assert.Single(details.Locations));
        Assert.Equal("Murphy's Pharmacy", added.Location!.Name);
        Assert.Equal(new TownSummary(_rathdrum.Id, "Rathdrum", "Wicklow", "Leinster"), added.Location.Town);
        Assert.Null(details.Next);
    }

    [Fact]
    public async Task Should_RefuseCustomer_When_NameDiffersOnlyByCase()
    {
        await AddCustomerAsync("Murphy Group");

        Assert.Null(await _store.AddAsync("MURPHY GROUP"));
        Assert.Single((await _store.ListAsync(null)).Items);
    }

    [Fact]
    public async Task Should_RefuseLocationNameOnlyWithinOneCustomerAndTown_When_CaseDiffers()
    {
        CustomerSummary murphy = await AddCustomerAsync("Murphy Group");
        CustomerSummary byrne = await AddCustomerAsync("Byrne Group");
        TownSummary arklow = await AddTownAsync("Arklow");
        await _store.AddLocationAsync(murphy.Id, "Pharmacy", _rathdrum.Id);

        AddLocationResult duplicate = await _store.AddLocationAsync(murphy.Id, "PHARMACY", _rathdrum.Id);
        AddLocationResult otherTown = await _store.AddLocationAsync(murphy.Id, "Pharmacy", arklow.Id);
        AddLocationResult otherCustomer = await _store.AddLocationAsync(byrne.Id, "Pharmacy", _rathdrum.Id);

        Assert.Equal(new AddLocationResult(AddLocationStatus.DuplicateName), duplicate);
        Assert.Equal(AddLocationStatus.Added, otherTown.Status);
        Assert.Equal(AddLocationStatus.Added, otherCustomer.Status);
    }

    [Fact]
    public async Task Should_SaveNothing_When_CustomerOrTownDoesNotExist()
    {
        CustomerSummary customer = await AddCustomerAsync("Murphy Group");

        AddLocationResult noCustomer = await _store.AddLocationAsync(customer.Id + 100, "Pharmacy", _rathdrum.Id);
        AddLocationResult noTown = await _store.AddLocationAsync(customer.Id, "Pharmacy", _rathdrum.Id + 100);

        Assert.Equal(AddLocationStatus.CustomerNotFound, noCustomer.Status);
        Assert.Equal(AddLocationStatus.TownNotFound, noTown.Status);
        Assert.Equal(0, await _db.Locations.CountAsync());
        Assert.Null(await _store.FindAsync(customer.Id + 100, null));
    }

    [Fact]
    public async Task Should_ReportDuplicateAndKeepNoPendingInsert_When_AnotherRequestSavesFirst()
    {
        CustomerSummary customer = await AddCustomerAsync("Murphy Group");
        await using OrderingDbContext db = _database.CreateContext(new BeforeSaveInterceptor(async () =>
        {
            await using OrderingDbContext other = _database.CreateContext();
            var first = new CustomerStore(other);
            await first.AddAsync("Byrne Group");
            await first.AddLocationAsync(customer.Id, "Pharmacy", _rathdrum.Id);
        }));
        var store = new CustomerStore(db);

        Assert.Null(await store.AddAsync("Byrne Group"));
        Assert.Equal(
            AddLocationStatus.DuplicateName,
            (await store.AddLocationAsync(customer.Id, "Pharmacy", _rathdrum.Id)).Status);

        Assert.False(db.ChangeTracker.HasChanges());
        Assert.Equal(2, await _db.Customers.CountAsync());
        Assert.Equal(1, await _db.Locations.CountAsync());
    }

    [Fact]
    public async Task Should_ListEveryCustomerOnceByName_When_FollowingPages()
    {
        string[] names = [.. Enumerable.Range(0, CursorPagination.DefaultPageLimit + 1).Select(i => $"Customer {i:D2}")];
        foreach (string name in names.Reverse())
            await AddCustomerAsync(name);

        CustomerList first = await _store.ListAsync(null);
        CustomerList second = await _store.ListAsync(first.Next);

        Assert.Equal(CursorPagination.DefaultPageLimit, first.Items.Count);
        Assert.Equal(names, first.Items.Concat(second.Items).Select(customer => customer.Name));
        Assert.Null(second.Next);
    }

    [Fact]
    public async Task Should_ListEveryBranchOnceByTown_When_BranchesShareOneName()
    {
        CustomerSummary customer = await AddCustomerAsync("Murphy Group");
        int kildareId = await AddPlaceAsync("Kildare", _regionId);
        List<TownSummary> towns = [];
        for (int i = 0; i < CursorPagination.DefaultPageLimit; i++)
            towns.Add(await AddTownAsync($"Town {i:D2}"));

        // The page ends between two towns that also share a name, so only the id tells the branches apart.
        towns.Add(new TownSummary(await AddPlaceAsync("Town 49", _regionId, kildareId), "Town 49", "Kildare", "Leinster"));
        foreach (TownSummary town in towns.Take(49).Reverse().Concat(towns.Skip(49)))
            await _store.AddLocationAsync(customer.Id, "Pharmacy", town.Id);

        CustomerDetails first = (await _store.FindAsync(customer.Id, null))!;
        CustomerDetails second = (await _store.FindAsync(customer.Id, first.Next))!;

        Assert.Equal(CursorPagination.DefaultPageLimit, first.Locations.Count);
        Assert.Equal(towns, first.Locations.Concat(second.Locations).Select(location => location.Town));
        Assert.Null(second.Next);
    }

    [Fact]
    public async Task Should_FindNothing_When_ContinuingAfterAnotherCustomersLocation()
    {
        CustomerSummary murphy = await AddCustomerAsync("Murphy Group");
        CustomerSummary byrne = await AddCustomerAsync("Byrne Group");
        AddLocationResult location = await _store.AddLocationAsync(byrne.Id, "Pharmacy", _rathdrum.Id);

        Assert.Null(await _store.FindAsync(murphy.Id, location.Location!.Id));
    }

    private async Task<CustomerSummary> AddCustomerAsync(string name)
    {
        CustomerSummary? customer = await _store.AddAsync(name);
        Assert.NotNull(customer);
        return customer;
    }

    private async Task<TownSummary> AddTownAsync(string name) =>
        new(await AddPlaceAsync(name, _regionId, _countyId), name, "Wicklow", "Leinster");

    private async Task<int> AddPlaceAsync(string name, int? regionId = null, int? countyId = null)
    {
        AddPlaceResult result = await new GeographyStore(_db).AddAsync(name, regionId, countyId);
        Assert.Equal(AddPlaceStatus.Added, result.Status);
        return result.Place!.Id;
    }
}
