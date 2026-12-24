using Sales.Api.Data;
using Sales.Api.Features.Catalog;

namespace Sales.Api.UnitTests;

public sealed class ProductClassificationStoreTests : IAsyncLifetime
{
    private static readonly Guid Product = SampleCatalog.StarterPackId;
    private static readonly ProductClassification Nothing = new(null, [], null, [], null);

    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private ProductListStore _lists = null!;
    private ProductClassificationStore _classifications = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _lists = new ProductListStore(_db);
        _classifications = new ProductClassificationStore(_db);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_ReplaceEverything_When_SavedAgain()
    {
        Assert.Equivalent(Nothing, await _classifications.FindAsync(Product), strict: true);
        int sunCo = await AddAsync(ProductListKind.Brands, "SunCo"), oldCo = await AddAsync(ProductListKind.Brands, "OldCo");
        int vegan = await AddAsync(ProductListKind.Attributes, "Vegan"), refill = await AddAsync(ProductListKind.Attributes, "Refill");
        int supplier = await AddAsync(ProductListKind.Suppliers, "Uniphar"), profile = await AddAsync(ProductListKind.Profiles, "Sun care");

        var first = new ProductClassification(profile, [vegan, refill], sunCo, [oldCo], supplier);
        Assert.Equal(SetClassificationStatus.Set, await _classifications.SetAsync(Product, first));
        Assert.Equivalent(first, await _classifications.FindAsync(Product), strict: true);

        // The two brands trade places, one attribute stays and the rest goes.
        var second = new ProductClassification(null, [refill], oldCo, [sunCo], null);
        Assert.Equal(SetClassificationStatus.Set, await _classifications.SetAsync(Product, second));
        Assert.Equivalent(second, await _classifications.FindAsync(Product), strict: true);

        await _classifications.SetAsync(Product, Nothing);
        Assert.Equivalent(Nothing, await _classifications.FindAsync(Product), strict: true);
    }

    [Fact]
    public async Task Should_ChangeNothing_When_AnEntryIsNotInItsList()
    {
        int brand = await AddAsync(ProductListKind.Brands, "SunCo");
        ProductClassification saved = Nothing with { PrimaryBrandId = brand };
        await _classifications.SetAsync(Product, saved);

        // The brand's id is in no other list.
        ProductClassification[] refused =
        [
            Nothing with { ProfileId = brand },
            Nothing with { SupplierId = brand },
            Nothing with { AttributeIds = [brand] },
            Nothing with { PrimaryBrandId = 999999 },
            Nothing with { PrimaryBrandId = brand, AlternativeBrandIds = [999999] }
        ];
        foreach (ProductClassification classification in refused)
            Assert.Equal(
                SetClassificationStatus.EntryNotAvailable, await _classifications.SetAsync(Product, classification));

        Assert.Equivalent(saved, await _classifications.FindAsync(Product), strict: true);
    }

    [Fact]
    public async Task Should_ReportTheProduct_When_ItDoesNotExist()
    {
        Assert.Null(await _classifications.FindAsync(Guid.NewGuid()));
        Assert.Equal(
            SetClassificationStatus.ProductNotFound, await _classifications.SetAsync(Guid.NewGuid(), Nothing));
        Assert.Equal(
            SetClassificationStatus.ProductNotFound,
            await _classifications.SetAsync(Guid.NewGuid(), Nothing with { SupplierId = 999999 }));
    }

    [Fact]
    public async Task Should_KeepNamesUniqueWithinEachListOnly()
    {
        foreach (ProductListKind kind in Enum.GetValues<ProductListKind>())
        {
            await AddAsync(kind, "sunCo");
            await AddAsync(kind, "Aveeno");
            Assert.Null(await _lists.AddAsync(kind, "SUNCO"));

            Assert.Equal(["Aveeno", "sunCo"], (await _lists.ListAsync(kind)).Select(entry => entry.Name));
        }
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Should_DeleteOnlyUnusedEntriesAndArchiveTheRest(int list)
    {
        var kind = (ProductListKind)list;
        int used = await AddAsync(kind, "SunCo"), unused = await AddAsync(kind, "OldCo");
        Assert.Equal(SetClassificationStatus.Set, await _classifications.SetAsync(Product, With(kind, used)));
        ProductListSummary summary = new(used, "SunCo", false, 1);
        Assert.Equal([new(unused, "OldCo", false, 0), summary], await _lists.SummarizeAsync(kind));

        Assert.Equal(DeleteListEntryStatus.InUse, (await _lists.DeleteAsync(kind, used)).Status);
        Assert.Equal(DeleteListEntryStatus.Deleted, (await _lists.DeleteAsync(kind, unused)).Status);
        Assert.Equal(DeleteListEntryStatus.NotFound, (await _lists.DeleteAsync(kind, unused)).Status);

        Assert.Equal(summary with { IsArchived = true }, await _lists.SetArchivedAsync(kind, used, true));
        Assert.Null(await _lists.AddAsync(kind, "SUNCO"));
        Assert.Equal(summary, await _lists.SetArchivedAsync(kind, used, false));
        Assert.Null(await _lists.SetArchivedAsync(kind, unused, true));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Should_KeepButNotTakeAnArchivedEntry(int list)
    {
        var kind = (ProductListKind)list;
        int entry = await AddAsync(kind, "SunCo");
        ProductClassification chosen = With(kind, entry);
        Guid other = (await new CatalogStore(_db, TimeProvider.System).TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        await _classifications.SetAsync(Product, chosen);
        await _lists.SetArchivedAsync(kind, entry, true);

        Assert.Equal(SetClassificationStatus.EntryNotAvailable, await _classifications.SetAsync(other, chosen));
        // Saving the form again without changing the entry is not a new use of it.
        Assert.Equal(SetClassificationStatus.Set, await _classifications.SetAsync(Product, chosen));

        // Once it is given up, it can't be chosen again.
        await _classifications.SetAsync(Product, Nothing);
        Assert.Equal(SetClassificationStatus.EntryNotAvailable, await _classifications.SetAsync(Product, chosen));
        await _lists.SetArchivedAsync(kind, entry, false);
        Assert.Equal(SetClassificationStatus.Set, await _classifications.SetAsync(other, chosen));
    }

    [Fact]
    public async Task Should_CountAndKeepABrand_When_ItIsAnAlternative()
    {
        int primary = await AddAsync(ProductListKind.Brands, "SunCo"), other = await AddAsync(ProductListKind.Brands, "OldCo");
        await _classifications.SetAsync(Product, new ProductClassification(null, [], primary, [other], null));
        Assert.Equal(DeleteListEntryStatus.InUse, (await _lists.DeleteAsync(ProductListKind.Brands, other)).Status);
        Assert.Equal(1, (await _lists.SetArchivedAsync(ProductListKind.Brands, other, true))!.ProductCount);

        // The product already has both brands, so they can trade places.
        Assert.Equal(
            SetClassificationStatus.Set,
            await _classifications.SetAsync(Product, new ProductClassification(null, [], other, [primary], null)));
    }

    [Fact]
    public async Task Should_KeepTheEntry_When_AProductChoosesItWhileItIsDeleted()
    {
        int brand = await AddAsync(ProductListKind.Brands, "Contested");
        await using OrderingDbContext db = _database.CreateContext(new BeforeSaveInterceptor(
            () => _classifications.SetAsync(Product, With(ProductListKind.Brands, brand))));

        DeleteListEntryResult result = await new ProductListStore(db).DeleteAsync(ProductListKind.Brands, brand);

        Assert.Equal(DeleteListEntryStatus.InUse, result.Status);
        Assert.Equal(1, Assert.Single(await _lists.SummarizeAsync(ProductListKind.Brands)).ProductCount);
    }

    [Theory]
    [InlineData(null, new int[0], null)]
    [InlineData(1, new[] { 2, 3 }, null)]
    [InlineData(null, new[] { 2 }, "Choose a primary brand before adding an alternative brand.")]
    [InlineData(2, new[] { 2 }, "The primary brand can't also be an alternative brand.")]
    public void Should_RequireADifferentPrimaryBrand_When_ThereAreAlternatives(
        int? primary, int[] alternatives, string? problem) =>
        Assert.Equal(problem, BrandRules.FindProblem(primary, alternatives));

    // The enum itself is internal, and a test's parameters are not.
    public static TheoryData<int> Kinds => [.. Enum.GetValues<ProductListKind>().Select(kind => (int)kind)];

    private static ProductClassification With(ProductListKind kind, int entry) => kind switch
    {
        ProductListKind.Brands => Nothing with { PrimaryBrandId = entry },
        ProductListKind.Suppliers => Nothing with { SupplierId = entry },
        ProductListKind.Profiles => Nothing with { ProfileId = entry },
        _ => Nothing with { AttributeIds = [entry] }
    };

    private async Task<int> AddAsync(ProductListKind kind, string name) => (await _lists.AddAsync(kind, name))!.Id;
}
