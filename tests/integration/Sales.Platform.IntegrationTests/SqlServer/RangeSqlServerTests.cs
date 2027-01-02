using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Platform.IntegrationTests.SqlServer;

/// <summary>Covers product ranges and replacements, on SQL Server.</summary>
public sealed class RangeSqlServerTests(OrderingSqlServer sqlServer) : OrderingSqlServerTestBase(sqlServer)
{
    [Fact]
    public async Task Should_SaveOneManagersRangesAndLabelTheRest_When_ManagersRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        await new RepStore(db).SaveAsync(new StaffMember("rep-a", "Colm", null));
        var catalog = new CatalogStore(db, TimeProvider.System);
        var ranges = new ProductRangeStore(db);
        List<int> ids = [];
        for (int i = 0; i < 4; i++)
        {
            Guid product = (await catalog.TryAddAsync($"SUN-{i}", $"Lotion {i}", 1m)).Item!.Id;
            ids.Add((await ranges.CreateAsync($"Range {i}", new HashSet<Guid> { product })).Range!.Id);
        }

        bool[] saved = await Task.WhenAll(ids.Select(async id =>
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new AssignedRangeStore(own).SetAsync("rep-a", [id], []);
        }));

        Assert.Single(saved, wasSaved => wasSaved);
        string kept = Assert.Single((await new AssignedRangeStore(db).ListActiveAsync())["rep-a"]);
        string lotion = kept.Replace("Range", "Lotion", StringComparison.Ordinal);
        var products = new RepProductStore(db, TimeProvider.System);
        Assert.Equal(lotion, Assert.Single((await products.SearchAsync("rep-a", "lotion", excludeOutside: true)).Items).Name);
        Assert.Equal(
            lotion, Assert.Single((await products.SearchAsync("rep-a", "lotion")).Items, item => !item.IsOutsideRanges).Name);
        Assert.Equal(3, (await products.ReadCountableAsync("rep-a")).Count(item => item.IsOutsideRanges));
        Assert.Equal(kept, Assert.Single(await products.ReadRangesAsync("rep-a"), range => !range.IsOutside).Name);
        Assert.All((await products.SearchAsync(null, "lotion")).Items, item => Assert.False(item.IsOutsideRanges));
    }

    [Fact]
    public async Task Should_KeepRangeNamesAndProductsUnique_When_RequestsRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var catalog = new CatalogStore(db, TimeProvider.System);
        List<Guid> products = [];
        for (int i = 0; i < 6; i++)
            products.Add((await catalog.TryAddAsync($"SUN-{i}", $"Lotion {i}", 1m)).Item!.Id);

        CreateRangeResult[] created = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            await using OrderingDbContext own = CreateContext();
            return await new ProductRangeStore(own).CreateAsync(
                i % 2 == 0 ? "Summer 2027" : "SUMMER 2027", new HashSet<Guid> { products[0] });
        }));
        RangeSummary range = Assert.Single(created, result => result.Status == ChangeRangeStatus.Done).Range!;
        Assert.Equal(5, created.Count(result => result.Status == ChangeRangeStatus.DuplicateName));

        AddToRangeResult[] added = await Task.WhenAll(Enumerable.Range(1, 5).Select(async i =>
        {
            // The application's own context retries too, which the store relies on when changes block each other.
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new ProductRangeStore(own).AddProductsAsync(range.Id, products.Take(i + 1).ToHashSet());
        }));
        Assert.Equal(5, added.Sum(result => result.Range!.Added));
        var ranges = new ProductRangeStore(db);
        Assert.Equal([new RangeAvailability(range with { ProductCount = 6 }, 6)], await ranges.ListAsync());
        Assert.Equal(
            [new ProductRangeChoice(range.Id, range.Name, true)], await ranges.ListForProductAsync(products[1]));

        CategoryTree tree = await new CategoryStore(db).LoadTreeAsync(CancellationToken.None);
        Assert.Equal(6, (await new ProductSearchStore(db).SearchAsync(
            new ProductSearch(InRangeId: range.Id), null, tree)).Matching);
        var repProducts = new RepProductStore(db, TimeProvider.System);
        Assert.Equal([new RepRange(range.Id, range.Name)], await repProducts.ReadRangesAsync("rep-a"));
        Assert.Equal(6, (await repProducts.SearchAsync("rep-a", "lotion", rangeId: range.Id)).Items.Count);

        CreateRangeResult[] copied = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            await using OrderingDbContext own = CreateContext();
            return await new ProductRangeStore(own).CopyAsync(range.Id, "Summer 2028");
        }));
        Assert.Equal(6, Assert.Single(copied, result => result.Status == ChangeRangeStatus.Done).Range!.ProductCount);
        Assert.Equal(5, copied.Count(result => result.Status == ChangeRangeStatus.DuplicateName));
        Assert.Equal([6, 6], (await ranges.ListAsync()).Select(r => r.Range.ProductCount));

        // An archived range gives its name back.
        await db.ProductRanges.ExecuteUpdateAsync(r => r.SetProperty(x => x.IsArchived, true));
        Assert.Equal(ChangeRangeStatus.Done, (await ranges.CreateAsync(range.Name, products.ToHashSet())).Status);
    }

    [Fact]
    public async Task Should_KeepTheProductOnSale_When_ItsRangesAreArchivedAtOnceExpectingItToStay()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        Guid product = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        var ranges = new ProductRangeStore(db);
        List<int> ids = [];
        for (int i = 0; i < 4; i++)
            ids.Add((await ranges.CreateAsync($"Range {i}", new HashSet<Guid> { product })).Range!.Id);

        ArchiveRangeResult[] archived = await Task.WhenAll(ids.Select(async id =>
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new RangeArchiveStore(own, TimeProvider.System)
                .ArchiveAsync(id, new RangeArchiveImpact(Unavailable: 0, StayOnSale: 1));
        }));

        Assert.Equal(3, archived.Count(result => result.Status == ArchiveRangeStatus.Archived));
        Assert.Single(archived, result => result.Status == ArchiveRangeStatus.ImpactChanged);
        int last = Assert.Single(await ranges.ListAsync()).Range.Id;
        var store = new RangeArchiveStore(db, TimeProvider.System);
        RangeArchivePreview preview = (await store.PreviewAsync(last)).Preview!;
        Assert.Equal((new RangeArchiveImpact(1, 0), 0), (preview.Impact, preview.OpenOrders));
        Assert.Equal(new UnavailableProduct(product, "SUN-200", "SPF30", 0, 0, 0), Assert.Single(preview.Products));
        Assert.Equal(ArchiveRangeStatus.Archived, (await store.ArchiveAsync(last, preview.Impact)).Status);
        Assert.Equal(ProductAvailability.Unavailable,
            (await new ProductStore(db, TimeProvider.System).FindAsync(product))!.Availability);
    }

    [Fact]
    public async Task Should_PutNoNewProductInAnArchivedRange_When_ArchivingRacesWithAddingOne()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        int category = (await new CategoryStore(db).AddAsync("Suncare", null)).Category!.Id;
        Guid first = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("SUN-0", "First", 1m)).Item!.Id;
        var ranges = new ProductRangeStore(db);
        const int rounds = 5;

        for (int round = 0; round < rounds; round++)
        {
            int range = (await ranges.CreateAsync($"Closing {round}", new HashSet<Guid> { first })).Range!.Id;
            string sku = $"SUN-NEW-{round}";
            RangeArchiveImpact impact =
                (await new RangeArchiveStore(db, TimeProvider.System).PreviewAsync(range)).Preview!.Impact;

            Task<ArchiveRangeResult> archive = WithOwnContextAsync(own =>
                new RangeArchiveStore(own, TimeProvider.System).ArchiveAsync(range, impact));
            Task<object?> product = WithOwnContextAsync(own => new CategoryStore(own).ChangeIfActiveAsync<object>(
                category,
                async (_, cancellation) => await new CatalogStore(own, TimeProvider.System)
                    .TryAddAsync(sku, "Added", 1m, category, rangeId: range, cancellationToken: cancellation)));
            await Task.WhenAll(archive, product);

            // Either the range was archived first and refused the product, or the product came first and archiving
            // was refused, because it would affect more than was expected.
            bool isArchived = (await archive).Status == ArchiveRangeStatus.Archived;
            Assert.Equal(isArchived, ((CatalogCreateResult)(await product)!).IsRangeNotActive);
            Assert.Equal(isArchived ? 1 : 2, (await ranges.FindAsync(range))!.ProductCount);
            Assert.Equal(!isArchived, await db.CatalogItems.AnyAsync(item => item.Sku == sku));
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
    public async Task Should_MakeOneRangeActive_When_RangesWithTheSameNameAreUnarchivedAtOnce()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        Guid product = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        var ranges = new ProductRangeStore(db);
        List<int> ids = [];
        for (int i = 0; i < 4; i++)
        {
            ids.Add((await ranges.CreateAsync("Summer 2026", new HashSet<Guid> { product })).Range!.Id);
            await db.ProductRanges.ExecuteUpdateAsync(r => r.SetProperty(x => x.IsArchived, true));
        }

        UnarchiveRangeResult[] results = await Task.WhenAll(ids.Select(async id =>
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new RangeArchiveStore(own, TimeProvider.System).UnarchiveAsync(id);
        }));

        UnarchivedRange active = Assert.Single(results, result => result.Status == UnarchiveRangeStatus.Active).Range!;
        Assert.Equal(1, active.BackOnSale);
        Assert.Equal(3, results.Count(result => result.Status == UnarchiveRangeStatus.DuplicateName));
        Assert.Equal(active.Id, Assert.Single(await ranges.ListAsync()).Range.Id);
        Assert.Equal(ProductAvailability.Active,
            (await new ProductStore(db, TimeProvider.System).FindAsync(product))!.Availability);
    }

    [Fact]
    public async Task Should_LinkOneWayOnly_When_TwoProductsAreLinkedBothWaysAtOnce()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var catalog = new CatalogStore(db, TimeProvider.System);
        Guid old = (await catalog.TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        Guid replacement = (await catalog.TryAddAsync("SUN-300", "SPF30 v2 200ml", 12m)).Item!.Id;

        LinkReplacementStatus[] results = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            var store = new ProductReplacementStore(own);
            return i % 2 == 0 ? await store.LinkAsync(old, replacement) : await store.LinkAsync(replacement, old);
        }));

        Assert.Equal(3, results.Count(status => status == LinkReplacementStatus.Linked));
        Assert.Equal(3, results.Count(status => status == LinkReplacementStatus.LinkedTheOtherWay));
        ProductReplacement link = Assert.Single(await db.ProductReplacements.AsNoTracking().ToListAsync());

        // The queries that name replacements run on SQL Server too.
        await new ProductStore(db, TimeProvider.System).MarkAsync(link.ProductId, ProductAvailability.Discontinuing);
        string name = link.ProductId == old ? "SPF30 v2 200ml" : "SPF30";
        Assert.Equal([name], (await catalog.FindByIdAsync(link.ProductId))!.ReplacedBy);
        Assert.Equal([name], Assert.Single(await new RepProductStore(db, TimeProvider.System)
            .ReadAsync("rep-a", [link.ProductId])).Replacements.Select(product => product.Name));
        Assert.Equal([name], (await new ProductRetirementStore(db, TimeProvider.System).PreviewAsync(link.ProductId))
            .Preview!.Product.ReplacedBy.Select(product => product.Name));
        Assert.Single((await new ProductReplacementStore(db).FindAsync(link.ReplacementId)).Replaces);
    }

    [Fact]
    public async Task Should_LeaveTheProductInOneRange_When_ItIsRemovedFromEachAtOnceWithoutConsent()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        Guid product = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        var ranges = new ProductRangeStore(db);
        List<int> ids = [];
        for (int i = 0; i < 4; i++)
            ids.Add((await ranges.CreateAsync($"Range {i}", new HashSet<Guid> { product })).Range!.Id);

        RemoveFromRangeResult[] removed = await Task.WhenAll(ids.Select(async id =>
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new ProductRangeStore(own).RemoveProductAsync(id, product, allowUnavailable: false);
        }));

        Assert.Equal(3, removed.Count(result => result.Range is { WasRemoved: true, IsUnavailable: false }));
        Assert.Single(removed, result => result.Status == ChangeRangeStatus.WouldBecomeUnavailable);
        int last = Assert.Single(await db.RangeProducts.ToListAsync()).RangeId;
        var store = new ProductStore(db, TimeProvider.System);
        Assert.Equal(ProductAvailability.Active, (await store.FindAsync(product))!.Availability);
        Assert.Equal(MarkProductStatus.Marked, await store.MarkAsync(product, ProductAvailability.Discontinuing));
        Assert.Equal(ProductAvailability.Discontinuing, (await store.FindAsync(product))!.Availability);

        var retirement = new ProductRetirementStore(db, TimeProvider.System);
        ProductRetirementPreview preview = (await retirement.PreviewAsync(product)).Preview!;
        Assert.Equal(new UnavailableProduct(product, "SUN-200", "SPF30", 0, 0, 0), preview.Product);
        Assert.Single(preview.Ranges);
        Assert.Equal(RetireProductStatus.Retired, await retirement.RetireAsync(product));
        Assert.Equal(ProductAvailability.Unavailable, (await store.FindAsync(product))!.Availability);
        await store.MarkAsync(product, ProductAvailability.Active, bringBack: true);
        Assert.Equal(ProductAvailability.Active, (await store.FindAsync(product))!.Availability);

        Assert.True((await ranges.RemoveProductAsync(last, product, allowUnavailable: true)).Range!.IsUnavailable);
        Assert.Equal(ProductAvailability.Unavailable, (await store.FindAsync(product))!.Availability);
        var repProducts = new RepProductStore(db, TimeProvider.System);
        Assert.False(Assert.Single((await repProducts.SearchAsync("rep-a", "spf30")).Items).IsOrderable);
        Assert.Empty((await repProducts.SearchAsync("rep-a", null, excludeUnavailable: true)).Items);
        CategoryTree tree = await new CategoryStore(db).LoadTreeAsync(CancellationToken.None);
        Assert.Equal(0, (await new ProductSearchStore(db).SearchAsync(new ProductSearch("spf30"), null, tree)).Matching);
    }

    [Fact]
    public async Task Should_KeepOneProposalAndOneDecision_When_SeveralAreMadeAtOnce()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int master = (await customers.AddLocationAsync(customer, "Head office", town)).Location!.Id;
        int branch = (await customers.AddLocationAsync(customer, "Branch", town)).Location!.Id;
        await db.Locations.Where(l => l.Id == branch)
            .ExecuteUpdateAsync(l => l.SetProperty(x => x.MasterLocationId, master));
        StaffMember colm = new("colm", "Colm", null);
        Assert.Equal(AssignStatus.Assigned, await CoverageOn(db).AssignAsync(
            new PlaceKey(CoverageLevel.Location, master), colm, "manager", [new ExpectedMove(null, 1)]));
        Guid product = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("GIFT-1", "Gift set", 12m)).Item!.Id;
        ProductRange[] ranges =
        [
            .. new[] { "Christmas", "Everyday" }.Select(name => new ProductRange
            {
                Name = name,
                NormalizedName = name.ToUpperInvariant(),
                Products = [new RangeProduct { ProductId = product }]
            })
        ];
        db.ProductRanges.AddRange(ranges);
        await db.SaveChangesAsync();
        (int christmas, int everyday) = (ranges[0].Id, ranges[1].Id);
        db.AgreedRanges.Add(new AgreedRange
        {
            MasterLocationId = master, RangeId = everyday, AgreedAtUtc = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        // Two copies of one call race with two other calls that propose the same.
        CallSubmission[] calls =
        [
            .. Enumerable.Range(0, 3).Select(_ => new CallSubmission(Guid.NewGuid(), CallChannel.InPerson, "Initial", [], [])
            {
                RangeChanges = [new(christmas, RangeChangeKind.Assign), new(everyday, RangeChangeKind.Remove)]
            })
        ];
        SaveCallResult[] saved = await Task.WhenAll(new[] { calls[0], calls[0], calls[1], calls[2] }.Select(async call =>
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await CallsOn(own).SaveAsync(master, colm.Id, call);
        }));

        Assert.Equal(saved[0], saved[1]);
        Assert.Single(new[] { saved[0], saved[2], saved[3] }, result => result.Status == SaveCallStatus.Saved);
        Assert.Equal(2, new[] { saved[0], saved[2], saved[3] }.Count(result => result.Status == SaveCallStatus.RangesChanged));
        int call = Assert.Single(await db.Calls.Select(c => c.Id).ToListAsync());

        // Every page that shows the proposal reads it from SQL Server.
        WaitingRangeProposals waiting = await new RangeProposalStore(db, TimeProvider.System).ListWaitingAsync();
        Assert.Equal(1, waiting.Count);
        WaitingRangeProposal proposal = Assert.Single(waiting.Items);
        Assert.Equal(("Christmas", "Everyday"), (Assert.Single(proposal.Assign).Name, Assert.Single(proposal.Remove).Name));
        Assert.All((await CallsOn(db).ReadReviewedRangesAsync(master, colm.Id))!, range => Assert.True(range.IsWaiting));
        var products = new RepProductStore(db, TimeProvider.System);
        SavedCallRecord record = (await new SavedRecordStore(
            db, CoverageOn(db), products, new OrderCutOff(Options.Create(new OrderCutOffOptions()), TimeProvider.System)).ReadCallAsync(master, colm.Id, call))!;
        Assert.Equal(["Christmas", "Everyday"], record.RangeReview!.Changes.Select(change => change.Name));
        Assert.Equal(CorrectCallStatus.Corrected, await new CallCorrectionStore(db, products).CorrectAsync(
            master, colm.Id, call, new CallCorrection(0, CallChannel.InPerson, "Initial", []) { RangeIds = [christmas] }));
        Assert.Equal(1, await db.Set<ProposedRangeChange>().CountAsync());

        // Two people confirm it, with two copies each, while the rep corrects the call again.
        RangeDecision[] confirm = [new(christmas, true, null)];
        Task<DecideProposalStatus>[] confirming =
            [.. Enumerable.Range(0, 4).Select(i => DecideAsync($"office-{i % 2}", confirm))];
        Task<DecideProposalStatus> rejecting = DecideAsync("office-2", [new(christmas, false, "Too late")]);
        Task<CorrectCallStatus> correcting = CorrectAsync();
        DecideProposalStatus[] confirmed = await Task.WhenAll(confirming);
        Assert.Single(confirmed.Append(await rejecting).Distinct(), DecideProposalStatus.Decided);
        Assert.Contains(await correcting, new[] { CorrectCallStatus.Corrected, CorrectCallStatus.Changed });
        bool isConfirmed = await rejecting == DecideProposalStatus.Changed;
        Assert.All(confirmed, status => Assert.Equal(
            isConfirmed ? DecideProposalStatus.Decided : DecideProposalStatus.Changed, status));
        RangeProposalDetails decided = (await new RangeProposalStore(db, TimeProvider.System).FindAsync(proposal.Id))!;
        Assert.Equal(isConfirmed ? RangeProposalStatus.Confirmed : RangeProposalStatus.Rejected, decided.Status);
        Assert.Equal(
            isConfirmed ? ["Everyday", "Christmas"] : ["Everyday"], decided.AgreedRanges.Select(range => range.Name));

        // The order pad of the branch has the decision at once. The product is listed in the older range only.
        RepProductMatches pad = await products.SearchAsync(
            colm.Id, "gift", excludeUnavailable: true, locationId: branch, separateAgreed: true);
        Assert.Equal(decided.AgreedRanges.Select(range => range.Name), pad.Agreed.Select(range => range.Name));
        Assert.Equal(product, Assert.Single(pad.Agreed.SelectMany(range => range.Items)).Id);
        Assert.Empty(pad.Items);

        async Task<DecideProposalStatus> DecideAsync(string user, RangeDecision[] decisions)
        {
            await using OrderingDbContext own = CreateContext();
            return await new RangeProposalStore(own, TimeProvider.System).DecideAsync(proposal.Id, user, decisions);
        }

        async Task<CorrectCallStatus> CorrectAsync()
        {
            await using OrderingDbContext own = CreateContext();
            return await new CallCorrectionStore(own, new RepProductStore(own, TimeProvider.System)).CorrectAsync(
                master, colm.Id, call, new CallCorrection(1, CallChannel.Phone, null, []) { RangeIds = [christmas] });
        }

        static CallStore CallsOn(OrderingDbContext context) =>
            new(context, CoverageOn(context), new RepProductStore(context, TimeProvider.System), TimeProvider.System);

        static CoverageStore CoverageOn(OrderingDbContext context) =>
            new(context, new GeographyStore(context), new RepStore(context), TimeProvider.System);
    }
}
