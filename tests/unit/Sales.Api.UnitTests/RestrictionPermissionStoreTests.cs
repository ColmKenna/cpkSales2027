using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class RestrictionPermissionStoreTests : IAsyncLifetime
{
    private const string Colm = "colm";
    private const string Aoife = "aoife";

    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private RestrictionGroupStore _groups = null!;
    private RestrictionPermissionStore _permissions = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _groups = new RestrictionGroupStore(_db);
        _permissions = new RestrictionPermissionStore(_db);
        var reps = new RepStore(_db);
        await reps.SaveAsync(new StaffMember(Colm, "Colm", null));
        await reps.SaveAsync(new StaffMember(Aoife, "Aoife", null));
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_GrantAndRemoveForOneRepOnly()
    {
        int pharmacy = await AddGroupAsync("Pharmacy-only");
        int adults = await AddGroupAsync("Adults");
        await _permissions.GrantAsync(Aoife, pharmacy);

        Assert.Equal(new GrantPermissionResult(GrantPermissionStatus.Granted, "Pharmacy-only"),
            await _permissions.GrantAsync(Colm, pharmacy));
        await _permissions.GrantAsync(Colm, pharmacy);
        Assert.Equal(
            [
                new GroupPermission(adults, "Adults", false, null),
                new GroupPermission(pharmacy, "Pharmacy-only", false, true)
            ],
            await _permissions.ListForRepAsync(Colm));

        Assert.Equal("Pharmacy-only", await _permissions.RemoveAsync(Colm, pharmacy));
        Assert.Equal("Pharmacy-only", await _permissions.RemoveAsync(Colm, pharmacy));
        ILookup<string, string> active = await _permissions.ListActiveAsync();
        Assert.Empty(active[Colm]);
        Assert.Equal(["Pharmacy-only"], active[Aoife]);
    }

    [Fact]
    public async Task Should_KeepPermissionsInactiveUntilGrantedAgain_When_TheGroupIsArchivedAndRestored()
    {
        int group = await AddGroupAsync("Pharmacy-only");
        int other = await AddGroupAsync("Adults");
        await _permissions.GrantAsync(Colm, group);
        await _permissions.GrantAsync(Colm, other);

        await _groups.SetArchivedAsync(group, true);
        Assert.Equal(new GroupPermission(group, "Pharmacy-only", true, false), await FindAsync(Colm, group));
        Assert.Null(await FindAsync(Aoife, group));
        Assert.Equal(["Adults"], (await _permissions.ListActiveAsync())[Colm]);
        Assert.Equal(GrantPermissionStatus.GroupArchived, (await _permissions.GrantAsync(Colm, group)).Status);

        await _groups.SetArchivedAsync(group, false);
        Assert.Equal(new GroupPermission(group, "Pharmacy-only", false, false), await FindAsync(Colm, group));
        Assert.Equal(["Adults"], (await _permissions.ListActiveAsync())[Colm]);

        await _permissions.GrantAsync(Colm, group);
        // Un-archiving a group that is active already must not touch permissions that count now.
        await _groups.SetArchivedAsync(group, false);
        Assert.Equal(["Adults", "Pharmacy-only"], (await _permissions.ListActiveAsync())[Colm]);
    }

    [Fact]
    public async Task Should_CountPermissionsAsUse_When_DeletingAGroup()
    {
        int group = await AddGroupAsync("Pharmacy-only");
        await _permissions.GrantAsync(Colm, group);
        // Another request has its own context, so the foreign key is what refuses the delete.
        await using OrderingDbContext db = _database.CreateContext();
        var groups = new RestrictionGroupStore(db);

        Assert.Equal(DeleteRestrictionGroupStatus.InUse, (await groups.DeleteAsync(group)).Status);
        Assert.Equal(
            new RestrictionGroupSummary(group, "Pharmacy-only", false, 0, 1), Assert.Single(await _groups.ListAsync()));

        await _permissions.RemoveAsync(Colm, group);
        Assert.Equal(DeleteRestrictionGroupStatus.Deleted, (await groups.DeleteAsync(group)).Status);
    }

    [Fact]
    public async Task Should_ReportTheOutcome_When_AnotherRequestSavesFirst()
    {
        int granted = await AddGroupAsync("Granted");
        int deleted = await AddGroupAsync("Deleted");
        await using OrderingDbContext afterGrant = _database.CreateContext(
            new BeforeSaveInterceptor(() => _permissions.GrantAsync(Colm, granted)));
        await using OrderingDbContext afterDelete = _database.CreateContext(
            new BeforeSaveInterceptor(() => _groups.DeleteAsync(deleted)));

        Assert.Equal(GrantPermissionStatus.Granted,
            (await new RestrictionPermissionStore(afterGrant).GrantAsync(Colm, granted)).Status);
        Assert.Equal(GrantPermissionStatus.GroupNotFound,
            (await new RestrictionPermissionStore(afterDelete).GrantAsync(Colm, deleted)).Status);
        Assert.Equal(["Granted"], (await _permissions.ListActiveAsync())[Colm]);
    }

    [Fact]
    public async Task Should_CountOnlyTheRepsDraftLinesInTheGroup()
    {
        int pharmacy = await AddGroupAsync("Pharmacy-only");
        int adults = await AddGroupAsync("Adults");
        await _permissions.GrantAsync(Colm, pharmacy);
        Guid codeine = await AddProductAsync("COD-1", pharmacy);
        Guid syrup = await AddProductAsync("SYR-1", pharmacy);
        Guid razors = await AddProductAsync("RAZ-1", adults);
        Guid gauze = await AddProductAsync("GAU-1", null);
        int shop = await AddLocationAsync();
        AddOrder(Colm, LocationOrderState.Draft, codeine, syrup, razors, gauze);
        AddOrder(Colm, LocationOrderState.Draft, codeine);
        AddOrder(Colm, LocationOrderState.Pending, codeine);
        AddOrder(Colm, LocationOrderState.Accepted, codeine);
        AddOrder(Colm, LocationOrderState.Cancelled, codeine);
        AddOrder(Aoife, LocationOrderState.Draft, syrup);
        await _db.SaveChangesAsync();

        Assert.Equal(new GroupPermission(pharmacy, "Pharmacy-only", false, true, 3), await FindAsync(Colm, pharmacy));
        Assert.Equal(new GroupPermission(adults, "Adults", false, null, 1), await FindAsync(Colm, adults));
        Assert.Equal(new GroupPermission(pharmacy, "Pharmacy-only", false, null, 1), await FindAsync(Aoife, pharmacy));

        void AddOrder(string repId, LocationOrderState state, params Guid[] products) =>
            _db.LocationOrders.Add(new LocationOrder
            {
                LocationId = shop,
                RepId = repId,
                State = state,
                CapturedAtUtc = DateTimeOffset.UtcNow,
                Lines = [.. products.Select(product => new LocationOrderLine { ProductId = product, Quantity = 2 })]
            });
    }

    [Fact]
    public async Task Should_ReportAMissingGroup_When_TheIdIsUnknown()
    {
        Assert.Equal(GrantPermissionStatus.GroupNotFound, (await _permissions.GrantAsync(Colm, 999999)).Status);
        Assert.Null(await _permissions.RemoveAsync(Colm, 999999));
    }

    private async Task<int> AddGroupAsync(string name) => (await _groups.AddAsync(name))!.Id;

    private async Task<Guid> AddProductAsync(string sku, int? groupId)
    {
        Guid product = (await new CatalogStore(_db, TimeProvider.System).TryAddAsync(sku, sku, 1m)).Item!.Id;
        await new ProductStore(_db, TimeProvider.System).SetRestrictionGroupAsync(product, groupId);
        return product;
    }

    private async Task<int> AddLocationAsync()
    {
        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        return (await customers.AddLocationAsync(customer, "Murphy's Pharmacy", town)).Location!.Id;
    }

    private async Task<GroupPermission?> FindAsync(string repId, int groupId) =>
        (await _permissions.ListForRepAsync(repId)).SingleOrDefault(group => group.Id == groupId);
}
