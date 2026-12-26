using System.Data.Common;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using Sales.Platform.IntegrationTests;

namespace Sales.Api.UnitTests;

public sealed class CategoryHierarchyQueryTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const string Colm = "rep-colm";
    private static readonly DateTimeOffset Morning = new(2026, 7, 1, 9, 0, 0, TimeSpan.Zero);

    private OrderingTestDatabase _database = null!;
    private CommandRecorder _recorder = null!;
    private OrderingDbContext _db = null!;
    private CategoryStore _categories = null!;
    private CatalogStore _catalog = null!;
    private ProductSearchStore _productSearch = null!;
    private RepProductStore _repProducts = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _recorder = new CommandRecorder();
        _db = _database.CreateContext(_recorder);
        _categories = new CategoryStore(_db);
        _catalog = new CatalogStore(_db, TimeProvider.System);
        _productSearch = new ProductSearchStore(_db);
        _repProducts = new RepProductStore(_db, TimeProvider.System);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_OmitCatalogItemCountSubqueries_When_RunningCountFreeHeadOfficeAndRepReads()
    {
        int health = (await _categories.AddAsync("Health", null)).Category!.Id;
        int skincare = (await _categories.AddAsync("Skincare", health)).Category!.Id;
        int suncare = (await _categories.AddAsync("Suncare", skincare)).Category!.Id;
        int beauty = (await _categories.AddAsync("Beauty", null)).Category!.Id;
        await _catalog.TryAddAsync("SUN-100", "SPF50 Lotion", 12m, suncare);
        await _catalog.TryAddAsync("BEA-100", "Lip Balm", 5m, beauty);
        _db.Reps.Add(new Rep { Id = Colm, Name = "Colm" });
        await _db.SaveChangesAsync();

        // 1. Head Office category search (GET /api/v1/staff/head-office/categories/search)
        _recorder.Clear();
        CategoryMatches categorySearch = await _categories.SearchAsync("sun");
        Assert.Single(categorySearch.Items);
        AssertSingleUncountedCategoriesQuery(_recorder.Commands);

        // 2. Head Office product detail breadcrumb (GET /api/v1/staff/head-office/products/{productId})
        _recorder.Clear();
        IReadOnlyList<CategoryLink> path = await _categories.FindPathAsync(suncare);
        Assert.Equal(["Health", "Skincare", "Suncare"], path.Select(link => link.Name));
        AssertSingleUncountedCategoriesQuery(_recorder.Commands);

        // 3. Head Office category product listing (GET /api/v1/staff/head-office/categories/{categoryId}/products)
        _recorder.Clear();
        CategoryProducts? categoryProducts = await _categories.FindProductsAsync(suncare, null, null);
        Assert.NotNull(categoryProducts);
        Assert.Equal(["SUN-100"], categoryProducts.Products.Select(p => p.Sku));
        AssertNoCountedCategoriesQuery(_recorder.Commands);

        // 4. Head Office product search (GET /api/v1/staff/head-office/products)
        _recorder.Clear();
        CategoryHierarchy hierarchy = await _categories.LoadHierarchyAsync(CancellationToken.None);
        ProductMatches productSearch = await _productSearch.SearchAsync(
            new ProductSearch(CategoryId: health), null, hierarchy);
        Assert.Equal(["SUN-100"], productSearch.Items.Select(p => p.Item.Sku));
        AssertNoCountedCategoriesQuery(_recorder.Commands);

        // 5. Rep product search with categoryId (GET /api/v1/staff/rep/products)
        _recorder.Clear();
        RepProductMatches repSearch = await _repProducts.SearchAsync(Colm, null, categoryId: health);
        Assert.Equal(["SUN-100"], repSearch.Items.Select(p => p.Sku));
        AssertNoCountedCategoriesQuery(_recorder.Commands);
    }

    [Fact]
    public async Task Should_RunOneUncountedHierarchyAndOneScopedCatalogQuery_When_ReadingCategoryPaths()
    {
        int health = (await _categories.AddAsync("Health", null)).Category!.Id;
        int controlled = (await _categories.AddAsync("Controlled", health)).Category!.Id;
        int emptyUnderControlled = (await _categories.AddAsync("Empty Controlled", controlled)).Category!.Id;
        int emptyUnderHealth = (await _categories.AddAsync("Empty Health", health)).Category!.Id;
        int archivedUnderHealth = (await _categories.AddAsync("Archived Health", health)).Category!.Id;
        int unrelatedRoot = (await _categories.AddAsync("Beauty", null)).Category!.Id;
        int unrelatedChild = (await _categories.AddAsync("Nails", unrelatedRoot)).Category!.Id;

        await _db.Categories.Where(c => c.Id == archivedUnderHealth)
            .ExecuteUpdateAsync(c => c.SetProperty(x => x.IsArchived, true));

        var group = new RestrictionGroup { Name = "Pharmacy", NormalizedName = "PHARMACY" };
        _db.AddRange(group, new Rep { Id = Colm, Name = "Colm" });
        await _db.SaveChangesAsync();

        Guid plasters = (await _catalog.TryAddAsync("PLA-1", "Plasters", 2m, health)).Item!.Id;
        Guid codeine = (await _catalog.TryAddAsync("COD-1", "Codeine", 5m, controlled)).Item!.Id;
        await _catalog.TryAddAsync("NAIL-1", "Polish", 6m, unrelatedChild);
        await _db.CatalogItems.Where(item => item.Id == codeine)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.RestrictionGroupId, group.Id));

        // Empty input executes zero queries.
        _recorder.Clear();
        Assert.Empty(await _repProducts.ReadCategoryPathsAsync(Colm, []));
        Assert.Empty(_recorder.Commands);

        // Linked categories inside Health only: 1 uncounted Categories query + 1 scoped CatalogItems query.
        _recorder.Clear();
        IReadOnlyDictionary<int, IReadOnlyList<string>> paths = await _repProducts.ReadCategoryPathsAsync(
            Colm, [health, controlled, emptyUnderControlled, emptyUnderHealth, archivedUnderHealth]);

        Assert.Equal([health, emptyUnderHealth, archivedUnderHealth], paths.Keys.Order());
        Assert.Equal(["Health"], paths[health]);
        Assert.Equal(["Health", "Empty Health"], paths[emptyUnderHealth]);
        Assert.Equal(["Health", "Archived Health"], paths[archivedUnderHealth]);
        Assert.Equal(2, _recorder.Commands.Count);
        AssertUncountedCategoriesCommand(_recorder.Commands[0]);
        AssertScopedCatalogItemsCommand(_recorder.Commands[1], unrelatedRoot, unrelatedChild);

        // After granting permission, restricted and empty-beneath-restricted paths become visible.
        await new RestrictionPermissionStore(_db).GrantAsync(Colm, group.Id);
        _recorder.Clear();
        IReadOnlyDictionary<int, IReadOnlyList<string>> granted = await _repProducts.ReadCategoryPathsAsync(
            Colm, [health, controlled, emptyUnderControlled, emptyUnderHealth, archivedUnderHealth]);

        Assert.Equal(5, granted.Count);
        Assert.Equal(["Health", "Controlled", "Empty Controlled"], granted[emptyUnderControlled]);
        Assert.Equal(2, _recorder.Commands.Count);
        AssertUncountedCategoriesCommand(_recorder.Commands[0]);
        AssertScopedCatalogItemsCommand(_recorder.Commands[1], unrelatedRoot, unrelatedChild);

        // Head Office (repId: null) sees all paths with only the uncounted Categories query and zero CatalogItems queries.
        _recorder.Clear();
        IReadOnlyDictionary<int, IReadOnlyList<string>> headOffice = await _repProducts.ReadCategoryPathsAsync(
            null, [health, controlled, emptyUnderControlled, emptyUnderHealth, archivedUnderHealth]);

        Assert.Equal(5, headOffice.Count);
        Assert.Equal(["Health", "Controlled", "Empty Controlled"], headOffice[emptyUnderControlled]);
        AssertSingleUncountedCategoriesQuery(_recorder.Commands);

        _ = plasters;
    }

    [Fact]
    public async Task Should_AvoidFullCatalogCountSubqueries_When_ReadingSavedCallWithCategoryNotes()
    {
        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int shop = (await customers.AddLocationAsync(customer, "Murphy's Pharmacy", town)).Location!.Id;
        var coverage = new CoverageStore(_db, geography, new RepStore(_db), TimeProvider.System);
        AssignmentImpact impact = (await coverage.PreviewAsync(new PlaceKey(CoverageLevel.Location, shop), Colm))!;
        await coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, shop),
            new StaffMember(Colm, "Colm", null),
            "manager",
            [.. impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count))]);

        int health = (await _categories.AddAsync("Health", null)).Category!.Id;
        int controlled = (await _categories.AddAsync("Controlled", health)).Category!.Id;
        int unrelatedRoot = (await _categories.AddAsync("Beauty", null)).Category!.Id;
        var group = new RestrictionGroup { Name = "Pharmacy", NormalizedName = "PHARMACY" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();

        Guid plasters = (await _catalog.TryAddAsync("PLA-1", "Plasters", 2m, health)).Item!.Id;
        Guid codeine = (await _catalog.TryAddAsync("COD-1", "Codeine", 5m, controlled)).Item!.Id;
        await _catalog.TryAddAsync("BEA-1", "Lip Balm", 4m, unrelatedRoot);
        await _db.CatalogItems.Where(item => item.Id == codeine)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.RestrictionGroupId, group.Id));

        // Grant permission while recording the call, then revoke it before reading back.
        var permissions = new RestrictionPermissionStore(_db);
        await permissions.GrantAsync(Colm, group.Id);
        var callStore = new CallStore(_db, coverage, _repProducts, TimeProvider.System);
        SaveCallResult saved = await callStore.SaveAsync(
            shop,
            Colm,
            new CallSubmission(
                Guid.NewGuid(),
                CallChannel.InPerson,
                "Checked shelves",
                [new StockEntry(plasters, 2, false)],
                [])
            {
                CompetitorNotes =
                [
                    new CompetitorNoteEntry("Visible note", CompetitorNoteLink.Category, [], health),
                    new CompetitorNoteEntry("Restricted note", CompetitorNoteLink.Category, [], controlled)
                ]
            });
        Assert.Equal(SaveCallStatus.Saved, saved.Status);
        await _db.RestrictionPermissions
            .Where(p => p.RepId == Colm && p.RestrictionGroupId == group.Id)
            .ExecuteUpdateAsync(p => p.SetProperty(x => x.IsActive, false));

        var savedRecords = new SavedRecordStore(_db, coverage, _repProducts, TestCutOff.At(17, Morning));

        _recorder.Clear();
        SavedCallRecord? record = await savedRecords.ReadCallAsync(shop, Colm, saved.CallId!.Value);

        Assert.NotNull(record);
        Assert.Equal(2, record.CompetitorNotes.Count);
        Assert.Equal(["Health"], record.CompetitorNotes[0].CategoryPath);
        Assert.Null(record.CompetitorNotes[1].CategoryPath);
        AssertNoCountedCategoriesQuery(_recorder.Commands);

        List<RecordedCommand> categoryVisibilityQueries =
        [
            .. _recorder.Commands.Where(cmd =>
                cmd.Sql.Contains("SELECT DISTINCT", StringComparison.OrdinalIgnoreCase) &&
                cmd.Sql.Contains("CatalogItems", StringComparison.OrdinalIgnoreCase))
        ];
        RecordedCommand scopedCommand = Assert.Single(categoryVisibilityQueries);
        AssertScopedCatalogItemsCommand(scopedCommand, unrelatedRoot);
    }

    [Fact]
    public async Task Should_PreserveExactCountsAndVisibility_When_CallingCountedEndpoints()
    {
        int health = (await _categories.AddAsync("Health", null)).Category!.Id;
        int firstAid = (await _categories.AddAsync("First aid", health)).Category!.Id;
        int controlled = (await _categories.AddAsync("Controlled", health)).Category!.Id;
        var group = new RestrictionGroup { Name = "Pharmacy", NormalizedName = "PHARMACY" };
        _db.AddRange(group, new Rep { Id = Colm, Name = "Colm" });
        await _db.SaveChangesAsync();

        await _catalog.TryAddAsync("PLA-1", "Plasters", 2m, firstAid);
        Guid codeine = (await _catalog.TryAddAsync("COD-1", "Codeine", 5m, controlled)).Item!.Id;
        await _db.CatalogItems.Where(item => item.Id == codeine)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.RestrictionGroupId, group.Id));

        CategoryPage page = (await _categories.FindAsync(health, null))!;
        Assert.Equal((2, 0), (page.ProductsBeneath, page.ProductsHere));

        CategoryMovePreview move = (await _categories.PreviewMoveAsync(firstAid, null))!;
        Assert.Equal(new CategoryMoveImpact(0, 1), move.Impact);

        CategoryArchivePreview archive = (await new CategoryArchiveStore(_db, _categories).PreviewAsync(firstAid, health))!;
        Assert.Equal(new CategoryArchiveImpact(0, 1), archive.Impact);

        IReadOnlyList<CategoryMatch> repCategories = await _repProducts.ReadCategoriesAsync(Colm);
        Assert.Equal(["Health", "Health > First aid"], repCategories.Select(c => string.Join(" > ", c.Path)));
    }

    [Fact]
    public async Task Should_ReduceDatabaseWorkOnRealisticCatalog_When_LoadingHierarchyAndScopingPaths()
    {
        const int branches = 10;
        const int categoriesPerBranch = 20;
        const int productsPerCategory = 10;

        var group = new RestrictionGroup { Name = "Restricted", NormalizedName = "RESTRICTED" };
        _db.AddRange(group, new Rep { Id = Colm, Name = "Colm" });
        await _db.SaveChangesAsync();

        List<int> branchRoots = [];
        int linkedLeaf = 0;
        int unrelatedRoot = 0;
        int skuIndex = 0;

        for (int b = 0; b < branches; b++)
        {
            var root = new Category { Name = $"Branch {b:00}", NormalizedName = $"BRANCH {b:00}" };
            _db.Categories.Add(root);
            await _db.SaveChangesAsync();
            branchRoots.Add(root.Id);
            if (b == 1)
                unrelatedRoot = root.Id;

            int parentId = root.Id;
            List<Category> children = [];
            for (int c = 1; c < categoriesPerBranch; c++)
            {
                var child = new Category
                {
                    ParentId = c % 4 == 1 ? root.Id : parentId,
                    Name = $"Cat {b:00}-{c:00}",
                    NormalizedName = $"CAT {b:00}-{c:00}"
                };
                _db.Categories.Add(child);
                await _db.SaveChangesAsync();
                children.Add(child);
                parentId = child.Id;
            }

            if (b == 0)
                linkedLeaf = children[^1].Id;

            int[] branchCategoryIds = [root.Id, .. children.Select(c => c.Id)];
            foreach (int catId in branchCategoryIds)
            {
                for (int p = 0; p < productsPerCategory; p++)
                {
                    skuIndex++;
                    _db.CatalogItems.Add(new CatalogItem
                    {
                        Id = Guid.NewGuid(),
                        Sku = $"BENCH-{skuIndex:00000}",
                        Name = $"Product {skuIndex:00000}",
                        UnitPrice = 10m,
                        CategoryId = catId,
                        RestrictionGroupId = p % 5 == 0 ? group.Id : null
                    });
                }
            }
        }

        await _db.SaveChangesAsync();

        // Warm up EF Core query plans.
        _ = await _categories.LoadTreeAsync(CancellationToken.None);
        _ = await _categories.LoadHierarchyAsync(CancellationToken.None);
        _ = await _repProducts.ReadCategoryPathsAsync(Colm, [linkedLeaf]);

        const int iterations = 20;

        var countedSw = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++)
            _ = await _categories.LoadTreeAsync(CancellationToken.None);
        countedSw.Stop();

        _recorder.Clear();
        var uncountedSw = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++)
            _ = await _categories.LoadHierarchyAsync(CancellationToken.None);
        uncountedSw.Stop();
        Assert.Equal(iterations, _recorder.Commands.Count);
        AssertUncountedCategoriesCommand(_recorder.Commands[0]);

        _recorder.Clear();
        var scopedPathsSw = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++)
        {
            IReadOnlyDictionary<int, IReadOnlyList<string>> resolved =
                await _repProducts.ReadCategoryPathsAsync(Colm, [linkedLeaf]);
            Assert.Single(resolved);
        }

        scopedPathsSw.Stop();
        Assert.Equal(iterations * 2, _recorder.Commands.Count);
        AssertUncountedCategoriesCommand(_recorder.Commands[0]);
        AssertScopedCatalogItemsCommand(_recorder.Commands[1], unrelatedRoot);

        output.WriteLine(
            $"Realistic catalog ({branches * categoriesPerBranch} categories, {skuIndex} products, {iterations} iterations): " +
            $"LoadTreeAsync={countedSw.Elapsed.TotalMilliseconds:F1}ms, " +
            $"LoadHierarchyAsync={uncountedSw.Elapsed.TotalMilliseconds:F1}ms, " +
            $"ReadCategoryPathsAsync={scopedPathsSw.Elapsed.TotalMilliseconds:F1}ms");
    }

    private static void AssertSingleUncountedCategoriesQuery(IReadOnlyList<RecordedCommand> commands)
    {
        RecordedCommand command = Assert.Single(commands);
        AssertUncountedCategoriesCommand(command);
    }

    private static void AssertNoCountedCategoriesQuery(IReadOnlyList<RecordedCommand> commands)
    {
        List<RecordedCommand> categoryQueries =
        [
            .. commands.Where(cmd => cmd.Sql.Contains("FROM \"Categories\"", StringComparison.OrdinalIgnoreCase))
        ];
        Assert.NotEmpty(categoryQueries);
        foreach (RecordedCommand command in categoryQueries)
            AssertUncountedCategoriesCommand(command);
    }

    private static void AssertUncountedCategoriesCommand(RecordedCommand command)
    {
        Assert.Contains("FROM \"Categories\"", command.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CatalogItems", command.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("COUNT(", command.Sql, StringComparison.OrdinalIgnoreCase);
    }

    private static void AssertScopedCatalogItemsCommand(RecordedCommand command, params int[] excludedCategoryIds)
    {
        Assert.Contains("FROM \"CatalogItems\"", command.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CategoryId", command.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("COUNT(", command.Sql, StringComparison.OrdinalIgnoreCase);
        foreach (int excludedId in excludedCategoryIds)
        {
            Assert.DoesNotContain($"({excludedId},", command.Sql, StringComparison.Ordinal);
            Assert.DoesNotContain($", {excludedId})", command.Sql, StringComparison.Ordinal);
            Assert.DoesNotContain(command.Parameters, value =>
                value.Contains($"[{excludedId},", StringComparison.Ordinal) ||
                value.Contains($",{excludedId},", StringComparison.Ordinal) ||
                value.Contains($",{excludedId}]", StringComparison.Ordinal) ||
                value == $"[{excludedId}]" ||
                value == excludedId.ToString());
        }
    }

    private sealed record RecordedCommand(string Sql, IReadOnlyList<string> Parameters);

    private sealed class CommandRecorder : DbCommandInterceptor
    {
        private readonly List<RecordedCommand> _commands = [];

        public IReadOnlyList<RecordedCommand> Commands => _commands;

        public void Clear() => _commands.Clear();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }

        private void Record(DbCommand command) =>
            _commands.Add(new RecordedCommand(
                command.CommandText,
                [.. command.Parameters.Cast<DbParameter>().Select(p => Convert.ToString(p.Value) ?? string.Empty)]));
    }
}
