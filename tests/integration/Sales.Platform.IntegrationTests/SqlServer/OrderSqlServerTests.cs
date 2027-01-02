using System.Data.Common;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Sales.Api;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Orders;
using Sales.Api.Features.SelfService;
using Sales.Api.Features.Tablet;
using Sales.Api.Features.Visits;
using CapturedOrder = Sales.Api.Features.Tablet.CapturedOrder;

namespace Sales.Platform.IntegrationTests.SqlServer;

/// <summary>Covers orders, and starting the application, on SQL Server.</summary>
public sealed class OrderSqlServerTests(OrderingSqlServer sqlServer) : OrderingSqlServerTestBase(sqlServer)
{
    [Fact]
    public async Task Should_KeepItemsAndOrders_When_ApplicationRestarts()
    {
        CatalogItemSummary? item;
        OrderSummary? order;
        await using (WebApplicationFactory<SalesApiEntryPoint> firstRun = CreateFactory("Development"))
        {
            using HttpClient admin = CreateClient(firstRun, "admin|api|SysAdmin");
            using HttpResponseMessage itemResponse = await admin.PostAsJsonAsync(
                "/api/v1/catalog/items",
                new CreateCatalogItemRequest("SKU-400", "Added item", 12.34m));
            item = await itemResponse.Content.ReadFromJsonAsync<CatalogItemSummary>();

            using HttpClient alice = CreateClient(firstRun, "alice|api");
            using HttpResponseMessage orderResponse = await alice.PostAsJsonAsync(
                "/api/v1/orders",
                new CreateOrderRequest(item!.Id, 3));
            order = await orderResponse.Content.ReadFromJsonAsync<OrderSummary>();
        }

        await using WebApplicationFactory<SalesApiEntryPoint> secondRun = CreateFactory("Development");
        using HttpClient client = CreateClient(secondRun, "alice|api");

        List<CatalogItemSummary>? items = await client.GetFromJsonAsync<List<CatalogItemSummary>>("/api/v1/catalog/items");
        List<OrderSummary>? orders = await client.GetFromJsonAsync<List<OrderSummary>>("/api/v1/orders");

        Assert.Equal(["SKU-100", "SKU-200", "SKU-300", "SKU-400"], items!.Select(i => i.Sku));
        Assert.Equal(item, items![^1]);
        Assert.Equal(37.02m, order!.TotalPrice);
        Assert.Equal(order, Assert.Single(orders!));
    }

    [Fact]
    public async Task Should_SeparateCustomers_When_SubjectIdsDifferOnlyByCase()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var store = new OrderStore(db, TimeProvider.System);
        OrderSummary lower = await store.CreateAsync("customer-a", Guid.NewGuid(), "Item", 1, 1m);
        await store.CreateAsync("CUSTOMER-A", Guid.NewGuid(), "Item", 1, 1m);

        OrderPage page = await store.ListForUserAsync("customer-a", includeAll: false);

        Assert.Equal(lower, Assert.Single(page.Items));
    }

    [Fact]
    public async Task Should_ListEveryRowOnceInOrder_When_FollowingCursors()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var catalog = new CatalogStore(db, TimeProvider.System);
        // Punctuation and digits sort differently under SQL Server's default collation.
        string[] skus = ["A-1", "A1", "A_1", "AB", "A-B", "10", "9"];
        foreach (string sku in skus)
            await catalog.TryAddAsync(sku, "Item", 1m);

        var orders = new OrderStore(db, new FakeTimeProvider(FixedUtcNow));
        List<Guid> created = [];
        for (int i = 0; i < 5; i++)
            created.Add((await orders.CreateAsync("alice", Guid.NewGuid(), "Item", 1, 1m)).Id);

        List<string> listedSkus = [];
        string? cursor = null;
        do
        {
            CatalogPage page = await catalog.ListAsync(limit: 2, cursor);
            listedSkus.AddRange(page.Items.Select(item => item.Sku));
            cursor = page.NextCursor;
        } while (cursor is not null && listedSkus.Count < 100);

        List<Guid> listedOrders = [];
        do
        {
            OrderPage page = await orders.ListForUserAsync("alice", includeAll: false, limit: 2, cursor);
            listedOrders.AddRange(page.Items.Select(order => order.Id));
            cursor = page.NextCursor;
        } while (cursor is not null && listedOrders.Count < 100);

        Assert.Equal(skus.Order(StringComparer.Ordinal), listedSkus);
        Assert.Equal(created.AsEnumerable().Reverse(), listedOrders);
    }

    [Fact]
    public async Task Should_KeepOneMultiBranchOrder_When_ItIsStartedAndChangedAtOnce()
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
        int arklow = (await customers.AddLocationAsync(customer, "Arklow", town)).Location!.Id;
        int bray = (await customers.AddLocationAsync(customer, "Bray", town)).Location!.Id;
        await db.Locations.Where(l => l.Id != master)
            .ExecuteUpdateAsync(l => l.SetProperty(x => x.MasterLocationId, master));
        StaffMember colm = new("colm", "Colm", null);
        Assert.Equal(AssignStatus.Assigned, await new CoverageStore(db, geography, new RepStore(db), TimeProvider.System)
            .AssignAsync(new PlaceKey(CoverageLevel.Location, master), colm, "manager", [new ExpectedMove(null, 1)]));
        var catalog = new CatalogStore(db, TimeProvider.System);
        Guid balm = (await catalog.TryAddAsync("BALM-1", "Balm", 12m)).Item!.Id;
        Guid oil = (await catalog.TryAddAsync("OIL-1", "Oil", 12m)).Item!.Id;

        await AssertDoneAsync(Enumerable.Repeat<Func<MultiBranchOrderStore, Task<MultiBranchStatus>>>(
            store => store.SetBranchesAsync(master, colm.Id, [arklow, bray]), 3));
        await AssertDoneAsync(new[] { balm, oil, balm }.Select(product => new Func<MultiBranchOrderStore, Task<MultiBranchStatus>>(store =>
            store.SetLineAsync(master, colm.Id, product, 24m, UnitOfMeasure.Each, [new BranchQuantity(bray, 12m)]))));

        OpenMultiBranchOrder order = (await StoreOn(db).ReadAsync(master, colm.Id)).Order!;
        Assert.Equal([arklow, bray], order.ChosenIds);
        Assert.Equal([balm, oil], order.Lines.Select(line => line.ProductId));
        Assert.All(order.Lines, line => Assert.Equal(new BranchQuantity(bray, 12m), Assert.Single(line.Adjustments)));
        Assert.Equal(1, await db.MultiBranchOrders.CountAsync());

        // Copies of the request that saves the split make one draft for each branch between them.
        var reviewed = new ReviewedSplit(order.Id!.Value, order.Revision, order.ChosenIds);
        Assert.All(
            await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
            {
                await using OrderingDbContext own = CreateContext();
                return await StoreOn(own).SplitAsync(master, colm.Id, reviewed);
            })),
            result => Assert.Equal((MultiBranchStatus.Done, 2), result));
        Assert.Equal(
            [arklow, bray], await db.LocationOrders.OrderBy(o => o.LocationId).Select(o => o.LocationId).ToListAsync());
        Assert.False(await db.MultiBranchOrders.AnyAsync());
        Assert.False(await db.Set<MultiBranchOrderAdjustment>().AnyAsync());

        async Task AssertDoneAsync(IEnumerable<Func<MultiBranchOrderStore, Task<MultiBranchStatus>>> changes) =>
            Assert.All(
                await Task.WhenAll(changes.Select(async change =>
                {
                    await using OrderingDbContext own = CreateContext();
                    return await change(StoreOn(own));
                })),
                status => Assert.Equal(MultiBranchStatus.Done, status));

        static MultiBranchOrderStore StoreOn(OrderingDbContext context)
        {
            var calendar = new BusinessCalendar(TimeProvider.System);
            var products = new RepProductStore(context, TimeProvider.System);
            var coverage = new CoverageStore(
                context, new GeographyStore(context), new RepStore(context), TimeProvider.System);
            return new MultiBranchOrderStore(
                context, coverage, new ChainStore(context, coverage, products, calendar), products, calendar,
                TimeProvider.System);
        }
    }

    [Fact]
    public async Task Should_ReadTheWholeMultiBranchOrder_When_AProductIsAddedWhileItIsRead()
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
        int arklow = (await customers.AddLocationAsync(customer, "Arklow", town)).Location!.Id;
        await db.Locations.Where(l => l.Id == arklow)
            .ExecuteUpdateAsync(l => l.SetProperty(x => x.MasterLocationId, master));
        StaffMember colm = new("colm", "Colm", null);
        Assert.Equal(AssignStatus.Assigned, await new CoverageStore(db, geography, new RepStore(db), TimeProvider.System)
            .AssignAsync(new PlaceKey(CoverageLevel.Location, master), colm, "manager", [new ExpectedMove(null, 1)]));

        var catalog = new CatalogStore(db, TimeProvider.System);
        Guid balm = (await catalog.TryAddAsync("BALM-1", "Balm", 12m)).Item!.Id;
        Guid oil = (await catalog.TryAddAsync("OIL-1", "Oil", 12m)).Item!.Id;
        Assert.Equal(MultiBranchStatus.Done, await StoreOn(db).SetBranchesAsync(master, colm.Id, [arklow]));
        await AddAsync(balm);

        // The new product isn't there when the lines are read, but its adjustment is there when those are.
        var adding = new BeforeAdjustmentsAreRead(() => AddAsync(oil));
        await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString).AddInterceptors(adding).Options);

        OpenMultiBranchOrder order = (await StoreOn(own).ReadAsync(master, colm.Id)).Order!;

        Assert.True(adding.HasRun);
        Assert.Equal([balm, oil], order.Lines.Select(line => line.ProductId));
        Assert.All(order.Lines, line => Assert.Equal(new BranchQuantity(arklow, 12m), Assert.Single(line.Adjustments)));

        async Task AddAsync(Guid product)
        {
            await using OrderingDbContext other = CreateContext();
            Assert.Equal(MultiBranchStatus.Done, await StoreOn(other).SetLineAsync(
                master, colm.Id, product, 24m, UnitOfMeasure.Each, [new BranchQuantity(arklow, 12m)]));
        }

        static MultiBranchOrderStore StoreOn(OrderingDbContext context)
        {
            var calendar = new BusinessCalendar(TimeProvider.System);
            var products = new RepProductStore(context, TimeProvider.System);
            var coverage = new CoverageStore(
                context, new GeographyStore(context), new RepStore(context), TimeProvider.System);
            return new MultiBranchOrderStore(
                context, coverage, new ChainStore(context, coverage, products, calendar), products, calendar,
                TimeProvider.System);
        }
    }

    /// <summary>Does something once, just before the adjustments of a multi-branch order are read.</summary>
    private sealed class BeforeAdjustmentsAreRead(Func<Task> actAsync) : DbCommandInterceptor
    {
        public bool HasRun { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (!HasRun && command.CommandText.Contains("JOIN [MultiBranchOrderAdjustments]", StringComparison.Ordinal))
            {
                HasRun = true;
                await actAsync();
            }

            return result;
        }
    }

    [Fact]
    public async Task Should_RefuseToStartUntilMigrated_When_NotInDevelopment()
    {
        await using (WebApplicationFactory<SalesApiEntryPoint> unmigrated = CreateFactory("Production"))
        {
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => unmigrated.CreateClient());
            Assert.Contains("InitialCreate", error.Message);
            Assert.Contains("'ordering' migration bundle", error.Message);
        }

        await MigrateAsync();

        await using WebApplicationFactory<SalesApiEntryPoint> migrated = CreateFactory("Production");
        using HttpClient client = migrated.CreateClient();
        List<CatalogItemSummary>? items = await client.GetFromJsonAsync<List<CatalogItemSummary>>("/api/v1/catalog/items");
        Assert.Empty(items!);
    }

    [Fact]
    public async Task Should_KeepOneOrder_When_ABuyerStartsAndPlacesItAtTheSameTime()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int location = (await customers.AddLocationAsync(customer, "Murphy's Rathdrum", town)).Location!.Id;
        int mary = (await new ContactStore(db).AddAsync(customer, location, "Mary")).Contact!.Id;
        db.CustomerAccesses.Add(new CustomerAccess
        {
            ContactId = mary, LocationId = location, Email = "mary@example.org", RequestedBy = "manager",
            RequestedAtUtc = FixedUtcNow, State = AccessState.Active
        });
        await db.SaveChangesAsync();
        List<Guid> products = [];
        for (int i = 0; i < 4; i++)
            products.Add((await new CatalogStore(db, TimeProvider.System).TryAddAsync($"PLA-{i}", $"Plasters {i}", 2m)).Item!.Id);

        // Pages that each add a first product at the same time share the one order in progress.
        DraftOrderResult[] starts = await Task.WhenAll(products.Select(product => RunAsync((store, taker) =>
            store.StartAsync(location, taker, Guid.NewGuid(), new OrderEntry(product, 3m)))));
        int order = Assert.Single(starts.Select(start => start.OrderId).OfType<int>().Distinct());
        foreach (Guid product in products)
            Assert.Equal(DraftOrderStatus.Done,
                (await RunAsync((store, taker) => store.SetLineAsync(
                    new SetLineRequest(location, taker, order, new OrderEntry(product, 3m))))).Status);

        ReviewedLine[] reviewed = [.. products.Select(product => new ReviewedLine(product, 3m, 2m))];
        DraftOrderResult[] placed = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => RunAsync((store, taker) =>
            store.SubmitAsync(location, taker, order, reviewed))));
        Assert.All(placed, result => Assert.Equal(DraftOrderStatus.Done, result.Status));
        LocationOrder saved = await db.LocationOrders.AsNoTracking().Include(o => o.Lines).SingleAsync();
        Assert.Equal(
            (LocationOrderState.Pending, (string?)null, (int?)mary, 4),
            (saved.State, saved.RepId, saved.CustomerContactId, saved.Lines.Count));

        // Repeating it from several pages at once starts one new order, with each product once.
        OrderEntry[] entries = [.. products.Select(product => new OrderEntry(product, 3m))];
        DraftOrderResult[] repeats = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => RunAsync((store, taker) =>
            store.AddLinesAsync(location, taker.Buyer!, i % 2 == 0 ? entries : entries[..2]))));
        Assert.All(repeats, result => Assert.Equal(DraftOrderStatus.Done, result.Status));
        int next = Assert.Single(repeats.Select(result => result.OrderId).Distinct())!.Value;
        Assert.NotEqual(order, next);
        Assert.Equal(12m, await db.LocationOrderLines.Where(line => line.OrderId == next).SumAsync(line => line.Quantity));

        // An order always has one person who took it.
        db.LocationOrders.Add(new LocationOrder
        {
            LocationId = location, RepId = "rep-a", CustomerContactId = mary, State = LocationOrderState.Accepted, CapturedAtUtc = FixedUtcNow
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());

        async Task<DraftOrderResult> RunAsync(Func<DraftOrderStore, OrderTaker, Task<DraftOrderResult>> act)
        {
            await using OrderingDbContext own = CreateContext();
            CustomerAccess account = await own.CustomerAccesses.Include(a => a.Contact).Include(a => a.Location)
                .SingleAsync(a => a.ContactId == mary);
            return await act(new DraftOrderStore(
                own,
                new CoverageStore(own, new GeographyStore(own), new RepStore(own), TimeProvider.System),
                new RepProductStore(own, TimeProvider.System),
                TestCutOff.FarAway(),
                TimeProvider.System), OrderTaker.From(account));
        }
    }

    [Fact]
    public async Task Should_PlaceOneOrderForEachBranch_When_ABuyerPlacesThemMoreThanOnceAtTheSameTime()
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
        int arklow = (await customers.AddLocationAsync(customer, "Arklow", town)).Location!.Id;
        int bray = (await customers.AddLocationAsync(customer, "Bray", town)).Location!.Id;
        await db.Locations.Where(l => l.Id != master)
            .ExecuteUpdateAsync(l => l.SetProperty(x => x.MasterLocationId, master));
        int mary = (await new ContactStore(db).AddAsync(customer, master, "Mary")).Contact!.Id;
        db.CustomerAccesses.Add(new CustomerAccess
        {
            ContactId = mary, LocationId = master, Email = "mary@example.org", RequestedBy = "manager",
            RequestedAtUtc = FixedUtcNow, State = AccessState.Active
        });
        await db.SaveChangesAsync();
        Guid balm = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("BALM-1", "Balm", 12.5m)).Item!.Id;

        // Pages that start at the same time share the one order in progress.
        Assert.All(
            await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => RunAsync((orders, _, buyer) =>
                orders.SetBranchesAsync(master, OrderTaker.From(buyer), [arklow, bray])))),
            status => Assert.Equal(MultiBranchStatus.Done, status));
        Assert.Equal(MultiBranchStatus.Done, await RunAsync((orders, _, buyer) => orders.SetLineAsync(
            master, OrderTaker.From(buyer), balm, 24m, UnitOfMeasure.Each, [new BranchQuantity(bray, 12m)])));
        SplitReview review = (await RunAsync((_, placing, buyer) => placing.ReviewAsync(master, buyer))).Review!;
        Assert.Equal([arklow, bray], review.Branches.Select(branch => branch.BranchId));

        Assert.All(
            await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => RunAsync((_, placing, buyer) =>
                placing.PlaceAsync(master, buyer, review.Id, review.Seen)))),
            status => Assert.Equal(MultiBranchStatus.Done, status));
        List<LocationOrder> placed = await db.LocationOrders.AsNoTracking().Include(o => o.Lines)
            .OrderBy(o => o.LocationId).ToListAsync();
        Assert.Equal([(arklow, 24m), (bray, 12m)], placed.Select(o => (o.LocationId, Assert.Single(o.Lines).Quantity)));
        Assert.All(placed, o => Assert.Equal(LocationOrderState.Pending, o.State));
        Assert.False(await db.MultiBranchOrders.AnyAsync());

        // Their history has them as one entry, and each by itself for its branch.
        CustomerAccess reader = await db.CustomerAccesses.Include(a => a.Contact).SingleAsync(a => a.ContactId == mary);
        OrderCutOff far = TestCutOff.FarAway();
        HistoryEntry together = Assert.Single((await BuyerOrderHistory.ReadAsync(db, reader, far, null, null))!.Entries);
        Assert.Equal(["Arklow", "Bray"], together.Orders.Select(o => o.Location));
        HistoryEntry alone = Assert.Single((await BuyerOrderHistory.ReadAsync(db, reader, far, bray, null))!.Entries);
        Assert.Null(alone.TogetherId);
        Assert.Empty((await BuyerOrderHistory.ReadAsync(db, reader, far, null, together.Orders.Max(o => o.Id)))!.Entries);

        async Task<T> RunAsync<T>(Func<MultiBranchOrderStore, BuyerBranchOrderStore, CustomerAccess, Task<T>> act)
        {
            await using OrderingDbContext own = CreateContext();
            CustomerAccess account = await own.CustomerAccesses.Include(a => a.Contact).SingleAsync(a => a.ContactId == mary);
            var calendar = new BusinessCalendar(TimeProvider.System);
            var products = new RepProductStore(own, TimeProvider.System);
            var coverage = new CoverageStore(own, new GeographyStore(own), new RepStore(own), TimeProvider.System);
            var orders = new MultiBranchOrderStore(
                own, coverage, new ChainStore(own, coverage, products, calendar), products, calendar, TimeProvider.System);
            OrderCutOff cutOff = TestCutOff.FarAway();
            return await act(
                orders,
                new BuyerBranchOrderStore(
                    own, orders, new DraftOrderStore(own, coverage, products, cutOff, TimeProvider.System), cutOff,
                    Options.Create(new OnlineOrderOptions()), TimeProvider.System),
                account);
        }
    }

    [Fact]
    public async Task Should_TakeEveryOrder_When_TheyAreSubmittedAtOnceForMoreThanRemains()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int location = (await customers.AddLocationAsync(customer, "Murphy's Rathdrum", town)).Location!.Id;
        var coverage = new CoverageStore(db, geography, new RepStore(db), TimeProvider.System);
        var place = new PlaceKey(CoverageLevel.Location, location);
        AssignmentImpact impact = (await coverage.PreviewAsync(place, "rep-a"))!;
        Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
            place, new StaffMember("rep-a", "Colm", null), "manager",
            [.. impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count))]));
        Guid product = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("PLA-1", "Plasters", 2m)).Item!.Id;
        List<int> drafts = [];
        for (int i = 0; i < 4; i++)
            drafts.Add((await StoreOn(db).StartAsync(
                location, "rep-a", Guid.NewGuid(), new OrderEntry(product, 15m))).OrderId!.Value);
        var products = new ProductStore(db, TimeProvider.System);
        Assert.Equal(SetRunOutStatus.Set, await products.SetRunOutAsync(product, 40m, UnitOfMeasure.Each));
        Assert.Equal((ProductAvailability.RunOut, 40m), await ReadStateAsync());

        DraftOrderResult[] submitted = await Task.WhenAll(drafts.Select(async draft =>
        {
            await using OrderingDbContext own = CreateContext();
            return await StoreOn(own).SubmitAsync(location, "rep-a", draft, [new ReviewedLine(product, 15m, 2m)]);
        }));

        Assert.All(submitted, result => Assert.Equal(DraftOrderStatus.Done, result.Status));
        Assert.Equal((ProductAvailability.Unavailable, -20m), await ReadStateAsync());
        CategoryTree tree = await new CategoryStore(db).LoadTreeAsync(CancellationToken.None);
        Assert.Equal(0, (await new ProductSearchStore(db).SearchAsync(new ProductSearch("PLA-1"), null, tree)).Matching);

        await StoreOn(db).CancelAsync(location, "rep-a", drafts[0]);
        await StoreOn(db).CancelAsync(location, "rep-a", drafts[1]);
        Assert.Equal((ProductAvailability.RunOut, 10m), await ReadStateAsync());

        static DraftOrderStore StoreOn(OrderingDbContext own) => new(
            own,
            new CoverageStore(own, new GeographyStore(own), new RepStore(own), TimeProvider.System),
            new RepProductStore(own, TimeProvider.System),
            TestCutOff.FarAway(),
            TimeProvider.System);

        async Task<(ProductAvailability, decimal)> ReadStateAsync()
        {
            ProductRecord read = (await products.FindAsync(product))!;
            return (read.Availability, read.RunOut!.Remaining);
        }
    }

    [Fact]
    public async Task Should_NeverChangeAnAcceptedOrder_When_EditsRaceTheCutOff()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int location = (await customers.AddLocationAsync(customer, "Murphy's Rathdrum", town)).Location!.Id;
        await new RepStore(db).SaveAsync(new StaffMember("rep-a", "Colm", null));
        Guid product = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("PLA-1", "Plasters", 2m)).Item!.Id;
        DateTimeOffset submitted = DateTimeOffset.UtcNow.AddMinutes(-1);
        Guid retired = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("OLD-1", "Old plasters", 2m)).Item!.Id;
        int raced = await AddPendingAsync(submitted);
        int shortened = await AddPendingAsync(submitted.AddDays(-3));
        db.LocationOrderLines.Add(new LocationOrderLine { OrderId = shortened, ProductId = retired, Quantity = 4, UnitPrice = 2m });
        await db.SaveChangesAsync();
        await db.CatalogItems.Where(item => item.Id == retired)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.MarkedAs, ProductAvailability.Unavailable));
        int missed = await AddPendingAsync(submitted.AddDays(-2));

        // The reps' requests still see the cut-off ahead, as they would when they arrive just before it.
        var passed = new FakeTimeProvider(submitted.AddDays(1));
        Task<int>[] acceptances = [.. Enumerable.Range(0, 3).Select(async _ =>
        {
            await using OrderingDbContext own = CreateContext();
            return await new OrderAcceptanceStore(own, TestCutOff.At(17, passed), passed).AcceptDueAsync();
        })];
        Task<DraftOrderResult[]> shortenedEdits = EditAsync(shortened);
        DraftOrderResult[] edits = await EditAsync(raced);

        Task<DraftOrderResult[]> EditAsync(int order) => Task.WhenAll(Enumerable.Range(1, 6).Select(async i =>
        {
            await using OrderingDbContext own = CreateContext();
            var coverage = new CoverageStore(own, new GeographyStore(own), new RepStore(own), TimeProvider.System);
            return await new DraftOrderStore(
                    own, coverage, new RepProductStore(own, TimeProvider.System), TestCutOff.FarAway(), TimeProvider.System)
                .SetLineAsync(new SetLineRequest(location, "rep-a", order, new OrderEntry(product, 10 + i), LocationOrderState.Pending));
        }));

        Assert.Equal(3, (await Task.WhenAll(acceptances)).Sum());
        Assert.All(edits, edit => Assert.Contains(edit.Status, new[] { DraftOrderStatus.Done, DraftOrderStatus.Closed }));
        LocationOrder accepted = await ReadAsync(raced);
        Assert.Equal(LocationOrderState.Accepted, accepted.State);

        // Every edit that was confirmed came before the acceptance, which adds one more.
        Assert.Equal(edits.Count(edit => edit.Status == DraftOrderStatus.Done) + 1, accepted.Revision);
        Assert.Equal(LocationOrderState.Accepted, (await ReadAsync(missed)).State);

        // Taking a line off is a change of its own, and happens once however many servers try.
        LocationOrder without = await ReadAsync(shortened);
        Assert.Equal((LocationOrderState.Accepted, (await shortenedEdits).Count(edit => edit.Status == DraftOrderStatus.Done) + 1),
            (without.State, without.Revision));
        HeadOfficeOrderDetails remaining = (await new HeadOfficeOrderStore(
            db, TestCutOff.FarAway(), new BusinessCalendar(TimeProvider.System)).FindAsync(shortened))!;
        Assert.Equal(product, Assert.Single(remaining.Lines).ProductId);
        Assert.Equal((retired, 4m, NotSuppliedReason.Retired),
            (remaining.NotSupplied.Single().ProductId, remaining.NotSupplied.Single().Quantity, remaining.NotSupplied.Single().Reason));
        var notSupplied = new NotSuppliedStore(
            db, new RepProductStore(db, TimeProvider.System), new BusinessCalendar(TimeProvider.System), TimeProvider.System);
        Assert.Equal("Old plasters", Assert.Single(Assert.Single(await notSupplied.ReadAsync("rep-a")).Lines).Product!.Name);
        Assert.True(await notSupplied.TellAsync(location, "rep-a", shortened));
        Assert.NotNull(Assert.Single(await notSupplied.ReadAsync("rep-a")).ToldAt);
        Assert.True(await notSupplied.UndoAsync(location, "rep-a", shortened));
        Assert.Null(Assert.Single(await notSupplied.ReadAsync("rep-a")).ToldAt);
        var records = new SavedRecordStore(
            db,
            new CoverageStore(db, new GeographyStore(db), new RepStore(db), TimeProvider.System),
            new RepProductStore(db, TimeProvider.System),
            TestCutOff.FarAway());
        SavedOrderRecord saved = (await records.ReadOrderAsync(location, "rep-a", shortened))!;
        Assert.Equal("Old plasters", Assert.Single(saved.NotSupplied!.Lines).Product!.Name);
        Assert.Null(saved.NotSupplied.SettledAt);

        // An application that was stopped at the cut-off catches up when it starts.
        int waiting = await AddPendingAsync(submitted.AddDays(-2));
        await using WebApplicationFactory<SalesApiEntryPoint> factory = CreateFactory("Production");
        using HttpClient client = factory.CreateClient();
        for (int i = 0; i < 100 && (await ReadAsync(waiting)).State == LocationOrderState.Pending; i++)
            await Task.Delay(100);
        Assert.Equal(LocationOrderState.Accepted, (await ReadAsync(waiting)).State);

        var headOffice = new HeadOfficeOrderStore(
            db, TestCutOff.FarAway(), new BusinessCalendar(TimeProvider.System));
        HeadOfficeOrderList list = (await headOffice.ListAsync(LocationOrderState.Accepted, null))!;
        Assert.Equal([raced, waiting, missed, shortened], list.Items.Select(order => order.Id));
        Assert.Equal([waiting, missed, shortened],
            (await headOffice.ListAsync(LocationOrderState.Accepted, raced))!.Items.Select(order => order.Id));
        Assert.Equal("Plasters", Assert.Single((await headOffice.FindAsync(raced))!.Lines).Product!.Name);

        // Copies of one despatch are recorded once, and a different one that races them is refused or comes first.
        int revision = (await headOffice.FindAsync(waiting))!.Revision;
        NewDespatch report = Report();
        RecordDespatchResult[] results = await Task.WhenAll(
            new[] { report, report, Report(), report, Report() }.Select(async despatch =>
            {
                await using OrderingDbContext own = CreateContext();
                return await new DespatchStore(own, new BusinessCalendar(TimeProvider.System), TimeProvider.System)
                    .RecordAsync(waiting, "office", despatch);
            }));
        Assert.Contains(results, result => result.Status == RecordDespatchStatus.Done);
        Assert.All(results, result =>
            Assert.Contains(result.Status, new[] { RecordDespatchStatus.Done, RecordDespatchStatus.OrderChanged }));
        Assert.Single(await db.Despatches.AsNoTracking().ToListAsync());
        HeadOfficeOrderDetails sent = (await headOffice.FindAsync(waiting))!;
        Assert.Equal((DespatchProgress.All, revision + 1, null), (sent.Despatched, sent.Revision, sent.DespatchWindow));
        Assert.Equal([new LineDespatch(new BusinessCalendar(TimeProvider.System).Today, 1)],
            Assert.Single(sent.Lines).Despatches);
        Assert.Equal([DespatchProgress.None, DespatchProgress.All, DespatchProgress.None, DespatchProgress.None],
            (await headOffice.ListAsync(LocationOrderState.Accepted, null))!.Items.Select(order => order.Despatched));

        NewDespatch Report() => new(
            Guid.NewGuid(), revision, new BusinessCalendar(TimeProvider.System).Today, [new DespatchEntry(product, 1)]);

        async Task<int> AddPendingAsync(DateTimeOffset at)
        {
            var order = new LocationOrder
            {
                LocationId = location, RepId = "rep-a", State = LocationOrderState.Pending, CapturedAtUtc = at,
                SubmittedAtUtc = at,
                Lines = [new LocationOrderLine { ProductId = product, Quantity = 1, UnitPrice = 2m }]
            };
            db.LocationOrders.Add(order);
            await db.SaveChangesAsync();
            return order.Id;
        }

        Task<LocationOrder> ReadAsync(int id) => db.LocationOrders.AsNoTracking().SingleAsync(order => order.Id == id);
    }

    [Fact]
    public async Task Should_DownloadADayAndSaveACallOnce_When_ATabletSendsItSeveralTimesAtOnce()
    {
        await using WebApplicationFactory<SalesApiEntryPoint> factory = CreateFactory("Development");
        using HttpClient started = factory.CreateClient();
        var rep = new StaffMember("rep-a", "Colm", null);
        int shop;
        Guid product;
        DateOnly today = new BusinessCalendar(TimeProvider.System).Today;
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            var geography = new GeographyStore(db);
            int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
            int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
            int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
            Assert.Equal(AssignStatus.Assigned, await new CoverageStore(db, geography, new RepStore(db), TimeProvider.System).AssignAsync(
                new PlaceKey(CoverageLevel.County, county), rep, "manager", []));
            var customers = new CustomerStore(db);
            int customer = (await customers.AddAsync("Murphy Group"))!.Id;
            shop = (await customers.AddLocationAsync(customer, "Murphy's Pharmacy", town)).Location!.Id;
            product = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("BALM-1", "Balm", 2m)).Item!.Id;
            var profiles = new LocationProfileStore(db);
            int large = (await profiles.AddAsync("Large pharmacy"))!.Id;
            db.LocationProfileLinks.Add(new LocationProfileLink { LocationId = shop, ProfileId = large });
            db.VisitRequests.Add(new VisitRequest
            {
                Visit = new VisitDue
                {
                    LocationId = shop, IsOneOff = true, StartsOn = today.AddDays(-2), EndsOn = today.AddDays(2),
                    State = VisitDueState.Open
                },
                Key = Guid.NewGuid(), Reason = "Fit the display", ReasonTypeId = null, SuggestedOn = null, Minutes = null,
                CreatedById = "manager", CreatedAtUtc = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        SnapshotContent first = await TakeAsync();
        SnapshotLocation location = Assert.Single(first.Locations);
        int oneOff = Assert.Single(location.OneOffs).OneOff.Id;
        Assert.Contains(first.Products, countable => countable.Id == product);
        var call = new CallSubmission(
            Guid.NewGuid(), CallChannel.InPerson, "New range", [new StockEntry(product, 2.5m, true)], [])
        {
            OneOffVisitId = oneOff, Captured = new OfflineCapture(first.Id, DateTimeOffset.UtcNow)
        };

        SaveCallResult[] results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SaveAsync()));

        Assert.All(results, result => Assert.Equal(new SaveCallResult(SaveCallStatus.Saved, results[0].CallId), result));
        await using OrderingDbContext after = CreateContext();
        Assert.Equal(first.Id, (await after.Calls.SingleAsync()).SnapshotId);
        Assert.Equal(results[0].CallId, (await after.VisitDues.SingleAsync(due => due.Id == oneOff)).CallId);
        SnapshotLocation second = Assert.Single((await TakeAsync()).Locations);
        Assert.Empty(second.OneOffs);
        Assert.Equal(product, Assert.Single(second.Suggested).Id);
        Assert.Equal(results[0].CallId, Assert.Single(second.RecentCalls).Id);

        async Task<SnapshotContent> TakeAsync()
        {
            await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<SnapshotStore>().TakeAsync(rep);
        }

        async Task<SaveCallResult> SaveAsync()
        {
            await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<CallStore>().SaveAsync(shop, rep.Id, call);
        }
    }

    [Fact]
    public async Task Should_SaveEachOrderOnceAndCountWhatIsFree_When_ATabletSendsThemSeveralTimesAtOnce()
    {
        await using WebApplicationFactory<SalesApiEntryPoint> factory = CreateFactory("Development");
        using HttpClient started = factory.CreateClient();
        var rep = new StaffMember("rep-a", "Colm", null);
        int shop;
        Guid balm, old;
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            var geography = new GeographyStore(db);
            int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
            int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
            int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
            var customers = new CustomerStore(db);
            int customer = (await customers.AddAsync("Murphy Group"))!.Id;
            shop = (await customers.AddLocationAsync(customer, "Murphy's Pharmacy", town)).Location!.Id;
            Assert.Equal(AssignStatus.Assigned, await new CoverageStore(db, geography, new RepStore(db), TimeProvider.System).AssignAsync(
                new PlaceKey(CoverageLevel.Location, shop), rep, "manager", [new ExpectedMove(null, 1)]));
            await new RepAllowanceStore(db, new RepStore(db)).SetAsync(rep, new Allowances(0m, 10));
            var catalog = new CatalogStore(db, TimeProvider.System);
            balm = (await catalog.TryAddAsync("BALM-1", "Balm", 2m)).Item!.Id;
            old = (await catalog.TryAddAsync("OLD-1", "Old balm", 2m)).Item!.Id;
            await db.CatalogItems.Where(item => item.Id == old)
                .ExecuteUpdateAsync(item => item.SetProperty(i => i.MarkedAs, ProductAvailability.Discontinuing));
        }

        SnapshotContent snapshot = await UseAsync(services => services.GetRequiredService<SnapshotStore>().TakeAsync(rep));
        CapturedOrder[] orders =
        [
            .. Enumerable.Range(0, 3).Select(_ => new CapturedOrder(
                Guid.NewGuid(),
                new OfflineCapture(snapshot.Id, BusinessCalendar.ToLocal(DateTimeOffset.UtcNow)),
                null,
                [
                    new CapturedLine(balm, 5m, UnitOfMeasure.Each, 2m),
                    new CapturedLine(old, 4m, UnitOfMeasure.Each, 0m, IsFree: true)
                ],
                [],
                [],
                false,
                null))
        ];

        CapturedOrderResult[] results = await Task.WhenAll(orders.Concat(orders).Select(order =>
            UseAsync(services => services.GetRequiredService<CapturedOrderStore>().SaveAsync(shop, rep.Id, order))));

        // Each kept its agreed lines, although together they give more than the allowance.
        Assert.All(results, result => Assert.Equal(CapturedOrderStatus.Saved, result.Status));
        Assert.Equal(results[..3], results[3..]);
        await using OrderingDbContext after = CreateContext();
        Assert.Equal(3, await after.LocationOrders.CountAsync(order =>
            order.State == LocationOrderState.Pending && order.SnapshotId == snapshot.Id));
        Assert.Equal(12m, await after.LocationOrderLines.Where(line => line.IsFree).SumAsync(line => line.Quantity));
        CapturedOrderOutcome outcome = await UseAsync(services =>
            services.GetRequiredService<CapturedOrderStore>().ReadOutcomeAsync(results[0].OrderId!.Value, rep.Id));
        Assert.Equal([CaptureChange.OverFreeAllowance], outcome.Changes);
        SnapshotLocation next = Assert.Single(
            (await UseAsync(services => services.GetRequiredService<SnapshotStore>().TakeAsync(rep))).Locations);
        Assert.Equal(3, next.RecentOrders.Count);
        Assert.Equal(new UsualQuantity(balm, UnitOfMeasure.Each, 5m), Assert.Single(next.Usual));

        async Task<T> UseAsync<T>(Func<IServiceProvider, Task<T>> use)
        {
            await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
            return await use(scope.ServiceProvider);
        }
    }

    [Fact]
    public async Task Should_StartOneOrder_When_ATabletHandsItsMultiBranchOrderOverSeveralTimesAtOnce()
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
        int arklow = (await customers.AddLocationAsync(customer, "Arklow", town)).Location!.Id;
        int bray = (await customers.AddLocationAsync(customer, "Bray", town)).Location!.Id;
        await db.Locations.Where(l => l.Id == arklow || l.Id == bray)
            .ExecuteUpdateAsync(l => l.SetProperty(x => x.MasterLocationId, master));
        var rep = new StaffMember("rep-a", "Colm", null);
        Assert.Equal(AssignStatus.Assigned, await new CoverageStore(
            db, geography, new RepStore(db), TimeProvider.System).AssignAsync(
            new PlaceKey(CoverageLevel.Location, master), rep, "manager", [new ExpectedMove(null, 1)]));
        Guid balm = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("BALM-1", "Balm", 2m)).Item!.Id;
        RepSnapshot snapshot = new()
        {
            Id = Guid.NewGuid(), RepId = rep.Id, TakenAtUtc = DateTimeOffset.UtcNow, LocationIds = [master]
        };
        db.Add(snapshot);
        await db.SaveChangesAsync();
        // Two orders for a branch each, and each of them arrives three times.
        CapturedBranchOrder[] orders =
        [
            .. new[] { arklow, bray }.Select(branch => new CapturedBranchOrder(
                Guid.NewGuid(), new OfflineCapture(snapshot.Id, DateTimeOffset.UtcNow), [branch],
                [new CapturedBranchLine(balm, branch == bray ? 12m : 24m, UnitOfMeasure.Each, [])]))
        ];

        HandoverResult[] results = await Task.WhenAll(
            Enumerable.Repeat(orders, 3).SelectMany(same => same).Select(SendAsync));

        Assert.All(results, result => Assert.Equal(HandoverStatus.Saved, result.Status));
        Assert.Equal(2, results.Select(result => result.Saved!.Id).Distinct().Count());
        await using OrderingDbContext after = CreateContext();
        Assert.Equal(2, await after.BranchOrderHandovers.CountAsync());
        MultiBranchOrder order = await after.MultiBranchOrders.Include(o => o.Branches)
            .Include(o => o.Lines).ThenInclude(line => line.Adjustments).SingleAsync();
        Assert.Equal(2, order.Branches.Count);
        MultiBranchOrderLine line = Assert.Single(order.Lines);
        Assert.Equal((24m, 12m),
            (MultiBranchOrderStore.QuantityFor(line, arklow), MultiBranchOrderStore.QuantityFor(line, bray)));

        async Task<HandoverResult> SendAsync(CapturedBranchOrder order)
        {
            await using OrderingDbContext own = CreateRetryingContext();
            var coverage = new CoverageStore(own, new GeographyStore(own), new RepStore(own), TimeProvider.System);
            return await new BranchOrderHandoverStore(own, coverage, TimeProvider.System).SaveAsync(master, rep.Id, order);
        }
    }
}
