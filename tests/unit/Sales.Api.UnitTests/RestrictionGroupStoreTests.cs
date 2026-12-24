using Sales.Api.Data;
using Sales.Api.Features.Catalog;

namespace Sales.Api.UnitTests;

public sealed class RestrictionGroupStoreTests : IAsyncLifetime
{
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private RestrictionGroupStore _groups = null!;
    private ProductStore _products = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _groups = new RestrictionGroupStore(_db);
        _products = new ProductStore(_db, TimeProvider.System);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_ListByNameWithProductCounts_When_SomeGroupsAreUsed()
    {
        int pharmacy = await AddGroupAsync("pharmacy-only");
        int adults = await AddGroupAsync("Adults");
        await _products.SetRestrictionGroupAsync(SampleCatalog.StarterPackId, pharmacy);
        await _products.SetRestrictionGroupAsync(await AddProductAsync(), pharmacy);

        Assert.Equal(
            [
                new RestrictionGroupSummary(adults, "Adults", false, 0, 0),
                new RestrictionGroupSummary(pharmacy, "pharmacy-only", false, 2, 0)
            ],
            await _groups.ListAsync());
    }

    [Fact]
    public async Task Should_RefuseTheName_When_AnArchivedGroupHasIt()
    {
        await _groups.SetArchivedAsync(await AddGroupAsync("Pharmacy-only"), true);

        Assert.Null(await _groups.AddAsync("PHARMACY-ONLY"));
    }

    [Fact]
    public async Task Should_DeleteOnlyUnusedGroups()
    {
        int unused = await AddGroupAsync("Unused");
        int used = await AddGroupAsync("Used");
        await _products.SetRestrictionGroupAsync(SampleCatalog.StarterPackId, used);

        Assert.Equal(DeleteRestrictionGroupStatus.InUse, (await _groups.DeleteAsync(used)).Status);
        Assert.Equal(DeleteRestrictionGroupStatus.Deleted, (await _groups.DeleteAsync(unused)).Status);
        Assert.Equal(DeleteRestrictionGroupStatus.NotFound, (await _groups.DeleteAsync(unused)).Status);

        Assert.Equal(used, Assert.Single(await _groups.ListAsync()).Id);
    }

    [Fact]
    public async Task Should_KeepTheGroup_When_AProductJoinsWhileItIsDeleted()
    {
        int group = await AddGroupAsync("Contested");
        await using OrderingDbContext db = _database.CreateContext(new BeforeSaveInterceptor(
            () => _products.SetRestrictionGroupAsync(SampleCatalog.StarterPackId, group)));

        DeleteRestrictionGroupResult result = await new RestrictionGroupStore(db).DeleteAsync(group);

        Assert.Equal(DeleteRestrictionGroupStatus.InUse, result.Status);
        Assert.Equal(1, Assert.Single(await _groups.ListAsync()).ProductCount);
    }

    [Fact]
    public async Task Should_KeepProductsButTakeNoNewOnes_When_Archived()
    {
        int group = await AddGroupAsync("Pharmacy-only");
        Guid other = await AddProductAsync();
        await _products.SetRestrictionGroupAsync(SampleCatalog.StarterPackId, group);

        RestrictionGroupSummary? archived = await _groups.SetArchivedAsync(group, true);

        Assert.Equal(new RestrictionGroupSummary(group, "Pharmacy-only", true, 1, 0), archived);
        Assert.Equal(
            SetRestrictionGroupStatus.GroupNotAvailable, await _products.SetRestrictionGroupAsync(other, group));
        // Saving the form again without changing the group is not a new use of it.
        Assert.Equal(
            SetRestrictionGroupStatus.Set,
            await _products.SetRestrictionGroupAsync(SampleCatalog.StarterPackId, group));
        Assert.Equal(new RestrictionGroupSummary(group, "Pharmacy-only", false, 1, 0), await _groups.SetArchivedAsync(group, false));
        Assert.Equal(SetRestrictionGroupStatus.Set, await _products.SetRestrictionGroupAsync(other, group));
    }

    [Fact]
    public async Task Should_TakeAProductOutOfItsGroup_When_NoneIsChosen()
    {
        int group = await AddGroupAsync("Pharmacy-only");
        await _products.SetRestrictionGroupAsync(SampleCatalog.StarterPackId, group);
        Assert.Equal(group, (await _products.FindAsync(SampleCatalog.StarterPackId))!.RestrictionGroupId);

        await _products.SetRestrictionGroupAsync(SampleCatalog.StarterPackId, null);

        Assert.Null((await _products.FindAsync(SampleCatalog.StarterPackId))!.RestrictionGroupId);
    }

    [Fact]
    public async Task Should_ReportWhatIsMissing_When_IdsAreUnknown()
    {
        int group = await AddGroupAsync("Pharmacy-only");

        Assert.Null(await _groups.SetArchivedAsync(999999, true));
        Assert.Equal(
            SetRestrictionGroupStatus.ProductNotFound, await _products.SetRestrictionGroupAsync(Guid.NewGuid(), group));
        Assert.Equal(
            SetRestrictionGroupStatus.GroupNotAvailable,
            await _products.SetRestrictionGroupAsync(SampleCatalog.StarterPackId, 999999));
    }

    private async Task<int> AddGroupAsync(string name) => (await _groups.AddAsync(name))!.Id;

    private async Task<Guid> AddProductAsync() =>
        (await new CatalogStore(_db, TimeProvider.System).TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
}
