using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class ProductReplacementStoreTests : IAsyncLifetime
{
    private const string Rep = "rep-colm";
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CatalogStore _catalog = null!;
    private ProductReplacementStore _store = null!;
    private Guid _old;
    private Guid _new;
    private Guid _other;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _catalog = new CatalogStore(_db, TimeProvider.System);
        _store = new ProductReplacementStore(_db);
        _old = (await _catalog.TryAddAsync("SUN-1", "SPF30", 12m)).Item!.Id;
        _new = (await _catalog.TryAddAsync("SUN-2", "SPF30 v2 200ml", 14m)).Item!.Id;
        _other = (await _catalog.TryAddAsync("SUN-3", "Kids SPF50", 15m)).Item!.Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_ShowTheLinkAtBothEnds_When_AProductIsLinkedToItsReplacement()
    {
        await LinkAsync(_old, _new);
        await LinkAsync(_old, _new);
        await LinkAsync(_old, _other);

        ProductReplacements old = await _store.FindAsync(_old), replacement = await _store.FindAsync(_new);
        Assert.Equal(["Kids SPF50", "SPF30 v2 200ml"], old.ReplacedBy.Select(product => product.Name));
        Assert.Empty(old.Replaces);
        Assert.Equal(new LinkedProduct(_old, "SUN-1", "SPF30", ProductAvailability.Active),
            Assert.Single(replacement.Replaces));
        Assert.Empty(replacement.ReplacedBy);

        Assert.True(await _store.UnlinkAsync(_old, _new));
        Assert.False(await _store.UnlinkAsync(_old, _new));
        Assert.Empty((await _store.FindAsync(_new)).Replaces);
        Assert.Single((await _store.FindAsync(_old)).ReplacedBy);
    }

    [Fact]
    public async Task Should_SaveNothing_When_TheLinkMakesNoSense()
    {
        Assert.Equal(LinkReplacementStatus.SameProduct, await _store.LinkAsync(_old, _old));
        Assert.Equal(LinkReplacementStatus.NotFound, await _store.LinkAsync(_old, Guid.NewGuid()));
        Assert.Equal(LinkReplacementStatus.NotFound, await _store.LinkAsync(Guid.NewGuid(), _old));
        Guid unknown = Guid.NewGuid();
        Assert.Equal(LinkReplacementStatus.NotFound, await _store.LinkAsync(unknown, unknown));
        Assert.Empty(await _db.ProductReplacements.ToListAsync());

        await LinkAsync(_old, _new);
        Assert.Equal(LinkReplacementStatus.LinkedTheOtherWay, await _store.LinkAsync(_new, _old));
        Assert.Single(await _db.ProductReplacements.ToListAsync());

        // A replacement can be replaced in its turn.
        await LinkAsync(_new, _other);
    }

    [Theory]
    [InlineData(ProductAvailability.Active, false)]
    [InlineData(ProductAvailability.Discontinuing, true)]
    [InlineData(ProductAvailability.TemporarilyUnavailable, true)]
    public async Task Should_NameTheReplacementToRepsAndCustomers_Only_When_TheProductHasLeftActive(
        ProductAvailability markedAs, bool isNamed)
    {
        await LinkAsync(_old, _new);
        await MarkAsync(_old, markedAs);

        string[] expected = isNamed ? ["SPF30 v2 200ml"] : [];
        Assert.Equal(expected, await ReadForRepAsync());
        Assert.Equal(expected, (await _catalog.FindByIdAsync(_old))!.ReplacedBy);
        Assert.Equal(expected, (await _catalog.ListAsync(100)).Items.Single(item => item.Id == _old).ReplacedBy);
    }

    [Fact]
    public async Task Should_LeaveOutReplacementsThatCannotHelp_When_NamingThemToRepsAndCustomers()
    {
        await LinkAsync(_old, _new);
        await LinkAsync(_old, _other);
        await MarkAsync(_old, ProductAvailability.Discontinuing);
        var group = new RestrictionGroup { Name = "Pharmacy", NormalizedName = "PHARMACY" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        await _db.CatalogItems.Where(item => item.Id == _other)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.RestrictionGroupId, group.Id));

        Assert.Equal(["SPF30 v2 200ml"], await ReadForRepAsync());
        Assert.Equal(["SPF30 v2 200ml"], (await _catalog.FindByIdAsync(_old))!.ReplacedBy);

        // A rep still sees one that is Unavailable, because something may replace it in its turn.
        await new ProductRetirementStore(_db, TimeProvider.System).RetireAsync(_new);
        Assert.Equal(["SPF30 v2 200ml"], await ReadForRepAsync());
        Assert.Empty((await _catalog.FindByIdAsync(_old))!.ReplacedBy);

        // Head Office sees every link, and what state the other product is in.
        Assert.Equal(
            [ProductAvailability.Active, ProductAvailability.Unavailable],
            (await _store.FindAsync(_old)).ReplacedBy.Select(product => product.Availability));
    }

    [Fact]
    public async Task Should_FollowTheChainForReps_When_AReplacementIsNotActiveEither()
    {
        Guid last = (await _catalog.TryAddAsync("SUN-4", "SPF30 v3", 16m)).Item!.Id;
        await LinkAsync(_old, _new);
        await LinkAsync(_new, _other);
        await LinkAsync(_new, last);
        await LinkAsync(_other, _old);
        await MarkAsync(_old, ProductAvailability.TemporarilyUnavailable);
        await MarkAsync(_new, ProductAvailability.TemporarilyUnavailable);

        RepProduct step = Assert.Single((await ReadOldAsync()).Replacements);
        Assert.Equal((_new, false), (step.Id, step.IsOrderable));
        Assert.Equal([_other, last], step.Replacements.Select(product => product.Id));

        // What Active products are replaced by stays hidden, and a circle ends where it started.
        Assert.Empty(step.Replacements[0].Replacements);
        await MarkAsync(_other, ProductAvailability.Discontinuing);
        step = Assert.Single((await ReadOldAsync()).Replacements);
        Assert.Equal((ProductAvailability.Discontinuing, 0),
            (step.Replacements[0].Availability, step.Replacements[0].Replacements.Count));
    }

    [Fact]
    public async Task Should_StopAfterAFewSteps_When_AChainIsLong()
    {
        Guid previous = _old;
        await MarkAsync(_old, ProductAvailability.TemporarilyUnavailable);
        for (int i = 0; i <= RepProductStore.MaxReplacementSteps; i++)
        {
            Guid next = (await _catalog.TryAddAsync($"CHAIN-{i}", $"Chain {i}", 1m)).Item!.Id;
            await LinkAsync(previous, next);
            await MarkAsync(next, ProductAvailability.TemporarilyUnavailable);
            previous = next;
        }

        int steps = 0;
        for (RepProduct? product = await ReadOldAsync(); product.Replacements.Count > 0; product = product.Replacements[0])
            steps++;
        Assert.Equal(RepProductStore.MaxReplacementSteps, steps);
    }

    private async Task LinkAsync(Guid productId, Guid replacementId) =>
        Assert.Equal(LinkReplacementStatus.Linked, await _store.LinkAsync(productId, replacementId));

    private async Task MarkAsync(Guid productId, ProductAvailability markedAs) =>
        Assert.Equal(MarkProductStatus.Marked,
            await new ProductStore(_db, TimeProvider.System).MarkAsync(productId, markedAs));

    private async Task<IEnumerable<string>> ReadForRepAsync() =>
        (await ReadOldAsync()).Replacements.Select(product => product.Name);

    private async Task<RepProduct> ReadOldAsync() =>
        Assert.Single(await new RepProductStore(_db, TimeProvider.System).ReadAsync(Rep, [_old]));
}
