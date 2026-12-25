using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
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
        Assert.Equal([summer], await ListAsync());
        Assert.Single(await _db.RangeProducts.ToListAsync());

        await ArchiveAsync(summer.Id);
        RangeSummary again = await CreateAsync("Summer 2027", _spray);
        Assert.Equal([again], await ListAsync());
        Assert.Equal(summer with { IsArchived = true }, await _ranges.FindAsync(summer.Id));
        Assert.Null(await _ranges.FindAsync(-1));
        Assert.Equal(ChangeRangeStatus.NotFound, (await _ranges.AddProductsAsync(summer.Id, Set(_spray))).Status);
    }

    [Fact]
    public async Task Should_CountWhatCanBeOrdered_When_ListingRangesByStatus()
    {
        var catalog = new CatalogStore(_db, TimeProvider.System);
        Guid[] others = new Guid[4];
        for (int i = 0; i < others.Length; i++)
            others[i] = (await catalog.TryAddAsync($"SUN-1{i}", $"Other {i}", 1m)).Item!.Id;
        await MarkAsync(others[0], ProductAvailability.Unavailable);
        await MarkAsync(others[1], ProductAvailability.TemporarilyUnavailable);
        await MarkAsync(others[2], ProductAvailability.Discontinuing);
        await _db.CatalogItems.Where(item => item.Id == others[3]).ExecuteUpdateAsync(item => item
            .SetProperty(i => i.MarkedAs, ProductAvailability.RunOut)
            .SetProperty(i => i.RunOutQuantity, 0m)
            .SetProperty(i => i.RunOutSinceUtc, DateTimeOffset.UtcNow));
        RangeSummary summer = await CreateAsync("Summer 2027", [_lotion, .. others]);
        RangeSummary empty = await CreateAsync("Core stock");
        RangeSummary older = await CreateAsync("Summer 2026", _lotion, _spray);
        await ArchiveAsync(older.Id);
        RangeSummary newer = await CreateAsync("Summer 2026", _spray);
        await ArchiveAsync(newer.Id);

        Assert.Equal(
            [new RangeAvailability(empty, 0), new RangeAvailability(summer, 2)], await _ranges.ListAsync());

        // The lotion is still on sale through Summer 2027. The spray is only in archived ranges.
        Assert.Equal(
            [
                new RangeAvailability(newer with { IsArchived = true }, 0),
                new RangeAvailability(older with { IsArchived = true }, 1)
            ],
            await _ranges.ListAsync(archived: true));

        Task MarkAsync(Guid product, ProductAvailability availability) =>
            _db.CatalogItems.Where(item => item.Id == product)
                .ExecuteUpdateAsync(item => item.SetProperty(i => i.MarkedAs, availability));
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
        Assert.Equal([summer], await ListAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_LeaveTheSourceAlone_When_ARangeIsCopied(bool isArchived)
    {
        RangeSummary source = await CreateAsync("Summer 2026", _lotion, _spray);
        if (isArchived)
            await ArchiveAsync(source.Id);

        CreateRangeResult result = await _ranges.CopyAsync(source.Id, "Summer 2027");

        Assert.Equal(ChangeRangeStatus.Done, result.Status);
        RangeSummary copy = result.Range!;
        Assert.Equal(new RangeSummary(copy.Id, "Summer 2027", 2), copy);
        Assert.Equal(isArchived ? [copy] : [source, copy], await ListAsync());
        Assert.Equal(Set(_lotion, _spray), await ReadProductsAsync(copy.Id));

        // The two are separate from now on.
        await _db.RangeProducts.Where(link => link.RangeId == copy.Id && link.ProductId == _spray).ExecuteDeleteAsync();
        Assert.Equal(Set(_lotion, _spray), await ReadProductsAsync(source.Id));
        ProductRange stored = await _db.ProductRanges.AsNoTracking().SingleAsync(range => range.Id == source.Id);
        Assert.Equal(("Summer 2026", isArchived), (stored.Name, stored.IsArchived));
    }

    [Fact]
    public async Task Should_CreateNothing_When_TheCopyIsRefused()
    {
        RangeSummary source = await CreateAsync("Summer 2026", _lotion);

        Assert.Equal(ChangeRangeStatus.DuplicateName, (await _ranges.CopyAsync(source.Id, "SUMMER 2026")).Status);
        Assert.Equal(ChangeRangeStatus.NotFound, (await _ranges.CopyAsync(source.Id + 1, "Summer 2027")).Status);
        Assert.Equal([source], await ListAsync());
        Assert.Single(await _db.RangeProducts.ToListAsync());
    }

    [Fact]
    public async Task Should_SayWhichActiveRangesHaveTheProduct_When_ListingThemForIt()
    {
        RangeSummary summer = await CreateAsync("Summer 2027", _lotion);
        RangeSummary core = await CreateAsync("Core stock", _spray);
        await ArchiveAsync((await CreateAsync("Summer 2026", _lotion)).Id);

        Assert.Equal(
            [new ProductRangeChoice(core.Id, "Core stock", false), new ProductRangeChoice(summer.Id, "Summer 2027", true)],
            await _ranges.ListForProductAsync(_lotion));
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
        var products = new RepProductStore(_db, TimeProvider.System);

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

    [Fact]
    public async Task Should_RemoveAtOnce_When_AnotherActiveRangeHasTheProduct()
    {
        RangeSummary summer = await CreateAsync("Summer 2027", _lotion, _spray);
        RangeSummary core = await CreateAsync("Core stock", _lotion);

        Assert.Equal(new RemovedFromRange(summer.Id, "Summer 2027", true, false), await RemoveAsync(summer.Id));

        Assert.Equal(Set(_spray), await ReadProductsAsync(summer.Id));
        Assert.Equal(Set(_lotion), await ReadProductsAsync(core.Id));
        Assert.Equal(ProductAvailability.Active, await ReadAvailabilityAsync());

        // Sending it again finds nothing to remove.
        Assert.Equal(new RemovedFromRange(summer.Id, "Summer 2027", false, false), await RemoveAsync(summer.Id));
    }

    [Fact]
    public async Task Should_NeedConsent_When_ItIsTheLastActiveRange()
    {
        RangeSummary summer = await CreateAsync("Summer 2027", _lotion);
        await ArchiveAsync((await CreateAsync("Summer 2026", _lotion)).Id);

        Assert.Equal(ChangeRangeStatus.WouldBecomeUnavailable,
            (await _ranges.RemoveProductAsync(summer.Id, _lotion, allowUnavailable: false)).Status);
        Assert.Equal(Set(_lotion), await ReadProductsAsync(summer.Id));
        Assert.Equal(ProductAvailability.Active, await ReadAvailabilityAsync());

        Assert.Equal(new RemovedFromRange(summer.Id, "Summer 2027", true, true),
            (await _ranges.RemoveProductAsync(summer.Id, _lotion, allowUnavailable: true)).Range);
        Assert.Equal(ProductAvailability.Unavailable, await ReadAvailabilityAsync());
    }

    [Fact]
    public async Task Should_TellAProductThatLeftItsRangesFromOneNeverInAny_When_ReadingAvailability()
    {
        Assert.Equal(ProductAvailability.Active, await ReadAvailabilityAsync());
        RangeSummary summer = await CreateAsync("Summer 2027", _lotion);
        await _ranges.RemoveProductAsync(summer.Id, _lotion, allowUnavailable: true);

        Assert.Equal(ProductAvailability.Unavailable, await ReadAvailabilityAsync());
        CategoryTree tree = await new CategoryStore(_db).LoadTreeAsync(CancellationToken.None);
        var search = new ProductSearchStore(_db);
        Assert.Equal("SUN-2", Assert.Single((await search.SearchAsync(new ProductSearch("SUN-"), null, tree)).Items).Item.Sku);
        Assert.Equal([ProductAvailability.Unavailable, ProductAvailability.Active],
            (await search.SearchAsync(new ProductSearch("SUN-", IncludeUnavailable: true), null, tree))
            .Items.Select(match => match.Availability));
        var catalog = new CatalogStore(_db, TimeProvider.System);
        Assert.Null(await catalog.FindByIdAsync(_lotion));
        Guid[] listed = [.. (await catalog.ListAsync(null)).Items.Select(item => item.Id)];
        Assert.Contains(_spray, listed);
        Assert.DoesNotContain(_lotion, listed);

        // Any active range puts it back on sale, and archiving that one takes it off again.
        Assert.Equal(1, (await _ranges.AddProductsAsync(summer.Id, Set(_lotion))).Range!.Added);
        Assert.Equal(ProductAvailability.Active, await ReadAvailabilityAsync());
        Assert.NotNull(await catalog.FindByIdAsync(_lotion));
        await ArchiveAsync(summer.Id);
        Assert.Equal(ProductAvailability.Unavailable, await ReadAvailabilityAsync());
        Assert.Equal(ChangeRangeStatus.NotFound,
            (await _ranges.RemoveProductAsync(summer.Id, _lotion, allowUnavailable: true)).Status);
    }

    [Fact]
    public async Task Should_ShowDiscontinuingOnlyWhileOnSale_When_TheProductIsMarked()
    {
        var products = new ProductStore(_db, TimeProvider.System);
        RangeSummary summer = await CreateAsync("Summer 2027", _lotion);

        Assert.Equal(MarkProductStatus.Marked, await products.MarkAsync(_lotion, ProductAvailability.Discontinuing));
        Assert.Equal(
            MarkProductStatus.NotFound, await products.MarkAsync(Guid.NewGuid(), ProductAvailability.Discontinuing));

        Assert.Equal(ProductAvailability.Discontinuing, await ReadAvailabilityAsync());
        Assert.True(Assert.Single(await new RepProductStore(_db, TimeProvider.System).ReadAsync(Colm, [_lotion])).IsOrderable);
        CategoryTree tree = await new CategoryStore(_db).LoadTreeAsync(CancellationToken.None);
        Assert.Equal([ProductAvailability.Discontinuing, ProductAvailability.Active],
            (await new ProductSearchStore(_db).SearchAsync(new ProductSearch("SUN-"), null, tree))
            .Items.Select(match => match.Availability));
        var catalog = new CatalogStore(_db, TimeProvider.System);
        Assert.Equal(ProductAvailability.Discontinuing, (await catalog.FindByIdAsync(_lotion))!.Availability);
        Assert.Equal([_lotion], (await catalog.ListAsync(null)).Items
            .Where(item => item.Availability == ProductAvailability.Discontinuing).Select(item => item.Id));

        // Leaving its last range takes it off sale, and coming back finds it still marked.
        await _ranges.RemoveProductAsync(summer.Id, _lotion, allowUnavailable: true);
        Assert.Equal(ProductAvailability.Unavailable, await ReadAvailabilityAsync());
        Assert.Equal(ProductAvailability.Discontinuing, (await products.FindAsync(_lotion))!.MarkedAs);
        await _ranges.AddProductsAsync(summer.Id, Set(_lotion));
        Assert.Equal(ProductAvailability.Discontinuing, await ReadAvailabilityAsync());

        await products.MarkAsync(_lotion, ProductAvailability.Active);
        Assert.Equal(ProductAvailability.Active, await ReadAvailabilityAsync());
    }

    [Fact]
    public async Task Should_StayUnavailableUntilBroughtBack_When_TheProductIsRetired()
    {
        var products = new ProductStore(_db, TimeProvider.System);
        var retirement = new ProductRetirementStore(_db, TimeProvider.System);
        await CreateAsync("Summer 2027", _lotion);
        RangeSummary core = await CreateAsync("Core stock", _lotion);
        await products.SetRunOutAsync(_lotion, 5m, UnitOfMeasure.Each);

        ProductRetirementPreview preview = (await retirement.PreviewAsync(_lotion)).Preview!;
        Assert.Equal(["Core stock", "Summer 2027"], preview.Ranges);
        Assert.Equal(new UnavailableProduct(_lotion, "SUN-1", "Lotion", 0, 0, 0), preview.Product);
        Assert.Equal(RetireProductStatus.Retired, await retirement.RetireAsync(_lotion));

        ProductRecord retired = (await products.FindAsync(_lotion))!;
        Assert.Equal((ProductAvailability.Unavailable, ProductAvailability.Unavailable, null),
            (retired.Availability, retired.MarkedAs, retired.RunOut));
        RepProduct seen = Assert.Single(await new RepProductStore(_db, TimeProvider.System).ReadAsync(Colm, [_lotion]));
        Assert.Equal((true, false), (seen.IsRetired, seen.IsOrderable));
        Assert.Equal(RetireProductStatus.AlreadyRetired, await retirement.RetireAsync(_lotion));
        Assert.Equal(RetireProductStatus.AlreadyRetired, (await retirement.PreviewAsync(_lotion)).Status);
        Assert.Equal(RetireProductStatus.NotFound, await retirement.RetireAsync(Guid.NewGuid()));

        // Ranges make no difference to it, so taking it out of one needs no consent.
        Assert.Equal(new RemovedFromRange(core.Id, "Core stock", true, true),
            (await _ranges.RemoveProductAsync(core.Id, _lotion, allowUnavailable: false)).Range);
        await CreateAsync("Winter 2027", _lotion);
        Assert.False(await _db.OrderableItems().AnyAsync(item => item.Id == _lotion));

        // Someone who did not see that it is retired cannot bring it back.
        Assert.Equal(MarkProductStatus.Retired, await products.MarkAsync(_lotion, ProductAvailability.Active));
        Assert.Equal(SetRunOutStatus.Retired, await products.SetRunOutAsync(_lotion, 5m, UnitOfMeasure.Each));
        Assert.Equal(MarkProductStatus.Marked,
            await products.MarkAsync(_lotion, ProductAvailability.Active, bringBack: true));
        Assert.True(await _db.OrderableItems().AnyAsync(item => item.Id == _lotion));

        // One that was never in a range can be retired too.
        Assert.Equal(RetireProductStatus.Retired, await retirement.RetireAsync(_spray));
        Assert.False(await _db.OrderableItems().AnyAsync(item => item.Id == _spray));
    }

    [Fact]
    public async Task Should_StayListedButNotOrderable_When_TheProductIsTemporarilyUnavailable()
    {
        var products = new ProductStore(_db, TimeProvider.System);
        RangeSummary summer = await CreateAsync("Summer 2027", _lotion);
        await products.SetRunOutAsync(_lotion, 5m, UnitOfMeasure.Each);
        var day = new DateOnly(2027, 10, 25);

        Assert.Equal(
            MarkProductStatus.Marked,
            await products.MarkAsync(_lotion, ProductAvailability.TemporarilyUnavailable, day));

        Assert.Equal(ProductAvailability.TemporarilyUnavailable, await ReadAvailabilityAsync());
        Assert.Null((await products.FindAsync(_lotion))!.RunOut);
        var repProducts = new RepProductStore(_db, TimeProvider.System);
        Assert.False(Assert.Single(await repProducts.ReadAsync(Colm, [_lotion])).IsOrderable);
        Assert.Contains((await repProducts.SearchAsync(Colm, null, excludeUnavailable: true)).Items, p => p.Id == _lotion);
        CategoryTree tree = await new CategoryStore(_db).LoadTreeAsync(CancellationToken.None);
        Assert.Contains((await new ProductSearchStore(_db).SearchAsync(new ProductSearch("SUN-"), null, tree)).Items,
            match => match.Item.Id == _lotion && match.Availability == ProductAvailability.TemporarilyUnavailable);

        // The day shows until it is over in Ireland, where it is already the 26th at 23:30 UTC on the 25th.
        await AssertSeenDayAsync(new DateTimeOffset(2027, 10, 25, 22, 30, 0, TimeSpan.Zero), day);
        await AssertSeenDayAsync(new DateTimeOffset(2027, 10, 25, 23, 30, 0, TimeSpan.Zero), null);

        await _ranges.RemoveProductAsync(summer.Id, _lotion, allowUnavailable: true);
        Assert.Equal(ProductAvailability.Unavailable, await ReadAvailabilityAsync());
        await _ranges.AddProductsAsync(summer.Id, Set(_lotion));
        Assert.Equal(ProductAvailability.TemporarilyUnavailable, await ReadAvailabilityAsync());

        await products.SetRunOutAsync(_lotion, 5m, UnitOfMeasure.Each);
        Assert.Null((await products.FindAsync(_lotion))!.ExpectedBack);
        await products.MarkAsync(_lotion, ProductAvailability.TemporarilyUnavailable, day);
        await products.MarkAsync(_lotion, ProductAvailability.Active);
        Assert.Equal(ProductAvailability.Active, await ReadAvailabilityAsync());
        Assert.Null((await products.FindAsync(_lotion))!.ExpectedBack);

        async Task AssertSeenDayAsync(DateTimeOffset now, DateOnly? seen)
        {
            var clock = new FakeTimeProvider(now);
            Assert.Equal(seen, Assert.Single(await new RepProductStore(_db, clock).ReadAsync(Colm, [_lotion])).ExpectedBack);
            var catalog = new CatalogStore(_db, clock);
            Assert.Equal(seen, (await catalog.FindByIdAsync(_lotion))!.ExpectedBack);
            Assert.Equal(seen, (await catalog.ListAsync(null)).Items.Single(item => item.Id == _lotion).ExpectedBack);
            Assert.Equal(new ExpectedBackDetails(day, HasPassed: seen is null),
                (await new ProductStore(_db, clock).FindAsync(_lotion))!.ExpectedBack);
        }
    }

    private async Task<RemovedFromRange?> RemoveAsync(int rangeId) =>
        (await _ranges.RemoveProductAsync(rangeId, _lotion, allowUnavailable: false)).Range;

    private async Task<ProductAvailability> ReadAvailabilityAsync()
    {
        ProductAvailability availability =
            (await new ProductStore(_db, TimeProvider.System).FindAsync(_lotion))!.Availability;
        Assert.Equal(availability,
            Assert.Single(await new RepProductStore(_db, TimeProvider.System).ReadAsync(Colm, [_lotion])).Availability);
        return availability;
    }

    private async Task<HashSet<Guid>> ReadProductsAsync(int rangeId) =>
        await _db.RangeProducts.Where(link => link.RangeId == rangeId).Select(link => link.ProductId).ToHashSetAsync();

    private static HashSet<Guid> Set(params Guid[] ids) => [.. ids];

    private async Task<RangeSummary> CreateAsync(string name, params Guid[] products)
    {
        CreateRangeResult result = await _ranges.CreateAsync(name, Set(products));
        Assert.Equal(ChangeRangeStatus.Done, result.Status);
        Assert.Equal(products.Length, result.Range!.ProductCount);
        return result.Range;
    }

    private async Task<IEnumerable<RangeSummary>> ListAsync() =>
        (await _ranges.ListAsync()).Select(listed => listed.Range);

    private async Task ArchiveAsync(int rangeId)
    {
        var archive = new RangeArchiveStore(_db, TimeProvider.System);
        RangeArchivePreview preview = (await archive.PreviewAsync(rangeId)).Preview!;
        Assert.Equal(ArchiveRangeStatus.Archived, (await archive.ArchiveAsync(rangeId, preview.Impact)).Status);
    }
}
