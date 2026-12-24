using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class ProductRangeStoreTests : IAsyncLifetime
{
    private const string Colm = "colm";
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private ProductRangeStore _ranges = null!;
    private Guid _lotion;
    private Guid _spray;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _ranges = new ProductRangeStore(_db);
        var catalog = new CatalogStore(_db, TimeProvider.System);
        _lotion = (await catalog.TryAddAsync("SUN-1", "Lotion", 12m)).Item!.Id;
        _spray = (await catalog.TryAddAsync("SUN-2", "Spray", 9m)).Item!.Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_RefuseTheName_Only_When_AnActiveRangeHasIt()
    {
        RangeSummary summer = await CreateAsync("Summer 2027", _lotion);

        Assert.Equal(
            ChangeRangeStatus.DuplicateName, (await _ranges.CreateAsync("SUMMER 2027", Set(_spray))).Status);
        Assert.Equal([summer], await _ranges.ListAsync());
        Assert.Single(await _db.RangeProducts.ToListAsync());

        await ArchiveAsync(summer.Id);
        RangeSummary again = await CreateAsync("Summer 2027", _spray);
        Assert.Equal([again], await _ranges.ListAsync());
        Assert.Null(await _ranges.FindAsync(summer.Id));
        Assert.Equal(ChangeRangeStatus.NotFound, (await _ranges.AddProductsAsync(summer.Id, Set(_spray))).Status);
    }

    [Fact]
    public async Task Should_AddOnlyWhatIsMissing_When_SomeProductsAreInTheRange()
    {
        RangeSummary summer = await CreateAsync("Summer 2027", _lotion);

        Assert.Equal(new AddedToRange(summer.Id, "Summer 2027", 1),
            (await _ranges.AddProductsAsync(summer.Id, Set(_lotion, _spray))).Range);
        Assert.Equal(0, (await _ranges.AddProductsAsync(summer.Id, Set(_lotion, _spray))).Range!.Added);
        Assert.Equal(2, (await _ranges.FindAsync(summer.Id))!.ProductCount);
    }

    [Fact]
    public async Task Should_SaveNothing_When_AProductDoesNotExist()
    {
        RangeSummary summer = await CreateAsync("Summer 2027", _lotion);
        HashSet<Guid> unknown = Set(_spray, Guid.NewGuid());

        Assert.Equal(ChangeRangeStatus.UnknownProduct, (await _ranges.CreateAsync("Winter", unknown)).Status);
        Assert.Equal(ChangeRangeStatus.UnknownProduct, (await _ranges.AddProductsAsync(summer.Id, unknown)).Status);
        Assert.Equal([summer], await _ranges.ListAsync());
    }

    [Fact]
    public async Task Should_FindProductsInAndOutsideARange_When_Searching()
    {
        RangeSummary summer = await CreateAsync("Summer 2027", _lotion);
        await CreateAsync("Core stock", _lotion, _spray);
        CategoryTree tree = await new CategoryStore(_db).LoadTreeAsync(CancellationToken.None);
        var search = new ProductSearchStore(_db);

        Assert.Equal("SUN-1", Assert.Single((await search.SearchAsync(
            new ProductSearch(InRangeId: summer.Id), null, tree)).Items).Item.Sku);
        Assert.Equal("SUN-2", Assert.Single((await search.SearchAsync(
            new ProductSearch("SUN-", NotInRangeId: summer.Id), null, tree)).Items).Item.Sku);
        ProductMatches limited = await search.SearchAsync(new ProductSearch("SUN-"), null, tree, limit: 1);
        Assert.Equal((2, "SUN-1", 1), (limited.Matching, limited.Next, limited.Items.Count));
    }

    [Fact]
    public async Task Should_ShowTheRangeToTheRep_When_ItIsActiveAndHasAProductTheyMaySee()
    {
        Guid codeine = Guid.NewGuid();
        var group = new RestrictionGroup { Name = "Pharmacy", NormalizedName = "PHARMACY" };
        _db.AddRange(group, new Rep { Id = Colm, Name = "Colm" });
        await _db.SaveChangesAsync();
        _db.CatalogItems.Add(new CatalogItem
        {
            Id = codeine, Sku = "COD-1", Name = "Codeine", UnitPrice = 1m, RestrictionGroupId = group.Id
        });
        await _db.SaveChangesAsync();
        RangeSummary summer = await CreateAsync("Summer 2027", _lotion, codeine);
        RangeSummary hidden = await CreateAsync("Pharmacy only", codeine);
        var products = new RepProductStore(_db);

        // The name of a range with only restricted products would give them away.
        Assert.Equal([new RepRange(summer.Id, "Summer 2027")], await products.ReadRangesAsync(Colm));
        Assert.Equal([_lotion], await BrowseAsync(summer.Id));
        Assert.Empty(await BrowseAsync(hidden.Id));

        await new RestrictionPermissionStore(_db).GrantAsync(Colm, group.Id);
        Assert.Equal([hidden.Id, summer.Id], (await products.ReadRangesAsync(Colm)).Select(range => range.Id));
        Assert.Equal([codeine, _lotion], await BrowseAsync(summer.Id));

        await ArchiveAsync(summer.Id);
        Assert.Equal([hidden.Id], (await products.ReadRangesAsync(Colm)).Select(range => range.Id));
        Assert.Empty(await BrowseAsync(summer.Id));

        async Task<IEnumerable<Guid>> BrowseAsync(int range) =>
            (await products.SearchAsync(Colm, null, rangeId: range)).Items.Select(item => item.Id);
    }

    private static HashSet<Guid> Set(params Guid[] ids) => [.. ids];

    private async Task<RangeSummary> CreateAsync(string name, params Guid[] products)
    {
        CreateRangeResult result = await _ranges.CreateAsync(name, Set(products));
        Assert.Equal(ChangeRangeStatus.Done, result.Status);
        Assert.Equal(products.Length, result.Range!.ProductCount);
        return result.Range;
    }

    // Nothing archives a range yet, so this changes the row directly.
    private Task ArchiveAsync(int rangeId) => _db.ProductRanges.Where(range => range.Id == rangeId)
        .ExecuteUpdateAsync(range => range.SetProperty(r => r.IsArchived, true));
}
