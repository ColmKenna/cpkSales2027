using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Orders;

namespace Sales.Platform.IntegrationTests.SqlServer;

/// <summary>Covers products, categories, brands and restriction groups, on SQL Server.</summary>
public sealed class CatalogSqlServerTests(OrderingSqlServer sqlServer) : OrderingSqlServerTestBase(sqlServer)
{
    [Fact]
    public async Task Should_CreateItemOnce_When_RequestsWithTheSameSkuRace()
    {
        await using WebApplicationFactory<SalesApiEntryPoint> factory = CreateFactory("Development");
        using HttpClient admin = CreateClient(factory, "admin|api|SysAdmin");

        HttpResponseMessage[] responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => admin.PostAsJsonAsync(
            "/api/v1/catalog/items",
            new CreateCatalogItemRequest(i % 2 == 0 ? "sku-race" : "SKU-RACE", $"Item {i}", 1m))));

        HttpStatusCode[] statuses = responses.Select(response => response.StatusCode).ToArray();
        foreach (HttpResponseMessage response in responses)
            response.Dispose();

        Assert.Single(statuses, HttpStatusCode.Created);
        Assert.Equal(11, statuses.Count(status => status == HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Should_ReportDuplicate_When_AnotherRequestInsertsTheSkuFirst()
    {
        await MigrateAsync();
        await using OrderingDbContext other = CreateContext();
        await using var db = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString)
            .AddInterceptors(new BeforeSaveInterceptor(() => new CatalogStore(other, TimeProvider.System).TryAddAsync("SKU-RACE", "Winner", 1m)))
            .Options);
        var store = new CatalogStore(db, TimeProvider.System);

        CatalogCreateResult result = await store.TryAddAsync("SKU-RACE", "Loser", 2m);

        Assert.True(result.IsDuplicateSku);
        Assert.Equal("Winner", Assert.Single((await store.ListAsync(limit: 10)).Items).Name);
    }

    [Fact]
    public async Task Should_LeaveNothingActiveInAnArchivedCategory_When_ArchivingRacesWithAdditions()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var categories = new CategoryStore(db);
        int other = (await categories.AddAsync("Other", null)).Category!.Id;
        var catalog = new CatalogStore(db, TimeProvider.System);
        const int rounds = 5;

        for (int round = 0; round < rounds; round++)
        {
            int closing = (await categories.AddAsync($"Closing {round}", null)).Category!.Id;
            Guid moving = (await catalog.TryAddAsync($"MOVE-{round}", "Moving", 1m, other)).Item!.Id;
            string added = $"ADD-{round}";

            Task<ArchiveCategoryResult> archive = WithOwnContextAsync(own =>
                new CategoryArchiveStore(own, new CategoryStore(own))
                    .ArchiveAsync(closing, null, new CategoryArchiveImpact(0, 0)));
            Task<AddCategoryResult> child = WithOwnContextAsync(own =>
                new CategoryStore(own).AddAsync("Child", closing));
            Task<MovedProducts?> moved = WithOwnContextAsync(own =>
                new CategoryStore(own).MoveProductsAsync(other, closing, [moving]));
            Task<object?> product = WithOwnContextAsync(own => new CategoryStore(own).ChangeIfActiveAsync<object>(
                closing,
                async (_, cancellation) => await new CatalogStore(own, TimeProvider.System)
                    .TryAddAsync(added, "Added", 1m, closing, cancellationToken: cancellation)));
            await Task.WhenAll(archive, child, moved, product);

            // Either the category was archived while empty, and refused everything, or something came first and
            // archiving was refused.
            CategoryPage page = (await categories.FindAsync(closing, null))!;
            bool isArchived = (await archive).Status == ArchiveCategoryStatus.Archived;
            Assert.Equal(isArchived, page.IsArchived);
            if (isArchived)
                Assert.Equal((0, 0), (page.ProductsBeneath, page.Subcategories.Count));
            else
                Assert.Equal((2, 1), (page.ProductsBeneath, page.Subcategories.Count));
        }

        async Task<T> WithOwnContextAsync<T>(Func<OrderingDbContext, Task<T>> act)
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await act(own);
        }
    }

    [Fact]
    public async Task Should_KeepWholeQuantitiesAsEach_When_ProductsGetMeasures()
    {
        await using OrderingDbContext db = CreateContext();
        await db.Database.MigrateAsync("AddScheduledPrices");
        Guid product = Guid.NewGuid(), order = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO CatalogItems (Id, Sku, Name, UnitPrice, Unit) VALUES ({product}, 'OLD-1', 'Old', 12, 0);
            INSERT INTO BasePrices (CatalogItemId, Price, EffectiveFromUtc) VALUES ({product}, 12, SYSUTCDATETIME());
            INSERT INTO Orders (Id, CustomerSubjectId, CatalogItemId, ItemName, Quantity, UnitPrice, TotalPrice, CreatedAtUtc)
            VALUES ({order}, 'alice', {product}, 'Old', 1000, 12, 12000, SYSUTCDATETIME());
            """);

        await db.Database.MigrateAsync();

        ProductRecord saved = (await new ProductStore(db, TimeProvider.System).FindAsync(product))!;
        Assert.Equal(ProductMeasure.Each, saved.Item.Measure);
        Assert.Equal(UnitOfMeasure.Each, Assert.Single(saved.Prices).Unit);
        OrderSummary read = Assert.Single((await new OrderStore(db, TimeProvider.System).ListForUserAsync("alice", false)).Items);
        Assert.Equal((1000m, UnitOfMeasure.Each), (read.Quantity, read.Unit));

        // A thousandth is the smallest part that the columns keep.
        await new ProductStore(db, TimeProvider.System)
            .SetMeasureAsync(product, new ProductMeasure(UnitOfMeasure.Kilogram, 0.125m, 0.001m));
        Assert.Equal(new ProductMeasure(UnitOfMeasure.Kilogram, 0.125m, 0.001m),
            (await new ProductStore(db, TimeProvider.System).FindAsync(product))!.Item.Measure);
    }

    [Fact]
    public async Task Should_KeepCategoryNamesUniqueAndCountEveryLevel_When_TreeHasSeveralLevels()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var categories = new CategoryStore(db);
        int health = (await categories.AddAsync("Health", null)).Category!.Id;
        int skincare = (await categories.AddAsync("Skincare", health)).Category!.Id;
        int suncare = (await categories.AddAsync("Suncare", skincare)).Category!.Id;
        db.CatalogItems.AddRange(new[] { health, skincare, skincare, suncare }.Select((category, index) => new CatalogItem
        {
            Id = Guid.CreateVersion7(),
            Sku = $"TREE-{index}",
            Name = "Item",
            UnitPrice = 1m,
            CategoryId = category
        }));
        await db.SaveChangesAsync();

        // Separate indexes guard the top level and the levels below it.
        AddCategoryResult[] top = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => AddAsync("Beauty", null)));
        AddCategoryResult[] below = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => AddAsync("Nails", health)));

        foreach (AddCategoryResult[] results in new[] { top, below })
        {
            Assert.Single(results, result => result.Status == AddCategoryStatus.Added);
            Assert.Equal(3, results.Count(result => result.Status == AddCategoryStatus.DuplicateName));
        }

        Assert.Equal(AddCategoryStatus.DuplicateName, (await categories.AddAsync("HEALTH", null)).Status);
        Assert.Equal(AddCategoryStatus.DuplicateName, (await categories.AddAsync("SKINCARE", health)).Status);
        CategoryPage page = (await categories.FindAsync(skincare, "TREE-1"))!;
        Assert.Equal((3, 2), (page.ProductsBeneath, page.ProductsHere));
        Assert.Equal("TREE-2", Assert.Single(page.Products).Sku);

        // The same indexes decide when several categories are renamed to one name at the same moment.
        int[] siblings = [
            (await categories.AddAsync("Hair", health)).Category!.Id, (await categories.AddAsync("Feet", health)).Category!.Id];
        RenameCategoryResult[] renamed = await Task.WhenAll(siblings.Select(RenameAsync));
        Assert.Single(renamed, result => result.Status == RenameCategoryStatus.Renamed);
        Assert.Single(renamed, result => result.Status == RenameCategoryStatus.DuplicateName);
        Assert.Equal(RenameCategoryStatus.DuplicateName, (await categories.RenameAsync(health, "BEAUTY")).Status);

        Assert.Equal((2, 1), await CountProductsAsync("item tree", "TREE-1"));
        Assert.Equal((0, 0), await CountProductsAsync("item other", null));
        Guid[] direct = [.. (await categories.FindAsync(skincare, null))!.Products.Select(product => product.Id)];
        Assert.Equal(2, (await categories.MoveProductsAsync(skincare, suncare, direct))!.Count);
        Assert.Equal(3, (await categories.FindAsync(suncare, null))!.ProductsHere);

        async Task<AddCategoryResult> AddAsync(string name, int? parentId)
        {
            await using OrderingDbContext own = CreateContext();
            return await new CategoryStore(own).AddAsync(name, parentId);
        }

        async Task<(int Matching, int Listed)> CountProductsAsync(string search, string? after)
        {
            CategoryProducts found = (await categories.FindProductsAsync(skincare, search, after))!;
            return (found.Matching, found.Products.Count);
        }

        async Task<RenameCategoryResult> RenameAsync(int id)
        {
            await using OrderingDbContext own = CreateContext();
            return await new CategoryStore(own).RenameAsync(id, "Body");
        }
    }

    [Fact]
    public async Task Should_KeepEveryCategoryInTheTree_When_MovesHappenAtTheSameMoment()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var categories = new CategoryStore(db);
        int left = await AddAsync("Left", null), right = await AddAsync("Right", null);

        // Each move is allowed alone, but both together would put the two categories inside each other.
        for (int round = 0; round < 10; round++)
        {
            MoveCategoryResult[] crossed = await Task.WhenAll(MoveAsync(left, right), MoveAsync(right, left));
            Assert.Single(crossed, result => result.Status == MoveCategoryStatus.Moved);
            Assert.Single(crossed, result => result.Status == MoveCategoryStatus.Refused);
            int inner = (await categories.FindPathAsync(left)).Count == 2 ? left : right;
            Assert.Equal(MoveCategoryStatus.Moved, (await MoveAsync(inner, null)).Status);
        }

        // Two categories with one name cannot both reach the same parent.
        int leftSprays = await AddAsync("Sprays", left), rightSprays = await AddAsync("SPRAYS", right);
        MoveCategoryResult[] named = await Task.WhenAll(MoveAsync(leftSprays, null), MoveAsync(rightSprays, null));
        Assert.Single(named, result => result.Status == MoveCategoryStatus.Moved);
        Assert.Single(named, result => result.Status == MoveCategoryStatus.Refused);

        async Task<int> AddAsync(string name, int? parentId) =>
            (await categories.AddAsync(name, parentId)).Category!.Id;

        // The application retries this way when the database picks one of two requests to give up.
        async Task<MoveCategoryResult> MoveAsync(int id, int? parentId)
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new CategoryStore(own).MoveAsync(id, parentId, new CategoryMoveImpact(0, 0));
        }
    }

    [Fact]
    public async Task Should_KeepUsedRestrictionGroups_When_DeletingAndArchiving()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var groups = new RestrictionGroupStore(db);
        var products = new ProductStore(db, TimeProvider.System);
        int used = (await groups.AddAsync("Pharmacy-only"))!.Id;
        int unused = (await groups.AddAsync("Adults"))!.Id;
        Guid product = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        Assert.Null(await groups.AddAsync("PHARMACY-ONLY"));
        Assert.Equal(SetRestrictionGroupStatus.Set, await products.SetRestrictionGroupAsync(product, used));

        Assert.Equal(DeleteRestrictionGroupStatus.InUse, (await groups.DeleteAsync(used)).Status);
        Assert.Equal(DeleteRestrictionGroupStatus.Deleted, (await groups.DeleteAsync(unused)).Status);
        await groups.SetArchivedAsync(used, true);

        Assert.Equal(
            new RestrictionGroupSummary(used, "Pharmacy-only", true, 1, 0), Assert.Single(await groups.ListAsync()));
        Assert.Equal(used, (await products.FindAsync(product))!.RestrictionGroupId);
    }

    [Fact]
    public async Task Should_KeepOneWholeChoice_When_BrandsAreSavedAtTheSameMoment()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var lists = new ProductListStore(db);
        int[] brands = await AddAsync(ProductListKind.Brands), attributes = await AddAsync(ProductListKind.Attributes);
        Assert.Null(await lists.AddAsync(ProductListKind.Brands, "ENTRY 0"));
        Guid product = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;

        // The application's connection retries, and that allows a transaction only in one place.
        ProductClassification[] rivals =
        [
            .. brands.Select((brand, i) => new ProductClassification(
                null, attributes[..(i + 1)], brand, [.. brands.Where(other => other != brand)], null)),
            new ProductClassification(null, [], null, [], null)
        ];
        SetClassificationStatus[] results = await Task.WhenAll(rivals.Select(async rival =>
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new ProductClassificationStore(own).SetAsync(product, rival);
        }));

        Assert.All(results, result => Assert.Equal(SetClassificationStatus.Set, result));
        ProductClassification saved = (await new ProductClassificationStore(db).FindAsync(product))!;
        Assert.Equivalent(
            Assert.Single(rivals, rival => rival.PrimaryBrandId == saved.PrimaryBrandId), saved, strict: true);

        async Task<int[]> AddAsync(ProductListKind kind)
        {
            List<int> ids = [];
            for (int i = 0; i < 5; i++)
                ids.Add((await lists.AddAsync(kind, $"Entry {i}"))!.Id);
            return [.. ids];
        }
    }

    [Fact]
    public async Task Should_FilterClassificationAvailabilityByIdInBatches_WithoutScanningReferenceTables()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var lists = new ProductListStore(db);
        var catalog = new CatalogStore(db, TimeProvider.System);
        Guid product = (await catalog.TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        Guid other = (await catalog.TryAddAsync("SUN-201", "SPF50", 14m)).Item!.Id;

        int profile = (await lists.AddAsync(ProductListKind.Profiles, "Sun care"))!.Id;
        int primaryBrand = (await lists.AddAsync(ProductListKind.Brands, "SunCo"))!.Id;
        int altBrand = (await lists.AddAsync(ProductListKind.Brands, "OldCo"))!.Id;
        int supplier = (await lists.AddAsync(ProductListKind.Suppliers, "Uniphar"))!.Id;
        int ownedArchived = (await lists.AddAsync(ProductListKind.Attributes, "Owned archived"))!.Id;
        int newArchived = (await lists.AddAsync(ProductListKind.Attributes, "New archived"))!.Id;

        int batchOverflowCount = ProductClassificationStore.AvailabilityBatchSize + 5;
        List<ProductAttribute> attributes =
        [
            .. Enumerable.Range(0, batchOverflowCount).Select(i => new ProductAttribute
            {
                Name = $"Attr {i}",
                NormalizedName = NameRules.Normalize($"Attr {i}")
            })
        ];
        db.ProductAttributes.AddRange(attributes);
        await db.SaveChangesAsync();
        int[] activeAttributeIds = [.. attributes.Select(a => a.Id)];

        Assert.Equal(
            SetClassificationStatus.Set,
            await new ProductClassificationStore(db).SetAsync(
                product, new ProductClassification(null, [ownedArchived], null, [], null)));
        await lists.SetArchivedAsync(ProductListKind.Attributes, ownedArchived, true);
        await lists.SetArchivedAsync(ProductListKind.Attributes, newArchived, true);

        var recorder = new SqlCommandRecorder();
        await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
            .AddInterceptors(recorder)
            .Options);
        var store = new ProductClassificationStore(own);
        int[] requestedAttributes = [.. activeAttributeIds.Append(ownedArchived).Order()];
        var chosen = new ProductClassification(profile, requestedAttributes, primaryBrand, [altBrand], supplier);

        Assert.Equal(SetClassificationStatus.Set, await store.SetAsync(product, chosen));

        string[] referenceTables = ["[ProductProfiles]", "[ProductAttributes]", "[Brands]", "[Suppliers]"];
        string[] referenceQueries =
        [
            .. recorder.Commands.Where(sql => referenceTables.Any(table => sql.Contains(table, StringComparison.Ordinal)))
        ];
        // 1 query each for Profiles, Brands, Suppliers + 2 batched queries for 505 newly requested Attributes.
        Assert.Equal(5, referenceQueries.Length);
        Assert.All(referenceQueries, sql =>
        {
            Assert.Contains("COUNT(", sql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("WHERE", sql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("[Id]", sql, StringComparison.Ordinal);
        });

        // Rejects an archived or missing attribute in the second batch.
        Assert.Equal(
            SetClassificationStatus.EntryNotAvailable,
            await store.SetAsync(other, new ProductClassification(null, [.. activeAttributeIds, newArchived], null, [], null)));
        Assert.Equal(
            SetClassificationStatus.EntryNotAvailable,
            await store.SetAsync(other, new ProductClassification(null, [.. activeAttributeIds, 999_999], null, [], null)));

        // Re-saving only already-owned entries skips reference-table queries entirely.
        recorder.Commands.Clear();
        Assert.Equal(SetClassificationStatus.Set, await store.SetAsync(product, chosen));
        Assert.DoesNotContain(
            recorder.Commands,
            sql => referenceTables.Any(table => sql.Contains(table, StringComparison.Ordinal)));

        // Missing product short-circuits on the locking UPDATE.
        recorder.Commands.Clear();
        Assert.Equal(SetClassificationStatus.ProductNotFound, await store.SetAsync(Guid.NewGuid(), chosen));
        string onlyCommand = Assert.Single(recorder.Commands);
        Assert.Contains("UPDATE", onlyCommand, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[CatalogItems]", onlyCommand, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Should_FindTheProduct_When_SearchingByEveryPart()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var lists = new ProductListStore(db);
        var categories = new CategoryStore(db);
        var catalog = new CatalogStore(db, TimeProvider.System);
        int skincare = (await categories.AddAsync("Skincare", null)).Category!.Id;
        int suncare = (await categories.AddAsync("Suncare", skincare)).Category!.Id;
        int primary = (await lists.AddAsync(ProductListKind.Brands, "OldCo"))!.Id;
        int other = (await lists.AddAsync(ProductListKind.Brands, "SunCo"))!.Id;
        int supplier = (await lists.AddAsync(ProductListKind.Suppliers, "Uniphar"))!.Id;
        Guid product = (await catalog.TryAddAsync("SUN-200", "SPF30 Lotion", 12m, suncare)).Item!.Id;
        await catalog.TryAddAsync("SUN-300", "SPF50 Lotion", 14m);
        Assert.Equal(SetClassificationStatus.Set, await new ProductClassificationStore(db).SetAsync(
            product, new ProductClassification(null, [], primary, [other], supplier)));
        var products = new ProductSearchStore(db);
        CategoryTree tree = await categories.LoadTreeAsync(CancellationToken.None);

        ProductMatch found = Assert.Single((await products.SearchAsync(
            new ProductSearch("spf30 sun", other, supplier, skincare), null, tree)).Items);
        Assert.Equal(("SUN-200", "OldCo"), (found.Item.Sku, found.PrimaryBrand));
        Assert.Equal(["Skincare", "Suncare"], found.CategoryPath);

        ProductMatches rest = await products.SearchAsync(new ProductSearch("lotion"), "SUN-200", tree);
        Assert.Equal((2, "SUN-300"), (rest.Matching, Assert.Single(rest.Items).Item.Sku));
    }

    [Fact]
    public async Task Should_SaveNothing_When_AChosenEntryIsDeletedAfterItWasChecked()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var lists = new ProductListStore(db);
        int supplier = (await lists.AddAsync(ProductListKind.Suppliers, "Uniphar"))!.Id;
        int vegan = (await lists.AddAsync(ProductListKind.Attributes, "Vegan"))!.Id;
        Guid product = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
            .AddInterceptors(new BeforeSaveInterceptor(() => lists.DeleteAsync(ProductListKind.Attributes, vegan)))
            .Options);

        SetClassificationStatus status = await new ProductClassificationStore(own)
            .SetAsync(product, new ProductClassification(null, [vegan], null, [], supplier));

        Assert.Equal(SetClassificationStatus.EntryNotAvailable, status);
        Assert.Empty(await lists.ListAsync(ProductListKind.Attributes));
        Assert.Null((await new ProductClassificationStore(db).FindAsync(product))!.SupplierId);
    }

    [Fact]
    public async Task Should_KeepPermissionsPerRepAndInactive_When_AGroupIsArchivedAndRestored()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var groups = new RestrictionGroupStore(db);
        var permissions = new RestrictionPermissionStore(db);
        int group = (await groups.AddAsync("Pharmacy-only"))!.Id;
        // Subject ids are case-sensitive, so these are two people.
        await new RepStore(db).SaveAsync(new StaffMember("rep-a", "Colm", null));
        await using OrderingDbContext other = CreateContext();
        await new RepStore(other).SaveAsync(new StaffMember("REP-A", "Aoife", null));
        await permissions.GrantAsync("rep-a", group);
        Assert.Equal(["Pharmacy-only"], (await permissions.ListActiveAsync())["rep-a"]);
        Assert.Null(Assert.Single(await permissions.ListForRepAsync("REP-A")).IsActive);

        Assert.Equal(DeleteRestrictionGroupStatus.InUse, (await new RestrictionGroupStore(other).DeleteAsync(group)).Status);
        await groups.SetArchivedAsync(group, true);
        await groups.SetArchivedAsync(group, false);
        Assert.False(Assert.Single(await permissions.ListForRepAsync("rep-a")).IsActive);

        await permissions.GrantAsync("rep-a", group);
        Assert.True(Assert.Single(await permissions.ListForRepAsync("rep-a")).IsActive);
        await permissions.RemoveAsync("rep-a", group);
        Assert.Empty(await db.RestrictionPermissions.ToListAsync());
    }
}
