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
                SetClassificationStatus.EntryNotFound, await _classifications.SetAsync(Product, classification));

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
    [InlineData(null, new int[0], null)]
    [InlineData(1, new[] { 2, 3 }, null)]
    [InlineData(null, new[] { 2 }, "Choose a primary brand before adding an alternative brand.")]
    [InlineData(2, new[] { 2 }, "The primary brand can't also be an alternative brand.")]
    public void Should_RequireADifferentPrimaryBrand_When_ThereAreAlternatives(
        int? primary, int[] alternatives, string? problem) =>
        Assert.Equal(problem, BrandRules.FindProblem(primary, alternatives));

    private async Task<int> AddAsync(ProductListKind kind, string name) => (await _lists.AddAsync(kind, name))!.Id;
}
