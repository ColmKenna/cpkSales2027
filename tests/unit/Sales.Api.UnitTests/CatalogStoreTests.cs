using System.Buffers.Text;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;

namespace Sales.Api.UnitTests;

public sealed class CatalogStoreTests : OrderingTestBase
{
    private CatalogStore _store = null!;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _store = new CatalogStore(_db, TimeProvider.System);
    }

    [Fact]
    public async Task Should_FindSampleItem_When_CatalogIsSeeded()
    {
        PublicCatalogItem? found = await _store.FindByIdAsync(SampleCatalog.StarterPackId);

        Assert.Equal(
            new PublicCatalogItem(
                SampleCatalog.StarterPackId, "SKU-100", "Sales Starter Pack", 49m, ProductMeasure.Each,
                ProductAvailability.Active),
            found);
        Assert.Null(await _store.FindByIdAsync(Guid.Empty));
    }

    [Fact]
    public async Task Should_LeaveCatalogAlone_When_SeedingAgain()
    {
        await _db.CatalogItems.Where(item => item.Id == SampleCatalog.ProLicenseId).ExecuteDeleteAsync();

        await SampleCatalog.SeedAsync(_db);

        Assert.Equal(["SKU-100", "SKU-300"], await ReadAllSkusAsync(limit: 10));
    }

    [Fact]
    public async Task Should_NormalizeAndSaveItem_When_SkuIsNew()
    {
        CatalogCreateResult created = await _store.TryAddAsync(" sku-900 ", " New Item ", 25.50m);

        Assert.False(created.IsDuplicateSku);
        Assert.Equal("SKU-900", created.Item!.Sku);
        Assert.Equal("New Item", created.Item.Name);

        await using OrderingDbContext otherContext = _database.CreateContext();
        Assert.Equal(AsPublic(created.Item),
            await new CatalogStore(otherContext, TimeProvider.System).FindByIdAsync(created.Item.Id));
    }

    [Fact]
    public async Task Should_CountItemInItsCategoryAndRefuseItsSkuElsewhere_When_CategoryIsGiven()
    {
        var categories = new CategoryStore(_db);
        int suncare = (await categories.AddAsync("Suncare", null)).Category!.Id;
        int skincare = (await categories.AddAsync("Skincare", null)).Category!.Id;

        CatalogCreateResult created = await _store.TryAddAsync("SUN-200", "SPF30 Sun Lotion 200ml", 12m, suncare);
        CatalogCreateResult elsewhere = await _store.TryAddAsync("sun-200", "Another", 10m, skincare);

        Assert.True(elsewhere.IsDuplicateSku);
        Assert.Equal([created.Item!], (await categories.FindAsync(suncare, null))!.Products);
        Assert.Equal(0, (await categories.FindAsync(skincare, null))!.ProductsHere);
        Assert.Equal(AsPublic(created.Item!), await _store.FindByIdAsync(created.Item!.Id));
    }

    [Fact]
    public async Task Should_ReportConflictingSku_When_SkuDiffersOnlyByCaseOrSpaces()
    {
        CatalogCreateResult duplicate = await _store.TryAddAsync(" sku-100 ", "Another", 10m);

        Assert.True(duplicate.IsDuplicateSku);
        Assert.Equal("SKU-100", duplicate.ConflictingSku);
        Assert.Null(duplicate.Item);
    }

    [Fact]
    public async Task Should_PutTheItemInTheRange_When_OneIsGiven()
    {
        int summer = await AddRangeAsync("Summer 2027");
        int winter = await AddRangeAsync("Winter 2027");

        CatalogItemSummary item = (await _store.TryAddAsync("SUN-200", "SPF30", 12m, rangeId: summer)).Item!;

        Assert.Equal(
            [new ProductRangeChoice(summer, "Summer 2027", true), new ProductRangeChoice(winter, "Winter 2027", false)],
            await new ProductRangeStore(_db).ListForProductAsync(item.Id));
        Assert.Equal(AsPublic(item), await _store.FindByIdAsync(item.Id));
    }

    [Fact]
    public async Task Should_SaveNothing_When_TheRangeIsNotActive()
    {
        int archived = await AddRangeAsync("Summer 2026");
        await _db.ProductRanges.ExecuteUpdateAsync(range => range.SetProperty(r => r.IsArchived, true));

        foreach (int rangeId in new[] { archived, 999_999 })
            Assert.Equal(
                CatalogCreateResult.RangeNotActive, await _store.TryAddAsync("SUN-200", "SPF30", 12m, rangeId: rangeId));

        // The code is still free, and nothing that was refused is saved with a later item.
        Assert.NotNull((await _store.TryAddAsync("SUN-200", "SPF30", 12m)).Item);
        Assert.Equal(1, await _db.RangeProducts.CountAsync());
    }

    [Fact]
    public async Task Should_LeaveTheRangeAlone_When_TheSkuIsTaken()
    {
        int summer = await AddRangeAsync("Summer 2027");

        Assert.True((await _store.TryAddAsync("SKU-100", "Another", 10m, rangeId: summer)).IsDuplicateSku);

        await _store.TryAddAsync("SUN-200", "SPF30", 12m);
        Assert.Equal(1, await _db.RangeProducts.CountAsync());
    }

    [Fact]
    public async Task Should_QueryOnlyAfterARefusedInsert_When_AddingItems()
    {
        var commands = new CommandCounter();
        await using OrderingDbContext db = _database.CreateContext(commands);
        var store = new CatalogStore(db, TimeProvider.System);

        // The item and its first price. SQLite sends them separately, and SQL Server together.
        await store.TryAddAsync("SKU-900", "New Item", 9m);
        Assert.Equal(2, commands.Count);

        Assert.True((await store.TryAddAsync("SKU-900", "Again", 9m)).IsDuplicateSku);
        Assert.Equal(4, commands.Count);
        Assert.False(db.ChangeTracker.HasChanges());
    }

    [Theory]
    [InlineData(1, 7)]
    [InlineData(3, 3)]
    [InlineData(7, 1)]
    [InlineData(8, 1)]
    public async Task Should_ListEveryItemOnceInSkuOrder_When_FollowingCursors(int limit, int expectedPages)
    {
        foreach (string sku in new[] { "sku-250", "SKU-050", " sku-150 ", "SKU-999" })
            Assert.False((await _store.TryAddAsync(sku, "Item", 10m)).IsDuplicateSku);

        List<CatalogPage> pages = await ReadPagesAsync(limit);

        Assert.Equal(expectedPages, pages.Count);
        Assert.Equal(
            ["SKU-050", "SKU-100", "SKU-150", "SKU-200", "SKU-250", "SKU-300", "SKU-999"],
            pages.SelectMany(page => page.Items).Select(item => item.Sku));
    }

    [Fact]
    public async Task Should_LeaveOutRestrictedItems_When_AnyoneReadsTheCatalog()
    {
        var group = new RestrictionGroup { Name = "Pharmacy", NormalizedName = "PHARMACY" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        var products = new ProductStore(_db, TimeProvider.System);
        Guid item = (await _store.ListAsync(limit: null)).Items.Single(i => i.Sku == "SKU-200").Id;

        await products.SetRestrictionGroupAsync(item, group.Id);
        Assert.Equal(
            ["SKU-100", "SKU-300"],
            (await ReadPagesAsync(1)).SelectMany(page => page.Items).Select(i => i.Sku));
        Assert.Null(await _store.FindByIdAsync(item));

        await products.SetRestrictionGroupAsync(item, null);
        Assert.NotNull(await _store.FindByIdAsync(item));
    }

    [Fact]
    public async Task Should_NotRepeatOrSkipItems_When_ItemsAreAddedBetweenPages()
    {
        CatalogPage first = await _store.ListAsync(limit: 2);
        Assert.Equal(["SKU-100", "SKU-200"], first.Items.Select(item => item.Sku));

        await _store.TryAddAsync("SKU-050", "Before the cursor", 5m);
        await _store.TryAddAsync("SKU-250", "After the cursor", 25m);

        CatalogPage second = await _store.ListAsync(limit: 2, first.NextCursor);

        Assert.Equal(["SKU-250", "SKU-300"], second.Items.Select(item => item.Sku));
        Assert.Null(second.NextCursor);
    }

    [Fact]
    public async Task Should_ReturnEmptyPage_When_RemainingItemsWereDeleted()
    {
        CatalogPage first = await _store.ListAsync(limit: 2);
        await _db.CatalogItems.Where(item => item.Sku == "SKU-300").ExecuteDeleteAsync();

        CatalogPage last = await _store.ListAsync(limit: 2, first.NextCursor);

        Assert.Empty(last.Items);
        Assert.Null(last.NextCursor);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(CatalogStore.MaxPageLimit + 1)]
    public async Task Should_ThrowArgumentOutOfRangeException_When_LimitIsInvalid(int limit) =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _store.ListAsync(limit));

    public static TheoryData<string> InvalidCursors => new()
    {
        "",
        "   ",
        "not-a-valid-cursor!",
        "AA",
        Base64Url.EncodeToString([2, (byte)'S', (byte)'K', (byte)'U']), // unsupported version
        Base64Url.EncodeToString([1, 0xFF, 0xFE]), // invalid UTF-8
        Base64Url.EncodeToString([1, (byte)' ', (byte)'\t']), // blank SKU
        Base64Url.EncodeToString([1, .. Enumerable.Repeat((byte)'A', 600)]) // too long
    };

    [Theory]
    [MemberData(nameof(InvalidCursors))]
    public async Task Should_ThrowArgumentException_When_CursorIsInvalid(string cursor) =>
        await Assert.ThrowsAsync<ArgumentException>(() => _store.ListAsync(limit: 10, cursor));

    private async Task<string[]> ReadAllSkusAsync(int limit) =>
        (await ReadPagesAsync(limit)).SelectMany(page => page.Items).Select(item => item.Sku).ToArray();

    /// <summary>An active range with one of the sample items in it.</summary>
    private async Task<int> AddRangeAsync(string name) =>
        (await new ProductRangeStore(_db).CreateAsync(name, new HashSet<Guid> { SampleCatalog.StarterPackId })).Range!.Id;

    private static PublicCatalogItem AsPublic(CatalogItemSummary item) =>
        new(item.Id, item.Sku, item.Name, item.UnitPrice, item.Measure, ProductAvailability.Active);

    private async Task<List<CatalogPage>> ReadPagesAsync(int limit)
    {
        List<CatalogPage> pages = [];
        string? cursor = null;
        do
        {
            CatalogPage page = await _store.ListAsync(limit, cursor);
            pages.Add(page);
            Assert.InRange(pages.Count, 1, 100);
            cursor = page.NextCursor;
        } while (cursor is not null);

        return pages;
    }
}
