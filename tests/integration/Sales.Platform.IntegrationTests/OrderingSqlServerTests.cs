using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Xml.Linq;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Sales.Api;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Orders;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Prospecting;
using Sales.Api.Features.SelfService;
using Sales.Api.Features.StockAllocation;
using Sales.Api.Features.Tablet;
using Sales.Api.Features.Targets;
using Sales.Api.Features.Visits;
using Testcontainers.MsSql;
using CapturedOrder = Sales.Api.Features.Tablet.CapturedOrder;

namespace Sales.Platform.IntegrationTests;

/// <summary>
///     Starts one SQL Server container for the class. Set <c>TASK_SQLSERVER_CONNECTION_STRING_TEMPLATE</c>,
///     with a <c>{database}</c> placeholder, to use an existing server instead.
/// </summary>
public sealed class OrderingSqlServerFixture : IAsyncLifetime
{
    private MsSqlContainer? _container;
    private string? _template = Environment.GetEnvironmentVariable("TASK_SQLSERVER_CONNECTION_STRING_TEMPLATE");

    public async ValueTask InitializeAsync()
    {
        if (!string.IsNullOrWhiteSpace(_template))
            return;

        _container = await SqlServerContainer.StartAsync();
        _template = new SqlConnectionStringBuilder(_container.GetConnectionString())
        {
            InitialCatalog = "{database}",
            TrustServerCertificate = true
        }.ConnectionString;
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
            await _container.DisposeAsync();
    }

    public string ConnectionStringFor(string database) => _template!.Replace("{database}", database, StringComparison.Ordinal);
}

/// <summary>
///     Covers what SQLite cannot show: the committed migrations, SQL Server's text comparison, concurrent
///     inserts, and data that outlives the application.
/// </summary>
public sealed class OrderingSqlServerTests(OrderingSqlServerFixture sqlServer)
    : IClassFixture<OrderingSqlServerFixture>, IAsyncLifetime
{
    private static readonly DateTimeOffset FixedUtcNow = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    private readonly string _connectionString = sqlServer.ConnectionStringFor($"Ordering_{Guid.NewGuid():N}");

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await using OrderingDbContext db = CreateContext();
        await db.Database.EnsureDeletedAsync();
    }

    [Fact]
    public async Task Should_BatchCaseSensitiveRepsAndRecoverFromAConcurrentInsert()
    {
        await MigrateAsync();
        var recorder = new SqlCommandRecorder();
        await using var db = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString).AddInterceptors(recorder).Options);
        StaffMember[] team =
        [
            new("rep-a", "Aoife", null), new("REP-A", "Brian", null),
            .. Enumerable.Range(1, 18).Select(i => new StaffMember($"rep-{i}", $"Name {i}", null))
        ];
        var store = new RepStore(db);
        await store.SaveRangeAsync(team);
        Assert.Equal(2, recorder.Commands.Count);
        recorder.Commands.Clear();
        await store.SaveRangeAsync(team);
        Assert.StartsWith("SELECT", Assert.Single(recorder.Commands));
        Assert.Equal("Aoife", (await db.Reps.AsNoTracking().SingleAsync(rep => rep.Id == "rep-a")).Name);
        Assert.Equal("Brian", (await db.Reps.AsNoTracking().SingleAsync(rep => rep.Id == "REP-A")).Name);

        bool raced = false;
        var beforeSave = new BeforeSaveInterceptor(async () =>
        {
            if (raced)
                return;
            raced = true;
            await store.SaveAsync(new StaffMember("race", "Before", null));
        });
        await using var second = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString).AddInterceptors(beforeSave).Options);
        await new RepStore(second).SaveRangeAsync([new("race", "After", null), new("another", "Another", null)]);
        Assert.Equal(22, await db.Reps.CountAsync());
        Assert.Equal("After", (await db.Reps.AsNoTracking().SingleAsync(rep => rep.Id == "race")).Name);
    }

    [Fact]
    public async Task Should_SumRoundedBaselinesAcrossDublinMonths()
    {
        await MigrateAsync();
        var sql = new SqlCommandRecorder();
        await using var db = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString).AddInterceptors(sql).Options);
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Arklow", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int shop = (await customers.AddLocationAsync(customer, "Main Shop", town)).Location!.Id;
        await new RepStore(db).SaveAsync(new StaffMember("rep", "Aoife", null));
        Guid product = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("TEST", "Item", 1m)).Item!.Id;
        var october = new DateOnly(2026, 10, 1);
        DateTimeOffset boundary = BusinessCalendar.StartOf(october.AddYears(-1));
        Add(boundary.AddSeconds(-1), 2.005m);
        Add(boundary, 1.005m);
        Add(boundary.AddMinutes(1), 1.005m);
        LocationOrder sep = Add(BusinessCalendar.StartOf(october.AddMonths(-1)), 10);
        LocationOrder oct = Add(BusinessCalendar.StartOf(october), 10);
        await db.SaveChangesAsync();

        var store = new LargeBaselineStore(db);
        sql.Commands.Clear();
        var results = await store.ReadAsync([sep.Id, oct.Id]);
        Assert.Equal(2.01m, results[sep.Id].Expected);
        Assert.Equal(2.02m, results[oct.Id].Expected);
        Assert.Contains("SUM(ROUND(", Assert.Single(sql.Commands, command => command.Contains("GROUP BY")));
        Assert.Equal(results[oct.Id], (await store.ReadAsync([oct.Id]))[oct.Id]);

        LocationOrder Add(DateTimeOffset at, decimal quantity)
        {
            var order = new LocationOrder
            {
                LocationId = shop, RepId = "rep", State = LocationOrderState.Accepted,
                CapturedAtUtc = at, SubmittedAtUtc = at, AcceptedAtUtc = at, Revision = 1,
                Lines = [new LocationOrderLine { ProductId = product, Quantity = quantity, UnitPrice = 1m }]
            };
            db.LocationOrders.Add(order);
            return order;
        }
    }

    [Fact]
    public async Task Should_AddUpTheTeamInSql_When_ReadingPerformance()
    {
        await MigrateAsync();
        var sql = new SqlCommandRecorder();
        await using var db = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString).AddInterceptors(sql).Options);
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Arklow", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int shop = (await customers.AddLocationAsync(customer, "Main Shop", town)).Location!.Id;
        int large = (await customers.AddLocationAsync(customer, "Large Shop", town)).Location!.Id;
        await new RepStore(db).SaveRangeAsync([new("rep-a", "Aoife", null), new("REP-A", "Brian", null)]);
        Guid product = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("TEST", "Item", 1m)).Item!.Id;
        var profile = new LocationProfile { Name = "Large", NormalizedName = "LARGE" };
        db.Add(profile);
        await db.SaveChangesAsync();
        db.LocationProfileLinks.Add(new LocationProfileLink { LocationId = large, ProfileId = profile.Id });
        db.SpecialistAssignments.Add(new SpecialistAssignment
        {
            RepId = "rep-a", AssignedById = "manager", AssignedAtUtc = FixedUtcNow.AddDays(-1),
            Groups =
            [
                new SpecialistScopeGroup
                {
                    CountyId = county, Profiles = [new SpecialistScopeProfile { ProfileId = profile.Id }]
                }
            ]
        });
        LocationOrder first = Add(shop, 1.005m, 1m), second = Add(large, 2.675m, 1m), third = Add(large, 0.004m, 1m);
        await db.SaveChangesAsync();
        var calendar = new BusinessCalendar(new FakeTimeProvider(FixedUtcNow));
        RepTargetRow[] reps =
        [
            new("rep-a", "Aoife", null, null, null, null, null), new("REP-A", "Brian", null, null, null, null, null)
        ];
        var period = TargetPeriodInfo.From(new TargetPeriod(TargetPeriodKind.Quarter, 2026, 4), calendar.Today);
        sql.Commands.Clear();

        TeamPerformance team = await new TeamPerformanceStore(db, calendar)
            .ReadAsync(new RepTargetSheet(period, [], true, reps, false, 0, 0), captured: true);

        // The ids differ only by case. The free line of each order counts towards neither total.
        Assert.Equal(new TeamActual("REP-A", 3.69m, 3.684m), Assert.Single(team.Actuals));
        Assert.Equal(
            [(third.Id, 0m, 0.004m, "Specialist"), (second.Id, 2.68m, 2.675m, "Specialist"), (first.Id, 1.01m, 1.005m, "Other")],
            team.Captures.Select(order => (order.Id, order.Value, order.Units, order.Role)));
        Assert.Contains("SUM(ROUND(", Assert.Single(sql.Commands, command => command.Contains("GROUP BY")));
        Assert.DoesNotContain("SpecialistScopeGroups", Assert.Single(sql.Commands, command => command.Contains("ORDER BY") &&
            command.Contains("[CapturedAtUtc] DESC")));

        LocationOrder Add(int location, decimal quantity, decimal price)
        {
            var order = new LocationOrder
            {
                LocationId = location, RepId = "rep-a", AttributedRepId = "REP-A", State = LocationOrderState.Accepted,
                CapturedAtUtc = FixedUtcNow, SubmittedAtUtc = FixedUtcNow, AcceptedAtUtc = FixedUtcNow, Revision = 1,
                Lines =
                [
                    new LocationOrderLine { ProductId = product, Quantity = quantity, UnitPrice = price },
                    new LocationOrderLine { ProductId = product, Quantity = 4m, UnitPrice = 0m, IsFree = true }
                ]
            };
            db.LocationOrders.Add(order);
            return order;
        }
    }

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
    public async Task Should_KeepCustomerRulesAndListEveryLocationOnce_When_NamesHavePunctuation()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int rathdrum = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        int percent = (await geography.AddAsync("100% Town", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;

        // Punctuation sorts differently under SQL Server's default collation.
        string[] names = [.. Enumerable.Range(0, CursorPagination.DefaultPageLimit + 1)
            .Select(i => $"Murphy{(i % 3) switch { 0 => "'", 1 => "-", _ => "" }}s {i:D2}")];
        foreach (string name in names)
            Assert.Equal(AddLocationStatus.Added, (await customers.AddLocationAsync(customer, name, rathdrum)).Status);

        CustomerDetails first = (await customers.FindAsync(customer, null))!;
        CustomerDetails second = (await customers.FindAsync(customer, first.Next))!;

        Assert.Equal(
            names.OrderBy(name => name.ToUpperInvariant(), StringComparer.Ordinal),
            first.Locations.Concat(second.Locations).Select(location => location.Name));
        Assert.Null(second.Next);
        Assert.Null(await customers.AddAsync("MURPHY GROUP"));
        Assert.Equal(
            AddLocationStatus.DuplicateName,
            (await customers.AddLocationAsync(customer, names[0].ToUpperInvariant(), rathdrum)).Status);
        Assert.Equal(percent, Assert.Single((await geography.FindTownsAsync("100%")).Items).Id);
        Assert.Empty((await geography.FindTownsAsync("%")).Items);
    }

    [Fact]
    public async Task Should_ReplaceMainContactOnce_When_RequestsRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int location = (await customers.AddLocationAsync(customer, "Murphy's Pharmacy", town)).Location!.Id;
        var contacts = new ContactStore(db);
        int main = (await contacts.AddAsync(customer, location, "Mary Walsh")).Contact!.Id;
        Assert.Equal(AddContactStatus.DuplicateName, (await contacts.AddAsync(customer, location, "MARY WALSH")).Status);
        const int rivalCount = 8;
        List<int> rivals = [];
        for (int i = 0; i < rivalCount; i++)
            rivals.Add((await contacts.AddAsync(customer, location, $"Rival {i}")).Contact!.Id);

        ReplaceMainContactResult[] results = await Task.WhenAll(rivals.Select(async rival =>
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new ContactStore(own).ReplaceMainAsync(customer, location, rival, main);
        }));

        ReplaceMainContactResult winner = Assert.Single(
            results, result => result.Status == ReplaceMainContactStatus.Replaced);
        Assert.Equal(
            rivalCount - 1, results.Count(result => result.Status == ReplaceMainContactStatus.MainContactChanged));
        LocationDetails saved = (await contacts.FindLocationAsync(customer, location))!;
        Assert.Equal(winner.Contact!.Id, saved.MainContactId);
        Assert.Equal(rivalCount + 1, saved.Contacts.Count);
    }

    [Fact]
    public async Task Should_ReportEveryInactiveMainContact_When_MarkingInactiveRacesWithMakingMain()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        var contacts = new ContactStore(db);

        for (int round = 0; round < 10; round++)
        {
            int shop = (await customers.AddLocationAsync(customer, $"Shop {round}", town)).Location!.Id;
            int empty = (await customers.AddLocationAsync(customer, $"Empty {round}", town)).Location!.Id;
            int main = (await contacts.AddAsync(customer, shop, $"Main {round}")).Contact!.Id;
            int next = (await contacts.AddAsync(customer, shop, $"Next {round}")).Contact!.Id;

            SetContactActiveResult marked = default;
            await Task.WhenAll(
                RunAsync(async store => marked = await store.SetActiveAsync(customer, shop, next, false)),
                round % 2 == 0
                    ? RunAsync(store => store.ReplaceMainAsync(customer, shop, next, main))
                    : RunAsync(store => store.LinkAsync(customer, empty, next)));

            // Either they became the main contact first, and Head Office is told, or they never did.
            Assert.Equal(
                await db.Locations.Where(l => l.MainContactId == next).Select(l => l.Id).ToListAsync(),
                marked.Change!.NeedReplacement.Select(place => place.Id));
        }

        // The application retries this way when the database picks one of two requests to give up.
        async Task RunAsync(Func<ContactStore, Task> change)
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            await change(new ContactStore(own));
        }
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
    public async Task Should_KeepHistoryInStepWithThePrice_When_ChangesRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        Guid product = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        const int rivalCount = 8;

        ChangeBasePriceResult[] results = await Task.WhenAll(Enumerable.Range(1, rivalCount).Select(async rival =>
        {
            await using OrderingDbContext own = CreateContext();
            return await new ProductStore(own, TimeProvider.System)
                .ChangeBasePriceAsync(product, 12m + rival, replacesPrice: 12m);
        }));

        ChangeBasePriceResult winner = Assert.Single(results, result => result.Status == ChangeBasePriceStatus.Changed);
        Assert.Equal(
            rivalCount - 1, results.Count(result => result.Status == ChangeBasePriceStatus.CurrentPriceChanged));
        ProductRecord saved = (await new ProductStore(db, TimeProvider.System).FindAsync(product))!;
        Assert.Equal(winner.Item, saved.Item);
        Assert.Equal([winner.Item!.UnitPrice, 12m], saved.Prices.Select(entry => entry.Price));
    }

    [Fact]
    public async Task Should_KeepTheFirstPrice_When_AnotherIsSavedAtTheSameInstant()
    {
        await MigrateAsync();
        await using OrderingDbContext other = CreateContext();
        Guid product = (await new CatalogStore(other, TimeProvider.System).TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow.AddMinutes(1));
        await using var db = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString)
            .AddInterceptors(new BeforeSaveInterceptor(
                () => new ProductStore(other, clock).ChangeBasePriceAsync(product, 13m, replacesPrice: 12m)))
            .Options);

        ChangeBasePriceResult late = await new ProductStore(db, clock).ChangeBasePriceAsync(product, 14m, replacesPrice: 12m);

        Assert.Equal(ChangeBasePriceStatus.CurrentPriceChanged, late.Status);
        ProductRecord saved = (await new ProductStore(other, clock).FindAsync(product))!;
        Assert.Equal([13m, 12m], saved.Prices.Select(entry => entry.Price));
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
    public async Task Should_KeepOnePricePerDayAndCatchUp_When_PricesAreScheduled()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        Guid product = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30));

        SchedulePriceStatus[] rivals = await Task.WhenAll(Enumerable.Range(1, 6).Select(async rival =>
        {
            await using OrderingDbContext own = CreateContext();
            return await new ProductStore(own, TimeProvider.System).SchedulePriceAsync(product, 12m + rival, day);
        }));

        Assert.Single(rivals, SchedulePriceStatus.Scheduled);
        Assert.Equal(5, rivals.Count(status => status == SchedulePriceStatus.DuplicateDate));
        decimal scheduled = Assert.Single(
            (await new ProductStore(db, TimeProvider.System).FindAsync(product))!.ScheduledPrices).Price;

        // Several servers start the same price at once.
        var due = new FakeTimeProvider(DateTimeOffset.UtcNow.AddDays(31));
        await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using OrderingDbContext own = CreateContext();
            await new ProductStore(own, due).StartDuePricesAsync();
        }));
        ProductRecord started = (await new ProductStore(db, TimeProvider.System).FindAsync(product))!;
        Assert.Equal((scheduled, 0), (started.Item.UnitPrice, started.ScheduledPrices.Count));
        Assert.Equal([scheduled, 12m], started.Prices.Select(entry => entry.Price));

        // An application that was stopped when the day began catches up when it starts.
        Guid late = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("SUN-300", "SPF50", 15m)).Item!.Id;
        var lastWeek = new FakeTimeProvider(DateTimeOffset.UtcNow.AddDays(-7));
        await new ProductStore(db, lastWeek).SchedulePriceAsync(
            late, 16m, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-3)));
        await using WebApplicationFactory<SalesApiEntryPoint> factory = CreateFactory("Production");
        using HttpClient client = factory.CreateClient();
        for (int i = 0; i < 100 && await ReadPriceAsync() != 16m; i++)
            await Task.Delay(100);
        Assert.Equal(16m, await ReadPriceAsync());

        async Task<decimal> ReadPriceAsync() =>
            (await new ProductStore(db, TimeProvider.System).FindAsync(late))!.Item.UnitPrice;
    }

    [Fact]
    public async Task Should_StartEachHistoryWithTheCurrentPrice_When_ProductsPredateIt()
    {
        await using OrderingDbContext db = CreateContext();
        await db.Database.MigrateAsync("AddCategories");
        var product = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO CatalogItems (Id, Sku, Name, UnitPrice) VALUES ({product}, 'OLD-1', 'Existing', 12.00)");

        await db.Database.MigrateAsync();

        var products = new ProductStore(db, new FakeTimeProvider(FixedUtcNow));
        Assert.Equal([new BasePriceEntry(12m, UnitOfMeasure.Each, null)], (await products.FindAsync(product))!.Prices);
        await products.ChangeBasePriceAsync(product, 12.50m, replacesPrice: 12m);
        Assert.Equal(
            [new BasePriceEntry(12.50m, UnitOfMeasure.Each, FixedUtcNow), new BasePriceEntry(12m, UnitOfMeasure.Each, null)],
            (await products.FindAsync(product))!.Prices);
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
    public async Task Should_AffectNoLocationUnseen_When_ProfileDefaultsRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var profiles = new LocationProfileStore(db);
        int large = (await profiles.AddAsync("Large pharmacy"))!.Id, rural = (await profiles.AddAsync("Rural"))!.Id;
        Guid product = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        for (int i = 0; i < 2; i++)
        {
            int location = (await customers.AddLocationAsync(customer, $"Shop {i}", town)).Location!.Id;
            db.LocationProfileLinks.Add(new LocationProfileLink { LocationId = location, ProfileId = large });
            if (i == 0)
                db.LocationProfileLinks.Add(new LocationProfileLink { LocationId = location, ProfileId = rural });
        }

        await db.SaveChangesAsync();
        var one = new LocationProfileImpact(1, 1);
        var both = new LocationProfileImpact(2, 2);

        // Once Rural is saved, Large pharmacy no longer affects the Location that has both, so it is refused.
        ChangeLocationProfileStatus[] visits = await Task.WhenAll(
            RaceAsync(store => store.SetVisitsAsync(rural, 2, 45, one)),
            RaceAsync(store => store.SetVisitsAsync(large, 4, 30, both)));
        Assert.Contains(ChangeLocationProfileStatus.Saved, visits);
        ChangeLocationProfileStatus[] thresholds = await Task.WhenAll(
            RaceAsync(store => store.SetThresholdAsync(rural, product, 6m, UnitOfMeasure.Each, one)),
            RaceAsync(store => store.SetThresholdAsync(large, product, 3m, UnitOfMeasure.Each, both)));
        Assert.Contains(ChangeLocationProfileStatus.Saved, thresholds);

        // Rural affects its one Location whichever comes first.
        LocationProfileDetails saved = (await profiles.FindAsync(large, null))!;
        Assert.Equal(visits[1] == ChangeLocationProfileStatus.Saved ? 4 : null, saved.Profile.VisitEveryWeeks);
        Assert.Equal(thresholds[1] == ChangeLocationProfileStatus.Saved ? 1 : 0, saved.Thresholds.Count);
        Assert.All([visits[0], thresholds[0]], status => Assert.Equal(ChangeLocationProfileStatus.Saved, status));

        async Task<ChangeLocationProfileStatus> RaceAsync(
            Func<LocationProfileStore, Task<ChangeLocationProfileStatus>> change)
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await change(new LocationProfileStore(own));
        }
    }

    [Fact]
    public async Task Should_KeepOneWholePlan_When_ManagersSetVisitsAtTheSameMoment()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int shop = (await customers.AddLocationAsync(customer, "Murphy's", town)).Location!.Id;
        int large = (await new LocationProfileStore(db).AddAsync("Large pharmacy"))!.Id;
        db.LocationProfileLinks.Add(new LocationProfileLink { LocationId = shop, ProfileId = large });
        await db.SaveChangesAsync();
        DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);

        VisitPlan[] rivals = [.. Enumerable.Range(1, 5).Select(i => new VisitPlan(i, i * 10, today.AddDays(i)))];
        SetVisitPlanResult[] results = await Task.WhenAll(rivals.Select(async rival =>
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new VisitPlanStore(
                    own, new LocationSetupStore(own), new VisitDueStore(own, TimeProvider.System), TimeProvider.System)
                .SetAsync(shop, rival, VisitPlan.None, "manager");
        }));

        // Whoever saves first wins, and the others are told that something else is set now.
        int winner = Array.FindIndex(results, result => result.Status == SetVisitPlanStatus.Saved);
        Assert.All(
            results.Where((_, i) => i != winner),
            result => Assert.Equal(SetVisitPlanStatus.PlanChanged, result.Status));
        LocationVisits visits = await new LocationSetupStore(db).ReadVisitsAsync(shop);
        Assert.Equal(rivals[winner], visits.Own);
        Assert.Equal(new LocationProfileImpact(1, 0), await new LocationProfileStore(db).PreviewVisitsAsync(large, 6, 60));
    }

    [Fact]
    public async Task Should_GenerateEachVisitOnceAndMissNoVisit_When_ServersAndRepsWorkAtTheSameMoment()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        Assert.Equal(AssignStatus.Assigned, await CoverageOn(db).AssignAsync(
            new PlaceKey(CoverageLevel.County, county), new StaffMember("rep-a", "Colm", null), "manager",
            []));
        var profiles = new LocationProfileStore(db);
        int large = (await profiles.AddAsync("Large pharmacy"))!.Id;
        await profiles.SetVisitsAsync(large, 4, 30, new LocationProfileImpact(0, 0));
        List<int> shops = [];
        for (int i = 0; i < 6; i++)
        {
            shops.Add((await customers.AddLocationAsync(customer, $"Murphy's {i}", town)).Location!.Id);
            db.LocationProfileLinks.Add(new LocationProfileLink { LocationId = shops[i], ProfileId = large });
        }

        await db.SaveChangesAsync();

        Task<int>[] servers = [.. Enumerable.Range(0, 3).Select(_ => GenerateAsync())];
        Task[] visits = [.. shops.Take(4).Select(VisitAsync)];
        Task closing = CloseAsync(shops[4]);
        await Task.WhenAll([.. servers, .. visits, closing]);
        await GenerateAsync();

        VisitDue[] dues = await db.VisitDues.AsNoTracking().OrderBy(due => due.StartsOn).ToArrayAsync();
        DateOnly today = new BusinessCalendar(TimeProvider.System).Today;
        foreach (int shop in shops.Take(4))
        {
            VisitDue[] own = [.. dues.Where(due => due.LocationId == shop)];
            Assert.True(own[0].StartsOn <= today && own[0].EndsOn >= today);
            Assert.Equal(VisitDueState.Done, own[0].State);
            Assert.NotNull(own[0].CallId);
            Assert.All(own[1..], due => Assert.Equal((VisitDueState.Open, null), (due.State, due.CallId)));
            Assert.Equal(own[1..].Select(due => due.StartsOn), own[..^1].Select(due => due.EndsOn.AddDays(1)));
        }

        Assert.DoesNotContain(dues, due => due.LocationId == shops[4] && due.State == VisitDueState.Open);
        Assert.All(dues.Where(due => due.LocationId == shops[5]), due => Assert.Equal(VisitDueState.Open, due.State));
        Assert.Equal(0, await GenerateAsync());

        // The rep's planner has the visit that is still waiting, and the one that was scheduled and made.
        await db.VisitDues.Where(due => due.LocationId == shops[0] && due.State == VisitDueState.Done)
            .ExecuteUpdateAsync(due => due.SetProperty(d => d.ScheduledOn, today));
        db.LocationPositions.Add(new LocationPosition
        {
            LocationId = shops[5], Latitude = 52.9, Longitude = -6.2, RepId = "rep-a", CapturedAtUtc = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        var setups = new LocationSetupStore(db);
        var planner = new PlannerStore(
            db, setups, new RepWorkingDayStore(db, new RepStore(db)), new BusinessCalendar(TimeProvider.System));
        IReadOnlyList<PlannedLocation> planned = (await planner.ReadAsync("rep-a", today)).Locations;
        Assert.Equal(today, planned.Single(p => p.Location.Id == shops[0]).Visits.Single(v => v.ScheduledOn != null).ScheduledOn);
        Assert.Equal(new GeoPosition(52.9, -6.2), planned.Single(p => p.Location.Id == shops[5]).Position);

        foreach (PlannedLocation location in planned)
            Assert.Equal((await setups.ReadVisitsAsync(location.Location.Id)).Minutes, location.Minutes);

        // The rep schedules a visit on two devices while they also make it on a third.
        Task<ScheduleVisitResult>[] scheduling = [ScheduleAsync(today), ScheduleAsync(today.AddDays(1))];
        await Task.WhenAll([.. scheduling, VisitAsync(shops[5])]);
        db.ChangeTracker.Clear();
        VisitDue made = await db.VisitDues.SingleAsync(due => due.LocationId == shops[5] && due.StartsOn <= today);
        Assert.Equal(VisitDueState.Done, made.State);
        ScheduleVisitStatus[] outcomes = [.. scheduling.Select(task => task.Result.Status)];

        // Whoever comes after the visit finds only later ones, which are not due yet.
        Assert.All(outcomes, status => Assert.True(
            status is ScheduleVisitStatus.Saved or ScheduleVisitStatus.VisitChanged or ScheduleVisitStatus.NotAllowed));
        Assert.Equal(outcomes.Contains(ScheduleVisitStatus.Saved), made.ScheduledOn is not null);

        async Task<ScheduleVisitResult> ScheduleAsync(DateOnly day)
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await new VisitScheduleStore(own, CoverageOn(own), TimeProvider.System)
                .SetDayAsync(shops[5], "rep-a", null, day, isLateConfirmed: true);
        }

        async Task<int> GenerateAsync()
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await new VisitDueStore(own, TimeProvider.System).GenerateAsync();
        }

        async Task VisitAsync(int shop)
        {
            await using OrderingDbContext own = CreateRetryingContext();
            SaveCallResult result = await new CallStore(
                    own, CoverageOn(own), new RepProductStore(own, TimeProvider.System), TimeProvider.System)
                .SaveAsync(shop, "rep-a", new CallSubmission(Guid.NewGuid(), CallChannel.InPerson, "New range", [], []));
            Assert.Equal(SaveCallStatus.Saved, result.Status);
        }

        async Task CloseAsync(int shop)
        {
            await using OrderingDbContext own = CreateRetryingContext();
            await new PermanentClosureStore(own, TimeProvider.System).SetAsync(customer, shop, true, "office");
        }

        static CoverageStore CoverageOn(OrderingDbContext context) =>
            new(context, new GeographyStore(context), new RepStore(context), TimeProvider.System);
    }

    [Fact]
    public async Task Should_IncludeOnlyMatchingOutsideStopsAndScopedDecisions_When_ReadingTeamVisits()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        var reps = new RepStore(db);
        var coverage = new CoverageStore(db, geography, reps, TimeProvider.System);
        var areas = new ManagedAreaStore(db);
        var days = new RepWorkingDayStore(db, reps);
        var decisions = new AbsenceVisitStore(db, reps, TimeProvider.System);
        var absences = new PlannedAbsenceStore(db, reps, days, decisions, TimeProvider.System);
        var calendar = new BusinessCalendar(TimeProvider.System);
        var team = new TeamVisitStore(db, coverage, areas, new LocationSetupStore(db), days, absences, calendar);
        var rep = new StaffMember("rep-a", "Aoife", null);
        (int region, int local) = await AddShopAsync("Leinster", "Wicklow", "Rathdrum");
        (_, int outside) = await AddShopAsync("Munster", "Cork", "Cobh");
        Assert.True(await areas.SetAsync("manager", [new PlaceKey(CoverageLevel.Region, region)]));
        DateOnly today = calendar.Today, day = today.AddDays(1), off = today.AddDays(4);
        foreach (int shop in new[] { local, outside })
        {
            db.VisitDues.Add(new VisitDue
            {
                LocationId = shop, StartsOn = today, EndsOn = day, ScheduledOn = day,
                State = VisitDueState.Open, Minutes = 240
            });
            db.VisitDues.Add(new VisitDue
            {
                LocationId = shop, StartsOn = today.AddDays(2), EndsOn = off, State = VisitDueState.Open
            });
        }
        await db.SaveChangesAsync();
        await absences.RecordAsync(rep, new AbsentDays(off, off, null), null, "manager");

        TeamVisitDetails details = (await team.ReadAsync("manager", rep.Id, null, everywhere: false))!;
        Assert.Equal(local, Assert.Single(details.ToDecide).Visit.LocationId);
        Assert.Equal(local, Assert.Single(details.DueSoon).LocationId);
        Assert.Equal(new OverDay("Aoife", day, 510, 480, 0), Assert.Single(details.OverDays));

        async Task<(int Region, int Shop)> AddShopAsync(string name, string county, string town)
        {
            int id = (await geography.AddAsync(name, null, null)).Place!.Id;
            int countyId = (await geography.AddAsync(county, id, null)).Place!.Id;
            int townId = (await geography.AddAsync(town, id, countyId)).Place!.Id;
            Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
                new PlaceKey(CoverageLevel.Region, id), rep, "manager", []));
            return (id, (await customers.AddLocationAsync(customer, town, townId)).Location!.Id);
        }
    }

    [Fact]
    public async Task Should_KeepVisitsOffTheDaysOff_When_TwoManagersAndTheRepSaveAtTheSameTime()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        var rep = new StaffMember("rep-a", "Colm", null);
        Assert.Equal(AssignStatus.Assigned, await CoverageOn(db).AssignAsync(
            new PlaceKey(CoverageLevel.County, county), rep, "manager", []));
        DateOnly today = new BusinessCalendar(TimeProvider.System).Today, day = today.AddDays(3);
        List<int> shops = [];
        for (int i = 0; i < 6; i++)
        {
            shops.Add((await customers.AddLocationAsync(customer, $"Murphy's {i}", town)).Location!.Id);
            db.VisitDues.Add(new VisitDue
            {
                LocationId = shops[i], StartsOn = today, EndsOn = today.AddDays(20), State = VisitDueState.Open,
                ScheduledOn = i < 2 ? day : null
            });
        }

        await db.SaveChangesAsync();

        Task<RecordAbsenceResult>[] recording = [RecordAsync(3, 5), RecordAsync(2, 4)];
        Task<ScheduleVisitResult>[] scheduling = [.. shops.Skip(2).Select(shop => ScheduleAsync(shop, "rep-a"))];
        RecordAbsenceResult[] recorded = await Task.WhenAll(recording);
        ScheduleVisitResult[] scheduled = await Task.WhenAll(scheduling);

        Assert.Equal(
            [RecordAbsenceStatus.Recorded, RecordAbsenceStatus.Overlaps], recorded.Select(result => result.Status).Order());
        PlannedAbsence saved = Assert.Single(await db.PlannedAbsences.AsNoTracking().ToListAsync());
        Assert.Equal(recorded.Single(result => result.Days is not null).Days,
            new AbsentDays(saved.StartsOn, saved.EndsOn, saved.MinutesOff));
        Assert.All(scheduled, result => Assert.True(
            result.Status is ScheduleVisitStatus.Saved or ScheduleVisitStatus.NotAllowed));
        Assert.All(await db.VisitDues.AsNoTracking().ToListAsync(), due => Assert.Null(due.ScheduledOn));

        // Two managers decide about the visits that were on the day, at the same time.
        var visits = new AbsenceVisitStore(db, new RepStore(db), TimeProvider.System);
        AbsenceDecisions affected = (await visits.FindAsync(saved.Id))!;
        int[] ids = [.. affected.Visits.Select(visit => visit.Id)];
        Assert.True(ids.Length >= 2);
        DecideVisitsResult[] results = await Task.WhenAll(
            DecideAsync(new VisitDecision(AbsenceDecision.Extend)),
            DecideAsync(new VisitDecision(AbsenceDecision.Cover, CoveringRep: new StaffMember("rep-b", "Aoife", null))));
        Assert.All(results, result => Assert.Equal((DecideVisitsStatus.Decided, ids.Length), (result.Status, result.Count)));
        await AssertDecidedAsync();

        // Absences that become one keep one decision for each visit.
        await RecordAsync(8, 9);
        Assert.Equal(RecordAbsenceStatus.Recorded,
            (await RecordAsync(1, 9, new AbsentDays(today.AddDays(1), today.AddDays(9), null))).Status);
        Assert.Single(await db.PlannedAbsences.AsNoTracking().ToListAsync());
        await AssertDecidedAsync();

        // A covering rep can do their work while another manager takes the cover back.
        var cover = new VisitDecision(AbsenceDecision.Cover, CoveringRep: new StaffMember("rep-b", "Aoife", null));
        affected = (await visits.FindAsync((await db.PlannedAbsences.AsNoTracking().SingleAsync()).Id))!;
        Assert.Equal(ids.Length, (await DecideAsync(cover)).Count);
        var calendar = new BusinessCalendar(TimeProvider.System);
        Assert.Equal(ids.Length, (await new RepHomeStore(db, calendar).ReadCoveringAsync("rep-b")).Count);
        Assert.Equal(ids.Length, await CoverageOn(db).AssignedTo("rep-b").CountAsync());

        // Aoife owns nothing in the area of another manager, so she is not one of their reps.
        var areas = new ManagedAreaStore(db);
        var teamCovers = new TeamCoverStore(db, areas, calendar);
        Assert.True((await teamCovers.ReadAsync("other-manager")).NeedsArea);
        Assert.True(await areas.SetAsync("other-manager",
            [.. (await areas.ReadChoicesAsync("other-manager")).Areas.Select(area => new PlaceKey(area.Level, area.Id))]));
        TeamCovers told = await teamCovers.ReadAsync("other-manager");
        Assert.False(told.NeedsArea);
        Assert.Empty(told.Covers);

        // The overview translates to SQL, and has the visits at the rep who covers them.
        var teamReps = new RepStore(db);
        var teamDays = new RepWorkingDayStore(db, teamReps);
        var team = new TeamVisitStore(
            db, CoverageOn(db), areas, new LocationSetupStore(db), teamDays,
            new PlannedAbsenceStore(db, teamReps, teamDays, visits, TimeProvider.System), calendar);
        await db.VisitDues.ExecuteUpdateAsync(due => due.SetProperty(d => d.EndsOn, today.AddDays(10)));
        TeamVisitOverview overview = await team.SummarizeAsync("other-manager", byRegion: false, everywhere: false);
        Assert.Equal(0, overview.Unassigned);
        Assert.Equal(ids.Length, overview.Rows.Single(row => row.RepId == "rep-b").DueSoon);
        Assert.Equal(shops.Count, Assert.Single(
            (await team.SummarizeAsync("other-manager", byRegion: true, everywhere: false)).Rows).DueSoon);
        await db.VisitDues.ExecuteUpdateAsync(due => due.SetProperty(d => d.EndsOn, today.AddDays(20)));
        var planner = new PlannerStore(
            db, new LocationSetupStore(db), new RepWorkingDayStore(db, new RepStore(db)), calendar);
        RepPlanner covering = await planner.ReadAsync("rep-b", null);
        Assert.Equal(ids.Length, covering.Locations.Count);
        Assert.All(covering.Locations, location => Assert.Equal("Colm", location.Cover?.ForRepName));
        Assert.Equal(ids.Length, (await planner.ReadAsync("rep-a", null)).HandedOver.Count);
        Task<DecideVisitsResult> takingBack = DecideAsync(new VisitDecision(AbsenceDecision.Keep));
        Task<ScheduleVisitResult>[] planning = [.. covering.Locations.Select(l => ScheduleAsync(l.Location.Id, "rep-b"))];
        Assert.Equal(ids.Length, (await takingBack).Count);
        Assert.All(await Task.WhenAll(planning), result => Assert.True(
            result.Status is ScheduleVisitStatus.Saved or ScheduleVisitStatus.NotFound));
        Assert.All(await db.VisitDues.AsNoTracking().ToListAsync(), due => Assert.Null(due.ScheduledOn));
        Assert.Empty(await CoverageOn(db).AssignedTo("rep-b").ToListAsync());

        // Once the visits have ended, the rep decides about them in two windows while they visit one of the shops.
        await db.VisitDues.ExecuteUpdateAsync(
            due => due.SetProperty(d => d.StartsOn, today.AddDays(-20)).SetProperty(d => d.EndsOn, today.AddDays(-8)));
        CycleEndDigest digest = await new CycleEndStore(db, TimeProvider.System).ReadAsync("rep-a");
        Assert.Equal(shops, digest.Waiting.Select(visit => visit.Location.Id).Order());
        await Task.WhenAll(
            SettleAsync(CycleEndDecision.KeepOverdue), SettleAsync(CycleEndDecision.Missed), VisitAsync(shops[0]));
        VisitDue[] settled = await db.VisitDues.AsNoTracking().ToArrayAsync();
        Assert.Single(settled.Where(due => due.LocationId != shops[0]).Select(due => due.State).Distinct());
        Assert.True(settled.Single(due => due.LocationId == shops[0]).State is VisitDueState.Done or VisitDueState.Missed);
        digest = await new CycleEndStore(db, TimeProvider.System).ReadAsync("rep-a");
        Assert.Empty(digest.Waiting);
        Assert.InRange(digest.Decided.Count, shops.Count - 1, shops.Count);

        async Task SettleAsync(CycleEndDecision decision)
        {
            await using OrderingDbContext own = CreateRetryingContext();
            await new CycleEndStore(own, TimeProvider.System).SettleAsync(
                "rep-a", [.. digest.Waiting.Select(visit => new VisitSettlement(visit.Id, decision))], onlyWaiting: true);
        }

        async Task VisitAsync(int shop)
        {
            await using OrderingDbContext own = CreateRetryingContext();
            SaveCallResult call = await new CallStore(
                own, CoverageOn(own), new RepProductStore(own, TimeProvider.System), TimeProvider.System).SaveAsync(
                shop, "rep-a", new CallSubmission(Guid.NewGuid(), CallChannel.InPerson, "New range", [], []));
            Assert.Equal(SaveCallStatus.Saved, call.Status);
        }

        async Task AssertDecidedAsync()
        {
            AbsenceVisit[] decided = await db.AbsenceVisits.AsNoTracking().ToArrayAsync();
            Assert.Equal(ids.Order(), decided.Select(visit => visit.VisitDueId).Order());
            Assert.Single(decided.Select(visit => visit.Decision).Distinct());
            foreach (VisitDue due in await db.VisitDues.AsNoTracking().Where(due => ids.Contains(due.Id)).ToListAsync())
                Assert.Equal(
                    decided.Single(visit => visit.VisitDueId == due.Id).ExtendedTo ?? today.AddDays(20), due.EndsOn);
        }

        async Task<DecideVisitsResult> DecideAsync(VisitDecision decision)
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await new AbsenceVisitStore(own, new RepStore(own), TimeProvider.System)
                .DecideAsync(affected.Id, affected.Days, ids, decision, onlyUndecided: false, "manager");
        }

        async Task<RecordAbsenceResult> RecordAsync(int first, int last, AbsentDays? extended = null)
        {
            await using OrderingDbContext own = CreateRetryingContext();
            var reps = new RepStore(own);
            return await new PlannedAbsenceStore(
                    own,
                    reps,
                    new RepWorkingDayStore(own, reps),
                    new AbsenceVisitStore(own, reps, TimeProvider.System),
                    TimeProvider.System)
                .RecordAsync(rep, new AbsentDays(today.AddDays(first), today.AddDays(last), null), extended, "manager");
        }

        async Task<ScheduleVisitResult> ScheduleAsync(int shop, string repId)
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await new VisitScheduleStore(own, CoverageOn(own), TimeProvider.System)
                .SetDayAsync(shop, repId, null, day, isLateConfirmed: false);
        }

        static CoverageStore CoverageOn(OrderingDbContext context) =>
            new(context, new GeographyStore(context), new RepStore(context), TimeProvider.System);
    }

    /// <summary>As the application connects, so that a change that lost a deadlock starts again.</summary>
    [Fact]
    public async Task Should_KeepOneConflict_When_ATabletSendsItsMoveSeveralTimesAtOnce()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int shop = (await customers.AddLocationAsync(customer, "Murphy's", town)).Location!.Id;
        var rep = new StaffMember("rep-a", "Colm", null);
        Assert.Equal(AssignStatus.Assigned, await new CoverageStore(
            db, geography, new RepStore(db), TimeProvider.System).AssignAsync(
            new PlaceKey(CoverageLevel.County, county), rep, "manager", [new ExpectedMove(null, 1)]));
        Assert.True(await new ManagedAreaStore(db).SetAsync("manager", [new PlaceKey(CoverageLevel.Region, region)]));
        DateOnly today = new BusinessCalendar(TimeProvider.System).Today;
        VisitDue visit = new()
        {
            LocationId = shop, StartsOn = today, EndsOn = today.AddDays(2), State = VisitDueState.Open, ScheduledOn = today
        };
        RepSnapshot snapshot = new()
        {
            Id = Guid.NewGuid(), RepId = rep.Id, TakenAtUtc = DateTimeOffset.UtcNow, LocationIds = [shop]
        };
        db.AddRange(visit, snapshot);
        await db.SaveChangesAsync();
        var move = new CapturedMove(
            Guid.NewGuid(), new OfflineCapture(snapshot.Id, DateTimeOffset.UtcNow), null, today, today.AddDays(5),
            [new SeenVisit(visit.Id, today, today.AddDays(6))]);

        CapturedMoveResult[] results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SendAsync()));

        Assert.All(results, result => Assert.Equal([ScheduleConflictReason.WindowMoved], result.Saved!.Conflicts));
        Assert.Single(results.Select(result => result.Saved!.Id).Distinct());
        ScheduleConflictSummary open = Assert.Single((await ListAsync()).Open);
        Assert.Equal((today.AddDays(5), today, "Colm"), (open.Day, open.ScheduledOn!.Value, open.MakerName));

        // The visit goes, for instance because the plan changed. That settles the conflict once, and the history stays.
        await db.VisitDues.Where(due => due.Id == visit.Id).ExecuteDeleteAsync();
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => ListAsync()));
        ScheduleConflicts listed = await ListAsync();
        Assert.Empty(listed.Open);
        Assert.Equal(ScheduleConflictEnd.WindowMoved, Assert.Single(listed.Resolved).End!.How);

        async Task<CapturedMoveResult> SendAsync()
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await new CapturedMoveStore(
                    own, new ScheduleConflictStore(own, new ManagedAreaStore(own), TimeProvider.System), TimeProvider.System)
                .SaveAsync(shop, rep.Id, move);
        }

        async Task<ScheduleConflicts> ListAsync()
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await new ScheduleConflictStore(own, new ManagedAreaStore(own), TimeProvider.System)
                .ListAsync("manager", everywhere: false, page: 1);
        }
    }

    private OrderingDbContext CreateRetryingContext() =>
        new(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
            .Options);

    [Fact]
    public async Task Should_StartFromTheBasePriceNow_When_AFixedPriceWasSavedBeforeDriftWasRecorded()
    {
        await using OrderingDbContext db = CreateContext();
        await db.Database.MigrateAsync("AddPriceTiers");
        Guid spf30 = Guid.NewGuid(), balm = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO CatalogItems (Id, Sku, Name, UnitPrice, Unit, MinimumQuantity, QuantityStep)
            VALUES ({spf30}, 'SUN-200', 'SPF30', 10, 0, 1, 1), ({balm}, 'SUN-300', 'Balm', 5, 0, 1, 1);
            INSERT INTO PriceTiers (Name, NormalizedName, PercentOff) VALUES ('Tier A', 'TIER A', 10);
            INSERT INTO PriceTierProducts (TierId, ProductId, FixedPrice, PercentOff, Unit)
            SELECT Id, {spf30}, 9, NULL, 0 FROM PriceTiers UNION ALL SELECT Id, {balm}, NULL, 20, 0 FROM PriceTiers;
            """);

        await db.Database.MigrateAsync();

        var tiers = new PriceTierStore(db);
        int tier = Assert.Single(await tiers.ListAsync()).Id;
        PriceTierPrices saved = (await tiers.FindAsync(tier, null))!;
        Assert.Equal([10m, null], saved.Prices.Select(price => price.BasePriceWhenSet));
        Assert.Equal(0, saved.Tier.DriftedCount);
        await new ProductStore(db, TimeProvider.System).ChangeBasePriceAsync(spf30, 12m, 10m);
        Assert.Equal(1, (await tiers.FindAsync(tier, null))!.Tier.DriftedCount);
    }

    [Fact]
    public async Task Should_ReplaceNoTierPriceUnseen_When_TwoChangesRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var tiers = new PriceTierStore(db);
        int tier = (await tiers.AddAsync("Tier A", 10m))!.Id;
        Assert.Null(await tiers.AddAsync("TIER A", null));
        var catalog = new CatalogStore(db, TimeProvider.System);
        Guid spf30 = (await catalog.TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        Guid balm = (await catalog.TryAddAsync("SUN-300", "Balm", 12.35m)).Item!.Id;

        // Both saw no price, so the second one is refused whichever that is.
        ChangePriceTierStatus[] results = await Task.WhenAll(SetAsync(8.50m), SetAsync(9m));

        Assert.Equal([ChangePriceTierStatus.Saved, ChangePriceTierStatus.TermsChanged], results.Order());
        PriceTierPrices prices = (await tiers.PriceAsync(tier, [spf30, balm]))!;
        Assert.Equal(
            [results[0] == ChangePriceTierStatus.Saved ? 8.50m : 9m, 11.12m], prices.Prices.Select(p => p.Price));
        Assert.Equal(spf30, Assert.Single((await tiers.FindAsync(tier, "SUN-100"))!.Prices).Product.Id);
        Assert.Empty((await tiers.FindAsync(tier, "SUN-200"))!.Prices);

        async Task<ChangePriceTierStatus> SetAsync(decimal price)
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new PriceTierStore(own).SetTermsAsync(
                tier, [new TierTermsChange(spf30, new TierTerms(price, null), UnitOfMeasure.Each, TierTerms.None)]);
        }
    }

    [Fact]
    public async Task Should_ReplaceNoCustomerTiersUnseen_When_TwoChangesRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int shop = (await customers.AddLocationAsync(customer, "Shop", town)).Location!.Id;
        Guid spf30 = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        var tiers = new PriceTierStore(db);
        int ten = (await tiers.AddAsync("Tier A", 10m))!.Id, twenty = (await tiers.AddAsync("Tier B", 20m))!.Id;

        // Both saw no tiers, so the second one is refused whichever that is.
        SetCustomerPriceTiersStatus[] results = await Task.WhenAll(SetAsync(ten), SetAsync(twenty));

        Assert.Equal([SetCustomerPriceTiersStatus.Saved, SetCustomerPriceTiersStatus.TiersChanged], results.Order());
        bool isFirst = results[0] == SetCustomerPriceTiersStatus.Saved;
        CustomerPriceTiers saved = (await new CustomerPriceTierStore(db, tiers).FindAsync(customer))!;
        Assert.Equal([isFirst ? ten : twenty], saved.AssignedIds);
        Assert.Equal(isFirst ? 10.80m : 9.60m, Assert.Single(saved.Sample).Customer.Price);
        Assert.Equal(saved.Sample[0].Customer.Price, Assert.Single(
            await new RepProductStore(db, TimeProvider.System).ReadAtAsync(shop, "colm", [spf30])).UnitPrice);

        async Task<SetCustomerPriceTiersStatus> SetAsync(int tier)
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new CustomerPriceTierStore(own, new PriceTierStore(own)).SetAsync(customer, [tier], []);
        }
    }

    [Fact]
    public async Task Should_SaveOneQuantityBreak_When_TwoFromTheSameQuantityRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        Guid gauze = (await new CatalogStore(db, TimeProvider.System).TryAddAsync(
            "GAU-100", "Gauze", 5m, measure: new ProductMeasure(UnitOfMeasure.Metre, 0.5m, 0.25m))).Item!.Id;

        AddQuantityBreakResult[] results = await Task.WhenAll(AddAsync(4.50m), AddAsync(4.25m));

        Assert.Equal(
            [AddQuantityBreakStatus.Added, AddQuantityBreakStatus.DuplicateQuantity],
            results.Select(result => result.Status).Order());
        decimal price = results[0].Status == AddQuantityBreakStatus.Added ? 4.50m : 4.25m;
        var store = new QuantityBreakStore(db);
        Assert.Equal(price, Assert.Single(await store.ListAsync(gauze)).Price);
        RepProduct product = Assert.Single(
            await new RepProductStore(db, TimeProvider.System).ReadAsync("colm", [gauze]));
        Assert.Equal([5m, price], new[] { product.PriceAt(2.25m), product.PriceAt(2.375m) });
        Assert.True(await store.RemoveAsync(gauze, 2.375m, UnitOfMeasure.Metre));
        Assert.Empty(await store.ListAsync(gauze));

        async Task<AddQuantityBreakResult> AddAsync(decimal breakPrice)
        {
            await using OrderingDbContext own = CreateContext();
            return await new QuantityBreakStore(own).AddAsync(gauze, 2.375m, breakPrice, UnitOfMeasure.Metre);
        }
    }

    [Fact]
    public async Task Should_SaveAndRevertAPositionOnce_When_TheSameRequestsRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var rathdrum = new GeoPosition(52.9329, -6.2244);
        Assert.Equal(rathdrum, (await geography.SetTownPositionAsync(town, rathdrum))!.Position);
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int shop = (await customers.AddLocationAsync(customer, "Shop", town)).Location!.Id;
        Assert.Equal(AssignStatus.Assigned, await new CoverageStore(db, geography, new RepStore(db), TimeProvider.System)
            .AssignAsync(new PlaceKey(CoverageLevel.Location, shop), new StaffMember("colm", "Colm", null), "manager",
                [new ExpectedMove(null, 1)]));

        // Only one of the same readings is saved, so going back twice leaves the earlier position in place.
        await CaptureTwiceAsync(rathdrum);
        await CaptureTwiceAsync(rathdrum with { Latitude = 52.9339 });
        IReadOnlyList<RepPosition> positions = await RaceAsync(store => store.ReadAsync(shop, "colm"));
        Assert.Equal([52.9339, 52.9329], positions.Select(position => position.Latitude));
        RevertPositionStatus[] reverted = await Task.WhenAll(RevertAsync(), RevertAsync());

        Assert.All(reverted, status => Assert.Equal(RevertPositionStatus.Reverted, status));
        Assert.Equal(
            positions[1].Id, Assert.Single(await RaceAsync(store => store.ReadAsync(shop, "colm"))).Id);
        Assert.Equal(2, await db.LocationPositions.CountAsync());

        Task<RevertPositionStatus> RevertAsync() =>
            RaceAsync(store => store.RevertAsync(shop, "colm", positions[0].Id));

        async Task CaptureTwiceAsync(GeoPosition position)
        {
            CapturePositionResult?[] results = await Task.WhenAll(CaptureAsync(), CaptureAsync());
            Assert.All(results, result => Assert.Equal(new CapturePositionResult(Far: null), result));

            Task<CapturePositionResult?> CaptureAsync() => RaceAsync(store =>
                store.CaptureAsync(shop, "colm", new PositionReading(position, 10), isConfirmed: false));
        }

        async Task<T> RaceAsync<T>(Func<LocationPositionStore, Task<T>> change)
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            var coverage = new CoverageStore(own, new GeographyStore(own), new RepStore(own), TimeProvider.System);
            return await change(new LocationPositionStore(own, coverage, TimeProvider.System));
        }
    }

    [Fact]
    public async Task Should_ListGapsAndEnterOnePosition_When_TwoPeopleFixTheSameGap()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int first = (await customers.AddLocationAsync(customer, "First", town)).Location!.Id;
        int second = (await customers.AddLocationAsync(customer, "Second", town)).Location!.Id;
        var gaps = new LocationGapStore(db, new CoverageStore(db, geography, new RepStore(db), TimeProvider.System));
        LocationGapPage noRep = (await gaps.ListAsync(LocationGap.NoRep, first))!;
        Assert.Equal(second, Assert.Single(noRep.Items).Location.Id);
        Assert.Equal([0, 2, 2, 2], noRep.Counts.OrderBy(count => count.Key).Select(count => count.Value));

        EnterPositionStatus[] entered = await Task.WhenAll(EnterAsync(52.9329, "one"), EnterAsync(52.9339, "two"));

        Assert.Equal([EnterPositionStatus.Saved, EnterPositionStatus.HasPosition], entered.Order());
        Assert.Single(await db.LocationPositions.ToListAsync());
        LocationGapPage positions = (await gaps.ListAsync(LocationGap.UnconfirmedPosition, null))!;
        Assert.Equal(second, Assert.Single(positions.Items).Location.Id);

        async Task<EnterPositionStatus> EnterAsync(double latitude, string by)
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            var coverage = new CoverageStore(own, new GeographyStore(own), new RepStore(own), TimeProvider.System);
            return (await new LocationPositionStore(own, coverage, TimeProvider.System).EnterMissingAsync(
                customer, first, new GeoPosition(latitude, -6.2244), isConfirmed: false, by)).Status;
        }
    }

    [Fact]
    public async Task Should_SaveOneLead_When_TheSameRequestsRace()
    {
        await MigrateAsync();
        var entry = new LeadEntry(Guid.NewGuid(), "New chemist, Main Street Arklow", "Seen from the car", null);

        LeadSummary?[] saved = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await Leads(own).CaptureAsync("colm", entry);
        }));

        await using OrderingDbContext db = CreateContext();
        LeadSummary lead = Assert.Single((await Leads(db).ListAsync("colm")).Leads);
        Assert.All(saved, one => Assert.Equal(lead, one));

        // Subject ids that differ only in letter case are different people.
        Assert.Empty((await Leads(db).ListAsync("Colm")).Leads);

        Assert.True((await Leads(db).FollowUpAsync("colm", lead.Id)).IsSaved);
        Assert.Null((await Leads(db).CloseAsync("Colm", lead.Id, "Not mine")).Lead);
        Assert.Equal(LeadState.Dead, (await Leads(db).CloseAsync("colm", lead.Id, "Unit never opened")).Lead!.State);

        static LeadStore Leads(OrderingDbContext db) =>
            new(db, TimeProvider.System, Options.Create(new LeadOptions()));
    }

    [Fact]
    public async Task Should_SaveOneProspectOrCloseTheLead_When_TheRequestsRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int wicklow = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int arklow = (await geography.AddAsync("Arklow", region, wicklow)).Place!.Id;
        LeadSummary lead = await CaptureAsync(), contested = await CaptureAsync();
        Assert.Equal(arklow, Assert.Single((await Prospects(db).StartAsync("colm", lead.Id))!.Towns.Items).Id);

        var entry = new ProspectEntry(
            Guid.NewGuid(), lead.Id, "Main Street Pharmacy", arklow, Susceptibility.High, null, null)
        {
            Position = new PositionReading(new GeoPosition(52.79413333333333, -6.164912345678901), 12.345678)
        };
        CreateProspectResult[] saved = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await Prospects(own).CreateAsync("colm", entry);
        }));
        Assert.All(saved, one => Assert.Equal((CreateProspectStatus.Created, saved[0].Prospect), (one.Status, one.Prospect)));
        Assert.Equal(1, await db.Prospects.CountAsync());

        // Without a lead nothing but the submission id keeps the copies apart, and two reps can save one shop at once.
        ProspectEntry walkIn = entry with { SubmissionId = Guid.NewGuid(), LeadId = null, Name = "Harbour Chemist" };
        CreateProspectResult[] both = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await Prospects(own).CreateAsync(i % 2 == 0 ? "colm" : "aoife", walkIn);
        }));
        Assert.All(both, one => Assert.Equal(CreateProspectStatus.Created, one.Status));
        Assert.Equal(3, await db.Prospects.CountAsync());
        DuplicateMatch match = await db.DuplicateMatches.SingleAsync();
        Assert.Equal(
            both.Select(one => one.Prospect!.Id).Distinct().Order(), [match.EarlierProspectId!.Value, match.ProspectId]);

        // Copies of one change to the susceptibility add it once, and of two different completions one is saved.
        int walkedIn = both[0].Prospect!.Id;
        ProspectRating?[] ratings = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await Prospects(own).RateAsync("colm", walkedIn, Susceptibility.Low, "Owner changed");
        }));
        Assert.All(ratings, rating => Assert.Equal(Susceptibility.Low, rating!.Susceptibility));
        CompleteProspectResult[] completions = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await Prospects(own).CompleteAsync("colm", walkedIn, 0, new ProspectDetails($"{i % 2} Main Street", null, null));
        }));
        Assert.Equal(3, completions.Count(completion => completion.Status == CompleteProspectStatus.Saved));
        Assert.Equal(3, completions.Count(completion => completion.Status == CompleteProspectStatus.DetailsChanged));
        ProspectRecord completed = (await Prospects(db).FindAsync("colm", walkedIn))!;
        Assert.Equal((1, 2), (completed.Revision, completed.Ratings.Count));

        // Only one of these decisions is saved.
        DuplicateReview review = (await Duplicates(db).FindAsync(match.ProspectId))!;
        Assert.Equal(match.Id, Assert.Single(review.Prospects).MatchId);
        Assert.Equal(1, (await Duplicates(db).ListWaitingAsync()).Count);
        DecideDuplicateStatus[] decisions = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await Duplicates(own).DecideAsync(match.ProspectId, "office", new DuplicateDecision(
                DuplicateOutcome.Merged, [match.Id], match.Id, null, i % 2 == 0 ? match.ProspectId : match.EarlierProspectId));
        }));
        Assert.Equal(3, decisions.Count(decision => decision == DecideDuplicateStatus.Decided));
        Assert.Equal(3, decisions.Count(decision => decision == DecideDuplicateStatus.Changed));
        Assert.Equal(1, await db.Prospects.CountAsync(p => p.MergedIntoId != null && p.Outcome == DuplicateOutcome.Merged));
        Assert.Equal(0, (await Duplicates(db).ListWaitingAsync()).Count);

        // Handing a location over and deciding that the prospect is new exclude each other too.
        var customers = new CustomerStore(db);
        int location = (await customers.AddLocationAsync(
            (await customers.AddAsync("Kavanagh"))!.Id, "Kavanagh Pharmacy", arklow)).Location!.Id;
        await new RepStore(db).SaveAsync(new StaffMember("colm", "Colm", null));
        int lapsed = (await Prospects(db).CreateAsync(
            "colm", walkIn with { SubmissionId = Guid.NewGuid(), Name = "Kavanagh Chemist" })).Prospect!.Id;
        LocationMatch account = Assert.Single((await Duplicates(db).FindAsync(lapsed))!.Locations);
        Assert.Equal(new OrderingPattern(null, null), account.Orders);
        decisions = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await Duplicates(own).DecideAsync(lapsed, "office", i % 2 == 0
                ? new DuplicateDecision(DuplicateOutcome.HandedOver, [account.MatchId], account.MatchId)
                : new DuplicateDecision(DuplicateOutcome.New, [account.MatchId]));
        }));
        Assert.Equal(3, decisions.Count(decision => decision == DecideDuplicateStatus.Decided));
        bool isHandedOver = await db.OwnersNow().AnyAsync(owner => owner.Location.Id == location && owner.RepId == "colm");
        Assert.Equal(isHandedOver, (await Prospects(db).FindAsync("colm", lapsed))!.Outcome?.Location?.Id == location);

        // A prospect gets one location, and becomes a customer once, however many ask.
        int toOrder = saved[0].Prospect!.Id;
        OpenProspectLocationResult[] opened = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await new ProspectLocationStore(
                own, new CoverageStore(own, new GeographyStore(own), new RepStore(own), TimeProvider.System), new RepStore(own))
                .OpenAsync(new StaffMember("colm", "Colm", null), toOrder);
        }));
        Assert.All(opened, one => Assert.Equal(OpenProspectLocationStatus.Opened, one.Status));
        int ordered = Assert.Single(opened.Select(one => one.LocationId).Distinct())!.Value;
        db.LocationOrders.Add(new LocationOrder
        {
            LocationId = ordered, RepId = "colm", State = LocationOrderState.Accepted,
            CapturedAtUtc = DateTimeOffset.UtcNow, SubmittedAtUtc = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        int[] converted = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await own.ConvertProspectsAsync(DateTimeOffset.UtcNow, CancellationToken.None);
        }));
        Assert.Equal(1, converted.Sum());
        Assert.False(await db.Locations.Where(l => l.Id == ordered).Select(l => l.Customer.IsProspect).SingleAsync());

        // Only one of these can have the lead: two different prospects, or closing it.
        bool[] won = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return i % 2 == 0
                ? (await Leads(own).CloseAsync("colm", contested.Id, $"Reason {i}")).IsSaved
                : (await Prospects(own).CreateAsync(
                    "colm", entry with { SubmissionId = Guid.NewGuid(), LeadId = contested.Id })).Prospect is not null;
        }));
        Assert.Single(won, isWinner => isWinner);
        LeadSummary after = (await Leads(db).FindAsync("colm", contested.Id))!;
        Assert.Equal(after.Prospect is null, after.State == LeadState.Dead);

        async Task<LeadSummary> CaptureAsync() => (await Leads(db).CaptureAsync(
            "colm", new LeadEntry(Guid.NewGuid(), "New chemist, Main Street Arklow", "Seen from the car", null)))!;

        OrderingDbContext CreateRetryingContext() => new(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
            .Options);

        static LeadStore Leads(OrderingDbContext db) =>
            new(db, TimeProvider.System, Options.Create(new LeadOptions()));

        static DuplicateStore Duplicates(OrderingDbContext db) => new(
            db,
            TimeProvider.System,
            new CoverageStore(db, new GeographyStore(db), new RepStore(db), TimeProvider.System),
            Prospects(db));

        static ProspectStore Prospects(OrderingDbContext db) =>
            new(
                db, TimeProvider.System, Leads(db), new GeographyStore(db), new RepProductStore(db, TimeProvider.System));
    }

    [Fact]
    public async Task Should_KeepOneAreaAndPageByTown_When_AManagerSavesTheirAreaTwiceAtOnce()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int wicklow = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int dublin = (await geography.AddAsync("Dublin", region, null)).Place!.Id;
        int rathdrum = (await geography.AddAsync("Rathdrum", region, wicklow)).Place!.Id;
        int arklow = (await geography.AddAsync("Arklow", region, wicklow)).Place!.Id;
        int swords = (await geography.AddAsync("Swords", region, dublin)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int first = (await customers.AddLocationAsync(customer, "Shop", rathdrum)).Location!.Id;
        await customers.AddLocationAsync(customer, "Shop", arklow);
        await customers.AddLocationAsync(customer, "Shop", swords);

        // One county and one region at a time, so that a mix of two saves would show.
        PlaceKey county = new(CoverageLevel.County, wicklow), all = new(CoverageLevel.Region, region);
        bool[] saved = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new ManagedAreaStore(own).SetAsync("manager", [i % 2 == 0 ? county : all]);
        }));
        Assert.All(saved, Assert.True);
        Assert.Single(await db.ManagedAreas.ToListAsync());

        var areas = new ManagedAreaStore(db);
        await areas.SetAsync("manager", [county]);
        var store = new UnassignedLocationStore(
            db, new CoverageStore(db, geography, new RepStore(db), TimeProvider.System), areas);
        UnassignedLocationPage page = (await store.ListAsync("manager", false, null))!;
        Assert.Equal((2, 3), (page.InArea, page.Everywhere));
        Assert.Equal(["Arklow", "Rathdrum"], page.Towns.Select(town => town.Town.Name));
        Assert.Empty((await store.ListAsync("manager", false, first))!.Towns);
        Assert.Equal("Swords", Assert.Single((await store.ListAsync("manager", true, first))!.Towns).Town.Name);
        Assert.Empty((await store.ListAsync("MANAGER", false, null))!.Area);
    }

    [Fact]
    public async Task Should_ReadARepsCoverageAndHistory_When_ABatchAndATownMoveChangedIt()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        var reps = new RepStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int wicklow = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int wexford = (await geography.AddAsync("Wexford", region, null)).Place!.Id;
        int rathdrum = (await geography.AddAsync("Rathdrum", region, wicklow)).Place!.Id;
        int arklow = (await geography.AddAsync("Arklow", region, wicklow)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int shop = (await customers.AddLocationAsync(customer, "Shop", rathdrum)).Location!.Id;
        await customers.AddLocationAsync(customer, "Other shop", rathdrum);
        await customers.AddLocationAsync(customer, "Shop", arklow);
        StaffMember colm = new("colm", "Colm", null), aoife = new("aoife", "Aoife", null);
        var coverage = new CoverageStore(db, geography, reps, TimeProvider.System);
        await coverage.AssignAsync(new PlaceKey(CoverageLevel.County, wicklow), colm, "manager", [new ExpectedMove(null, 3)]);
        await new BatchStore(db, coverage, reps, TimeProvider.System)
            .ReassignAsync("Paternity cover", colm.Id, aoife, [shop], "manager");
        await new TownMoveStore(db, geography, coverage, TimeProvider.System)
            .MoveAsync(arklow, wexford, new AgreedTownMove(wicklow, 1, 1, colm.Id, null), "office");
        var specialists = new SpecialistStore(
            db, reps, new RepProductStore(db, TimeProvider.System), TimeProvider.System);
        await specialists.AssignAsync(
            colm, [new ScopeGroup(new CustomerSummary(customer, "Murphy Group"), null, null, [])], "manager");
        var store = new RepCoverageStore(db, specialists);

        RepCoverage read = await store.ReadAsync(colm.Id, allChanges: false);

        Assert.Equal(1, read.Owned);
        HeldTerritory held = Assert.Single(read.Territories);
        Assert.Equal(("Wicklow", "Leinster", 2), (held.Name, held.Within, held.Locations));
        Assert.Equal(new OwnedLocations(aoife.Id, "Aoife", 1), Assert.Single(held.CarvedOut));
        Assert.Equal(3, Assert.Single(read.Specialists).Matching);
        Assert.Equal(
            [
                (CoverageChangeKind.Lost, 1, null, "Arklow", null),
                (CoverageChangeKind.Lost, 1, "Aoife", null, "Paternity cover"),
                (CoverageChangeKind.Gained, 3, null, "Wicklow", null)
            ],
            read.Changes.Select(change =>
                (change.Kind, change.Locations, change.Other, change.Place, change.Batch?.Name)));
        Assert.Equal(1, (await store.ReadAsync(aoife.Id, allChanges: true)).Assigned);
        Assert.Equal([new(aoife, false, 1), new RepListItem(colm, true, 1)], await store.ListAsync([colm]));
        Assert.Equal(aoife, await store.FindFormerAsync(aoife.Id));
    }

    [Fact]
    public async Task Should_KeepOneClosure_When_TwoPeopleRecordOneAtOnce()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int shop = (await customers.AddLocationAsync(customer, "Shop", town)).Location!.Id;
        DateOnly today = new BusinessCalendar(TimeProvider.System).Today;

        SetClosureStatus[] recorded = await Task.WhenAll(RecordAsync(7, "one"), RecordAsync(14, "two"));

        Assert.Equal([SetClosureStatus.Saved, SetClosureStatus.ClosureChanged], recorded.Order());
        TemporaryClosure closure = Assert.Single(await db.TemporaryClosures.ToListAsync());
        Assert.Equal(today.AddDays(closure.ChangedById == "one" ? 7 : 14), closure.EndsOn);

        async Task<SetClosureStatus> RecordAsync(int days, string by)
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            var coverage = new CoverageStore(own, new GeographyStore(own), new RepStore(own), TimeProvider.System);
            return (await new TemporaryClosureStore(own, coverage, TimeProvider.System).SetByHeadOfficeAsync(
                customer, shop, by, new ClosedDays(today, today.AddDays(days)), replaces: null)).Status;
        }
    }

    [Fact]
    public async Task Should_CloseOnceAndSubmitNothingAfter_When_ADraftIsSubmittedAtTheSameTime()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int shop = (await customers.AddLocationAsync(customer, "Shop", town)).Location!.Id;
        Assert.Equal(AssignStatus.Assigned, await CoverageOn(db).AssignAsync(
            new PlaceKey(CoverageLevel.Location, shop),
            new StaffMember("rep-a", "Rep", null),
            "manager",
            [new ExpectedMove(null, 1)]));
        Guid product = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("PLA-1", "Plasters", 2m)).Item!.Id;
        List<int> drafts = [];
        for (int i = 0; i < 6; i++)
            drafts.Add((await OrdersOn(db).StartAsync(shop, "rep-a", Guid.NewGuid(), new OrderEntry(product, 4))).OrderId!.Value);

        Task<PermanentClosureState?>[] closing = [.. Enumerable.Range(0, 3).Select(CloseAsync)];
        DraftOrderResult[] submitted = await Task.WhenAll(drafts.Select(SubmitAsync));
        PermanentClosureState?[] closed = await Task.WhenAll(closing);

        PermanentClosure closure = Assert.Single(await db.PermanentClosures.AsNoTracking().ToListAsync());
        Assert.All(closed, state => Assert.NotNull(state!.ClosedAt));
        Assert.Null(closure.ReopenedAtUtc);
        Assert.All(submitted, result => Assert.Contains(result.Status, new[] { DraftOrderStatus.Done, DraftOrderStatus.Closed }));
        Assert.Equal(
            submitted.Count(result => result.Status == DraftOrderStatus.Done),
            await db.LocationOrders.CountAsync(order => order.State == LocationOrderState.Pending));
        foreach (int draft in drafts.Where((_, i) => submitted[i].Status == DraftOrderStatus.Closed))
            Assert.Equal(DraftOrderStatus.Closed, (await SubmitAsync(draft)).Status);

        async Task<PermanentClosureState?> CloseAsync(int by)
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new PermanentClosureStore(own, TimeProvider.System).SetAsync(customer, shop, true, $"office-{by}");
        }

        async Task<DraftOrderResult> SubmitAsync(int draft)
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await OrdersOn(own).SubmitAsync(shop, "rep-a", draft, [new ReviewedLine(product, 4, 2m)]);
        }

        static DraftOrderStore OrdersOn(OrderingDbContext context) => new(
            context,
            CoverageOn(context),
            new RepProductStore(context, TimeProvider.System),
            TestCutOff.FarAway(),
            TimeProvider.System);

        static CoverageStore CoverageOn(OrderingDbContext context) =>
            new(context, new GeographyStore(context), new RepStore(context), TimeProvider.System);
    }

    [Fact]
    public async Task Should_KeepOneMove_When_TheTownIsMovedToTwoCountiesAtOnce()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int wicklow = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int wexford = (await geography.AddAsync("Wexford", region, null)).Place!.Id;
        int kildare = (await geography.AddAsync("Kildare", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Arklow", region, wicklow)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int shop = (await customers.AddLocationAsync(customer, "Shop", town)).Location!.Id;
        var coverage = new CoverageStore(db, geography, new RepStore(db), TimeProvider.System);
        Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
            new PlaceKey(CoverageLevel.County, wicklow), new StaffMember("colm", "Colm", null), "manager",
            [new ExpectedMove(null, 1)]));

        MoveTownStatus[] results = await Task.WhenAll(MoveAsync(wexford), MoveAsync(kildare));

        Assert.Equal([MoveTownStatus.Moved, MoveTownStatus.ImpactChanged], results.Order());
        Assert.Equal(
            results[0] == MoveTownStatus.Moved ? "Wexford" : "Kildare",
            (await geography.FindTownAsync(town))!.Town.County);
        Assert.Equal(wicklow, (await db.TownMoves.AsNoTracking().SingleAsync()).FromCountyId);
        Assert.Equal(RepOwnership.Former, await coverage.ReadOwnershipAsync(shop, "colm"));
        LocationHistory history = (await coverage.FindLocationCoverageAsync(shop))!.History;
        AssignmentPeriod period = Assert.Single(history.Assignments);
        Assert.Equal(("Wicklow", AssignmentEffect.OwnerBefore), (period.Place, period.Effect));
        Assert.Equal(period.Until, Assert.Single(history.TownMoves).At);
        Assert.Equal(DeleteTownStatus.InUse, (await geography.DeleteTownAsync(town)).Status);

        async Task<MoveTownStatus> MoveAsync(int county)
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            var places = new GeographyStore(own);
            var owners = new CoverageStore(own, places, new RepStore(own), TimeProvider.System);
            return await new TownMoveStore(own, places, owners, TimeProvider.System).MoveAsync(
                town, county, new AgreedTownMove(wicklow, 1, 1, "colm", null), "office");
        }
    }

    [Fact]
    public async Task Should_KeepOneLevelOfBranches_When_LocationsChooseEachOtherAtOnce()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        Assert.NotNull(await new DirectoryTypeStore(db).AddAsync(DirectoryTypeKind.Locations, "Pharmacy"));
        Assert.Null(await new DirectoryTypeStore(db).AddAsync(DirectoryTypeKind.Locations, "PHARMACY"));
        int large = (await new LocationProfileStore(db).AddAsync("Large pharmacy"))!.Id;
        Guid product = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        await new LocationProfileStore(db).SetThresholdAsync(
            large, product, 6m, UnitOfMeasure.Each, new LocationProfileImpact(0, 0));
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int one = (await customers.AddLocationAsync(customer, "One", town)).Location!.Id;
        int other = (await customers.AddLocationAsync(customer, "Other", town)).Location!.Id;

        SetLocationSetupStatus[] results = await Task.WhenAll(LinkAsync(one, other), LinkAsync(other, one));

        Assert.Equal(
            [SetLocationSetupStatus.Saved, SetLocationSetupStatus.MasterIsBranch], results.Order());
        int branch = results[0] == SetLocationSetupStatus.Saved ? one : other;
        LocationOverview overview = (await new LocationSetupStore(db).FindOverviewAsync(customer, branch, null))!;
        Assert.NotNull(overview.MasterLocation);
        Assert.Empty(overview.Branches);
        Assert.Equal(6m, Assert.Single(overview.Thresholds).Threshold.Value);

        async Task<SetLocationSetupStatus> LinkAsync(int location, int master)
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new LocationSetupStore(own).SetAsync(
                customer, location, new LocationSetup(null, [large], master), new LocationSetup(null, [], null));
        }
    }

    [Fact]
    public async Task Should_NeverLoseAChosenType_When_DeletingRacesWithChoosing()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int shop = (await customers.AddLocationAsync(customer, "Shop", town)).Location!.Id;
        int mary = (await new ContactStore(db).AddAsync(customer, shop, "Mary Walsh")).Contact!.Id;
        var types = new DirectoryTypeStore(db);

        for (int round = 0; round < 10; round++)
        {
            int type = (await types.AddAsync(DirectoryTypeKind.Contacts, $"Type {round}"))!.Id;
            Task<SetContactTypeResult> choosing = RunAsync(own =>
                new ContactStore(own).SetTypeAsync(customer, shop, mary, type));
            Task<DeleteTypeResult> deleting = RunAsync(own =>
                new DirectoryTypeStore(own).DeleteAsync(DirectoryTypeKind.Contacts, type));

            Assert.Contains(
                ((await choosing).Status, (await deleting).Status),
                new[]
                {
                    (SetContactTypeStatus.Saved, DeleteTypeStatus.InUse),
                    (SetContactTypeStatus.TypeNotAvailable, DeleteTypeStatus.Deleted)
                });
        }

        async Task<T> RunAsync<T>(Func<OrderingDbContext, Task<T>> change)
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await change(own);
        }
    }

    [Fact]
    public async Task Should_AddADueReasonTypeOnce_When_TwoManagersAddItTogether()
    {
        await MigrateAsync();

        MaintainedReasonType?[] added = await Task.WhenAll(AddAsync("Stock take"), AddAsync("STOCK TAKE"));

        // The four that the migrations add keep their names and ids.
        Assert.True(Assert.Single(added.OfType<MaintainedReasonType>()).Type.Id > 4);
        Assert.Null(await AddAsync("ORDER DEADLINE"));
        await using OrderingDbContext db = CreateContext();
        Assert.Equal(5, (await new DueReasonTypeStore(db).ListAsync()).Count);

        async Task<MaintainedReasonType?> AddAsync(string name)
        {
            await using OrderingDbContext own = CreateContext();
            return await new DueReasonTypeStore(own).AddAsync(name, DueReasonIcon.Box, DueReasonColour.Blue);
        }
    }

    [Fact]
    public async Task Should_KeepUsedListEntries_When_DeletingAndArchiving()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var lists = new ProductListStore(db);
        var classifications = new ProductClassificationStore(db);
        Guid product = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        int primary = await AddAsync(ProductListKind.Brands, "SunCo"), other = await AddAsync(ProductListKind.Brands, "OldCo");
        int supplier = await AddAsync(ProductListKind.Suppliers, "Uniphar");
        int profile = await AddAsync(ProductListKind.Profiles, "Sun care"), vegan = await AddAsync(ProductListKind.Attributes, "Vegan");
        var chosen = new ProductClassification(profile, [vegan], primary, [other], supplier);
        Assert.Equal(SetClassificationStatus.Set, await classifications.SetAsync(product, chosen));

        (ProductListKind Kind, int Id)[] used =
        [
            (ProductListKind.Brands, primary), (ProductListKind.Brands, other), (ProductListKind.Suppliers, supplier),
            (ProductListKind.Profiles, profile), (ProductListKind.Attributes, vegan)
        ];
        foreach ((ProductListKind kind, int id) in used)
        {
            Assert.Equal(DeleteListEntryStatus.InUse, (await lists.DeleteAsync(kind, id)).Status);
            ProductListSummary archived = (await lists.SetArchivedAsync(kind, id, true))!;
            Assert.True(archived is { IsArchived: true, ProductCount: 1 });
        }

        Assert.Equal(SetClassificationStatus.Set, await classifications.SetAsync(product, chosen));

        async Task<int> AddAsync(ProductListKind kind, string name) => (await lists.AddAsync(kind, name))!.Id;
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

    private sealed class SqlCommandRecorder : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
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

    [Fact]
    public async Task Should_AssignTheTerritoryOnce_When_ManagersRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        int customer = (await new CustomerStore(db).AddAsync("Murphy Group"))!.Id;
        await new CustomerStore(db).AddLocationAsync(customer, "Murphy's Rathdrum", town);
        var wicklow = new PlaceKey(CoverageLevel.County, county);
        const int rivalCount = 8;

        // The first race has nobody to replace, and the second replaces the winner of the first.
        string? holder = null;
        for (int round = 0; round < 2; round++)
        {
            ExpectedMove[] agreed = [new(holder, 1)];
            AssignStatus[] results = await Task.WhenAll(Enumerable.Range(0, rivalCount).Select(async rival =>
            {
                // As in production, where rivals that block each other start again.
                await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                    .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                    .Options);
                return await StoreOn(own).AssignAsync(
                    wicklow, new StaffMember($"rep-{round}-{rival}", $"Rep {rival}", null), "manager", agreed);
            }));

            Assert.Single(results, AssignStatus.Assigned);
            Assert.Equal(rivalCount - 1, results.Count(result => result == AssignStatus.ImpactChanged));
            holder = (await StoreOn(db).ListLocationsAsync(town, null))!.Items.Single().Owner!.RepId;
            Assert.StartsWith($"rep-{round}-", holder);
        }

        List<TerritoryAssignment> history = await db.TerritoryAssignments.AsNoTracking().OrderBy(a => a.Id).ToListAsync();
        Assert.Equal(2, history.Count);
        Assert.Equal(history[1].AssignedAtUtc, history[0].EndedAtUtc);
        Assert.Null(history[1].EndedAtUtc);

        AssignmentImpact impact = (await StoreOn(db).PreviewAsync(new PlaceKey(CoverageLevel.Region, region), "rep"))!;
        Assert.Equal((holder, 1), (Assert.Single(impact.Excepted).RepId, impact.Excepted[0].Count));

        static CoverageStore StoreOn(OrderingDbContext context) =>
            new(context, new GeographyStore(context), new RepStore(context), TimeProvider.System);
    }

    [Fact]
    public async Task Should_TransferTheAreasOnce_When_ManagersRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int wicklow = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int kildare = (await geography.AddAsync("Kildare", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, wicklow)).Place!.Id;
        int customer = (await new CustomerStore(db).AddAsync("Murphy Group"))!.Id;
        int shop = (await new CustomerStore(db).AddLocationAsync(customer, "Murphy's Rathdrum", town)).Location!.Id;
        PlaceKey[] places = [new(CoverageLevel.County, wicklow), new(CoverageLevel.County, kildare)];
        CoverageStore coverage = CoverageOn(db);
        var colm = new StaffMember("colm", "Colm", null);
        foreach ((PlaceKey place, int moving) in new[]
        {
            (new PlaceKey(CoverageLevel.Region, region), 1), (places[0], 0), (new PlaceKey(CoverageLevel.Location, shop), 0)
        })
            Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
                place, colm, "manager", moving == 0 ? [] : [new ExpectedMove(null, moving)]));

        TransferStatus[] results = await Task.WhenAll(Enumerable.Range(0, 6).Select(async rival =>
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new TransferStore(own, CoverageOn(own), new RepStore(own), TimeProvider.System).TransferAsync(
                "colm", new StaffMember($"rep-{rival}", $"Rep {rival}", null), places,
                new AgreedTransfer(1, [region]), "manager");
        }));

        Assert.Single(results, TransferStatus.Transferred);
        Assert.Equal(5, results.Count(result => result == TransferStatus.ImpactChanged));
        List<TerritoryAssignment> current =
            await db.TerritoryAssignments.AsNoTracking().Where(a => a.EndedAtUtc == null).ToListAsync();
        Assert.Equal(3, current.Count);
        string winner = Assert.Single(current.Select(a => a.RepId).Distinct());
        Assert.StartsWith("rep-", winner);
        Assert.Equal(1, await coverage.OwnedBy(winner).CountAsync());
        Assert.Equal(RepOwnership.Former, await coverage.ReadOwnershipAsync(shop, "colm"));

        static CoverageStore CoverageOn(OrderingDbContext context) =>
            new(context, new GeographyStore(context), new RepStore(context), TimeProvider.System);
    }

    [Fact]
    public async Task Should_MakeOneFullBatch_When_ManagersRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        int customer = (await new CustomerStore(db).AddAsync("Murphy Group"))!.Id;
        db.Locations.AddRange(Enumerable.Range(0, BatchLimits.MaxLocations).Select(i => new Location
        {
            CustomerId = customer, TownId = town, Name = $"Murphy's {i:D4}", NormalizedName = $"MURPHY'S {i:D4}"
        }));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        int[] shops = await db.Locations.OrderBy(l => l.Id).Select(l => l.Id).ToArrayAsync();
        CoverageStore coverage = CoverageOn(db);
        var colm = new StaffMember("colm", "Colm", null);
        Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
            new PlaceKey(CoverageLevel.County, county), colm, "manager", [new ExpectedMove(null, shops.Length)]));
        Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, shops[0]), colm, "manager", []));

        // Each has an open visit, and Colm finishes half of them.
        DateOnly today = new BusinessCalendar(TimeProvider.System).Today;
        db.VisitDues.AddRange(shops.Select(id => new VisitDue
        {
            LocationId = id, StartsOn = today.AddDays(-5), EndsOn = today.AddDays(5), State = VisitDueState.Open,
            ScheduledOn = today.AddDays(1)
        }));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        HashSet<int> left = [.. shops.Where((_, i) => i % 2 == 0)];

        int?[] results = await Task.WhenAll(Enumerable.Range(0, 4).Select(async rival =>
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new BatchStore(own, CoverageOn(own), new RepStore(own), TimeProvider.System).ReassignAsync(
                "Paternity cover", "colm", new StaffMember($"rep-{rival}", $"Rep {rival}", null), shops, "manager", left);
        }));

        int saved = Assert.Single(results, id => id is not null)!.Value;
        var store = new BatchStore(db, coverage, new RepStore(db), TimeProvider.System);
        BatchDetails details = (await store.FindAsync(saved))!;
        Assert.Equal((shops.Length, shops.Length), (details.Batch.Locations, details.Locations.Count));
        Assert.Equal(details.Batch, Assert.Single((await store.ListAsync(null)).Items));
        Assert.Equal(0, await coverage.OwnedBy("colm").CountAsync());

        // SQL Server keeps the times exactly, so what the batch replaced can be found by its moment.
        TerritoryAssignment replaced = await db.TerritoryAssignments.AsNoTracking().SingleAsync(a =>
            a.EndedAtUtc == details.Batch.At);
        Assert.Equal((shops[0], "colm"), (replaced.LocationId, replaced.RepId));

        AssignmentBatch batch = await db.AssignmentBatches.AsNoTracking().SingleAsync();
        ReassignableLocations found = await store.FindLocationsAsync(
            batch.ToRepId, new LocationFilter("murphy’s 0999", county, town, null, null));
        Assert.Equal((shops.Length, 1), (found.Owned, found.Matching));
        Assert.Null(Assert.Single(found.OpenVisits).HeldBy);

        VisitDue[] visits = await db.VisitDues.AsNoTracking().ToArrayAsync();
        Assert.All(visits, due => Assert.Equal(
            left.Contains(due.LocationId)
                ? ("colm", null, today.AddDays(1))
                : ((string?)null, "colm", (DateOnly?)null),
            (due.LeftWithId, due.InheritedFromId, due.ScheduledOn)));
        IReadOnlyList<LeftVisit> toFinish =
            await new RepHomeStore(db, new BusinessCalendar(TimeProvider.System)).ReadLeftAsync("colm");
        Assert.Equal(left.Order(), toFinish.Select(visit => visit.LocationId).Order());
        Assert.All(toFinish, visit => Assert.Equal(details.Batch.ToRep, visit.OwnerName));
        var home = new RepHomeStore(db, new BusinessCalendar(TimeProvider.System));
        Assert.Empty(await home.ReadUpcomingAsync("colm"));
        IReadOnlyList<UpcomingVisit> moved = await home.ReadUpcomingAsync(batch.ToRepId);
        Assert.Equal(shops.Length - left.Count, moved.Count);
        Assert.All(moved, visit => Assert.Equal(("Colm", null), (visit.Due.InheritedFrom, visit.ScheduledOn)));
        await db.VisitDues.ExecuteUpdateAsync(due => due.SetProperty(d => d.ScheduledOn, today));
        Assert.Equal(left.Count, (await home.ReadTodayAsync("colm")).Visits.Count);
        Assert.Equal(moved.Count, (await home.ReadTodayAsync(batch.ToRepId)).Visits.Count);
        Assert.Empty(await home.ReadUpcomingAsync(batch.ToRepId));
        Assert.True(await coverage.IsAssignedAsync(shops[0], "colm"));
        Assert.False(await coverage.IsAssignedAsync(shops[1], "colm"));

        // Managers race to reverse it as well.
        HashSet<string> reps = ["colm", batch.ToRepId];
        BatchReturns returns = (await new BatchReversalStore(db, store, TimeProvider.System).PreviewAsync(saved, reps))!;
        Assert.Equal(shops.Length, returns.Locations.Count(item => item.State == BatchReturnState.Unchanged));
        IReadOnlyList<OwnedLocations>?[] reversals = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new BatchReversalStore(
                    own, new BatchStore(own, CoverageOn(own), new RepStore(own), TimeProvider.System), TimeProvider.System)
                .ReverseAsync(saved, reps, [.. returns.Locations.Select(item => item.Key!)], "manager");
        }));

        Assert.Equal(
            new OwnedLocations("colm", "Colm", shops.Length),
            Assert.Single(Assert.Single(reversals, returned => returned is not null)!));
        Assert.Equal(shops.Length, await coverage.OwnedBy("colm").CountAsync());
        Assert.Equal(shops[0], (await db.TerritoryAssignments.AsNoTracking()
            .SingleAsync(a => a.LocationId != null && a.EndedAtUtc == null)).LocationId);
        Assert.Equal(shops.Length, (await db.BatchReversals.AsNoTracking().SingleAsync()).LocationCount);
        Assert.Equal(0, await db.VisitDues.CountAsync(due => due.LeftWithId != null));
        Assert.Equal(left.Count, await db.VisitDues.CountAsync(due => due.ScheduledOn != null));

        static CoverageStore CoverageOn(OrderingDbContext context) =>
            new(context, new GeographyStore(context), new RepStore(context), TimeProvider.System);
    }

    [Fact]
    public async Task Should_CreateOneFullCampaign_When_CopiesOfItRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        int customer = (await new CustomerStore(db).AddAsync("Murphy Group"))!.Id;
        db.Locations.AddRange(Enumerable.Range(0, CampaignRules.MaxLocations).Select(i => new Location
        {
            CustomerId = customer, TownId = town, Name = $"Murphy's {i:D4}", NormalizedName = $"MURPHY'S {i:D4}"
        }));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        int[] shops = await db.Locations.OrderBy(l => l.Id).Select(l => l.Id).ToArrayAsync();
        StaffMember colm = new("colm", "Colm", null), aoife = new("aoife", "Aoife", null);
        CoverageStore coverage = CoverageOn(db);
        Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, shops[0]), colm, "manager", [new ExpectedMove(null, 1)]));

        // Aoife is a Specialist in the first shop and gets that visit. The others have no rep, so they become Colm's.
        await db.Locations.Where(l => l.Id == shops[0])
            .ExecuteUpdateAsync(l => l.SetProperty(x => x.Name, "Specialist's shop"));
        var specialists = new SpecialistStore(
            db, new RepStore(db), new RepProductStore(db, TimeProvider.System), TimeProvider.System);
        await specialists.AssignAsync(
            aoife, (await specialists.ResolveAsync([new ScopeGroupEntry("Murphy Group", null, null, null, [])])).Groups, "manager");
        HashSet<string> reps = [colm.Id, aoife.Id];
        DateOnly today = new BusinessCalendar(TimeProvider.System).Today;
        CampaignChoices choices = await StoreOn(db).FindLocationsAsync(
            "manager", new CampaignFilter("murphy", false, region, county, null, null, null), reps);
        Assert.Equal((shops.Length, shops.Length), (choices.Matching, choices.Locations.Count));
        Assert.All(choices.Locations, item => Assert.Equal(aoife.Id, Assert.Single(item.Specialists).Id));
        var entry = new CampaignEntry(
            Guid.NewGuid(), "Autumn range launch", today, today.AddDays(14), "Order deadline", 1,
            [("Accepted", true), ("Closed", false)], null,
            [.. shops.Select((id, i) => new CampaignVisitEntry(id, i == 0 ? aoife : colm, AssignsLocation: i > 0))]);

        CreateCampaignResult[] results = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await StoreOn(own).CreateAsync(entry, reps, "manager");
        }));

        CreateCampaignResult first = results[0];
        Assert.Equal(CreateCampaignStatus.Created, first.Status);
        Assert.All(results, result => Assert.Equal(first, result));
        CampaignDetails details = (await StoreOn(db).FindAsync(first.Id!.Value))!;
        Assert.Equal((shops.Length, shops.Length), (details.Campaign.Progress.Visits, details.Visits.Count));
        Assert.Single(details.Visits, visit => visit.RepName == "Aoife");
        Assert.Equal(shops.Length, await coverage.OwnedBy(colm.Id).CountAsync());
        Assert.Equal(shops.Length, await db.TerritoryAssignments.CountAsync());

        // Every page that lists visits reads them from SQL Server.
        var calendar = new BusinessCalendar(TimeProvider.System);
        var home = new RepHomeStore(db, calendar);
        Assert.Equal(shops.Length - 1, (await home.ReadUpcomingAsync(colm.Id)).Count);
        UpcomingVisit routed = Assert.Single(await home.ReadUpcomingAsync(aoife.Id));
        Assert.Equal((shops[0], "Order deadline"), (routed.LocationId, routed.Due.Campaign?.ReasonType?.Name));
        await db.VisitDues.ExecuteUpdateAsync(due => due.SetProperty(d => d.ScheduledOn, today));
        Assert.Equal(
            "Autumn range launch",
            Assert.Single(Assert.Single((await home.ReadTodayAsync(aoife.Id)).Visits).Campaigns).Name);
        var workingDays = new RepWorkingDayStore(db, new RepStore(db));
        Assert.Single((await new PlannerStore(db, new LocationSetupStore(db), workingDays, calendar)
            .ReadAsync(aoife.Id, null)).Locations);
        Assert.Empty((await new CycleEndStore(db, TimeProvider.System).ReadAsync(aoife.Id)).Waiting);

        // A manager extends all of it, and cancels all but one visit.
        db.ChangeTracker.Clear();
        var changes = new CampaignChangeStore(db, TimeProvider.System);
        Assert.Equal(
            new ExtendCampaignResult(ExtendCampaignStatus.Extended, shops.Length),
            await changes.ExtendAsync(first.Id.Value, today.AddDays(14), today.AddDays(21)));
        Assert.Equal(
            new CancelledVisits(shops.Length - 1, 0),
            await changes.CancelAsync(first.Id.Value, [.. details.Visits.Skip(1).Select(visit => visit.Id)], "manager"));
        Assert.Equal(
            (today.AddDays(21), new CampaignProgress(1, 0, 0, 0, shops.Length - 1)),
            Assert.Single((await StoreOn(db).ListAsync(null)).Items) is var item ? (item.EndsOn, item.Progress) : default);

        // Copies of the call that completes the visit which is left. The others find the first one.
        CampaignVisit left = details.Visits[0];
        int accepted = await db.CampaignOutcomes.Where(outcome => outcome.CompletesVisit).Select(o => o.Id).SingleAsync();
        CallSubmission submission =
            new(Guid.NewGuid(), CallChannel.InPerson, null, [], []) { OutcomeIds = [accepted] };
        SaveCallResult[] saved = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await CallsOn(own).SaveAsync(left.Location.Id, colm.Id, submission);
        }));
        Assert.Equal(SaveCallStatus.Saved, saved[0].Status);
        Assert.All(saved, result => Assert.Equal(saved[0], result));
        CampaignVisit made = (await StoreOn(db).FindAsync(first.Id.Value))!.Visits.Single(visit => visit.Id == left.Id);
        Assert.Equal((VisitDueState.Done, accepted), (made.State, made.OutcomeId));
        Assert.False(Assert.Single((await CallsOn(db).ReadCampaignsAsync(left.Location.Id, colm.Id, [accepted]))!).IsWaiting);

        static CallStore CallsOn(OrderingDbContext context) =>
            new(context, CoverageOn(context), new RepProductStore(context, TimeProvider.System), TimeProvider.System);

        static CoverageStore CoverageOn(OrderingDbContext context) =>
            new(context, new GeographyStore(context), new RepStore(context), TimeProvider.System);

        static CampaignStore StoreOn(OrderingDbContext context) =>
            new(context, new ManagedAreaStore(context), new RepStore(context), TimeProvider.System);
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

    [Fact]
    public async Task Should_CreateAndCompleteOneVisit_When_CopiesOfAOneOffRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int shop = (await customers.AddLocationAsync(customer, "Murphy's", town)).Location!.Id;
        StaffMember colm = new("colm", "Colm", null);
        Assert.Equal(AssignStatus.Assigned, await CoverageOn(db).AssignAsync(
            new PlaceKey(CoverageLevel.Location, shop), colm, "manager", [new ExpectedMove(null, 1)]));
        DateOnly today = new BusinessCalendar(TimeProvider.System).Today;
        db.VisitDues.Add(new VisitDue
        {
            LocationId = shop, StartsOn = today.AddDays(-2), EndsOn = today.AddDays(4), State = VisitDueState.Open
        });
        await db.SaveChangesAsync();
        var entry = new OneOffEntry(
            Guid.NewGuid(), colm, colm.Id, today, today.AddDays(10), "Range order closes", 1, today.AddDays(2), 45);

        CreateOneOffResult[] created = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await OneOffsOn(own).CreateAsync(shop, entry, "manager");
        }));

        Assert.Equal(CreateOneOffStatus.Created, created[0].Status);
        Assert.All(created, result => Assert.Equal(created[0], result));
        int id = created[0].Id!.Value;

        // Every page that lists visits reads both from SQL Server, and the rep plans them apart.
        var calendar = new BusinessCalendar(TimeProvider.System);
        var home = new RepHomeStore(db, calendar);
        Assert.Equal([null, id], (await home.ReadUpcomingAsync(colm.Id)).Select(visit => visit.Due.OneOff?.Id));
        Assert.Equal(2, (await OneOffsOn(db).ReadFormAsync(shop))!.VisitsDue.Count);
        var schedule = new VisitScheduleStore(db, CoverageOn(db), TimeProvider.System);
        foreach (int? oneOffId in new int?[] { null, id })
            Assert.Equal(
                ScheduleVisitStatus.Saved,
                (await schedule.SetDayAsync(shop, colm.Id, null, today, isLateConfirmed: false, oneOffId)).Status);
        Assert.Equal(1, (await schedule.MoveInSequenceAsync(
            new VisitStop(shop, id), colm.Id, today, new VisitStop(shop)))!.Number);
        Assert.Equal([id, null], (await home.ReadTodayAsync(colm.Id)).Visits.Select(visit => visit.Due.OneOff?.Id));
        var workingDays = new RepWorkingDayStore(db, new RepStore(db));
        Assert.Equal(2, (await new PlannerStore(db, new LocationSetupStore(db), workingDays, calendar)
            .ReadAsync(colm.Id, null)).Locations.Count);
        Assert.Empty((await new CycleEndStore(db, TimeProvider.System).ReadAsync(colm.Id)).Waiting);

        // Two devices record a call for it. Only one of them made the visit.
        SaveCallResult[] calls = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await new CallStore(
                    own, CoverageOn(own), new RepProductStore(own, TimeProvider.System), TimeProvider.System)
                .SaveAsync(shop, colm.Id, new CallSubmission(Guid.NewGuid(), CallChannel.InPerson, "Pitched", [], [])
                {
                    OneOffVisitId = id
                });
        }));
        Assert.Equal([SaveCallStatus.Saved, SaveCallStatus.VisitChanged], calls.Select(call => call.Status).Order());
        Assert.Equal(
            [VisitDueState.Open, VisitDueState.Done],
            await db.VisitDues.AsNoTracking().OrderBy(due => due.IsOneOff).Select(due => due.State).ToListAsync());

        static OneOffStore OneOffsOn(OrderingDbContext context) => new(
            context, new RepStore(context), new LocationSetupStore(context),
            new VisitDueStore(context, TimeProvider.System), TimeProvider.System);

        static CoverageStore CoverageOn(OrderingDbContext context) =>
            new(context, new GeographyStore(context), new RepStore(context), TimeProvider.System);
    }

    [Fact]
    public async Task Should_ReadEachRepsOwnDay_When_SubjectIdsDifferOnlyByCase()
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
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (string rep in new[] { "rep-a", "REP-A" })
        {
            // EF Core tracks keys without regard to case, so each rep needs a context of their own.
            await using OrderingDbContext own = CreateContext();
            await new RepStore(own).SaveAsync(new StaffMember(rep, rep, null));
            var call = new Call
            {
                SubmissionId = Guid.NewGuid(),
                LocationId = location, RepId = rep, Channel = CallChannel.InPerson, CapturedAtUtc = now
            };
            own.LocationOrders.Add(new LocationOrder
            {
                LocationId = location, RepId = rep, Call = call, State = LocationOrderState.Draft, CapturedAtUtc = now
            });
            await own.SaveChangesAsync();
        }

        LocationOrder expected = await db.LocationOrders.AsNoTracking().SingleAsync(order => order.RepId == "rep-a");

        RepDay day = await new RepHomeStore(db, new BusinessCalendar(TimeProvider.System)).ReadTodayAsync("rep-a");

        RecordedActivity activity = Assert.Single(day.Activities);
        Assert.Equal(CallChannel.InPerson, activity.Channel);
        Assert.Equal([new RecordedOrder(expected.Id, LocationOrderState.Draft)], activity.Orders);
    }

    [Fact]
    public async Task Should_RecordTheCallOnce_When_CopiesOfItRace()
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
        Assert.Equal(AssignStatus.Assigned, await CoverageOn(db).AssignAsync(
            new PlaceKey(CoverageLevel.County, county),
            new StaffMember("rep-a", "Colm", null),
            "manager",
            [new ExpectedMove(null, 1)]));
        await new CatalogStore(db, TimeProvider.System).TryAddAsync("PLA-1", "Fabric Plasters", 2m);
        RepProduct product = Assert.Single(
            (await new RepProductStore(db, TimeProvider.System).SearchAsync("rep-a", "pla-1 PLASTERS")).Items);
        var submission = new CallSubmission(
            Guid.NewGuid(), CallChannel.Phone, "New range", [new StockEntry(product.Id, null, true)],
            [new OrderEntry(product.Id, 4)]);

        SaveCallResult[] results = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await new CallStore(own, CoverageOn(own), new RepProductStore(own, TimeProvider.System), TimeProvider.System)
                .SaveAsync(location, "rep-a", submission);
        }));

        Call call = await db.Calls.AsNoTracking().Include(c => c.StockLines)
            .Include(c => c.Orders).ThenInclude(order => order.Lines).SingleAsync();
        Assert.All(results, result => Assert.Equal(new SaveCallResult(SaveCallStatus.Saved, call.Id), result));
        Assert.Equal(product.Id, Assert.Single(call.StockLines).ProductId);
        Assert.Equal(4, Assert.Single(Assert.Single(call.Orders).Lines).Quantity);

        // Changing a draft and submitting it at the same moment must not submit a line that nobody reviewed.
        int draft = Assert.Single(call.Orders).Id;
        ReviewedLine[] reviewed = [new(product.Id, 4, 2m)];
        DraftOrderResult[] changes = await Task.WhenAll(Enumerable.Range(0, 8).Select(async i =>
        {
            await using OrderingDbContext own = CreateContext();
            DraftOrderStore orders = StoreOn(own);
            return i % 2 == 0
                ? await orders.SubmitAsync(location, "rep-a", draft, reviewed)
                : await orders.SetLineAsync(new SetLineRequest(location, "rep-a", draft, new OrderEntry(product.Id, 9)));
        }));
        LocationOrder settled = await db.LocationOrders.AsNoTracking().Include(order => order.Lines).SingleAsync();
        LocationOrderLine only = Assert.Single(settled.Lines);
        Assert.Equal(
            settled.State == LocationOrderState.Pending ? (4, 2m) : (9, (decimal?)null), (only.Quantity, only.UnitPrice));
        Assert.All(changes, change => Assert.Contains(
            change.Status, new[] { DraftOrderStatus.Done, DraftOrderStatus.Closed, DraftOrderStatus.Changed }));

        // A cancelled order never takes an edit that arrives with the cancellation, and a deleted one is gone.
        int pending = (await StoreOn(db).StartAsync(location, "rep-a", Guid.NewGuid(), new OrderEntry(product.Id, 4)))
            .OrderId!.Value;
        await StoreOn(db).SubmitAsync(location, "rep-a", pending, reviewed);
        DraftOrderResult[] endings = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            await using OrderingDbContext own = CreateContext();
            return i % 2 == 0
                ? await StoreOn(own).CancelAsync(location, "rep-a", pending)
                : await StoreOn(own).SetLineAsync(
                    new SetLineRequest(location, "rep-a", pending, new OrderEntry(product.Id, 10 + i), LocationOrderState.Pending));
        }));
        Assert.All(endings.Where((_, i) => i % 2 == 0), ending => Assert.Equal(DraftOrderStatus.Done, ending.Status));
        Assert.Equal(LocationOrderState.Cancelled,
            (await db.LocationOrders.AsNoTracking().SingleAsync(order => order.Id == pending)).State);
        int unwanted = (await StoreOn(db).StartAsync(location, "rep-a", Guid.NewGuid(), new OrderEntry(product.Id, 4)))
            .OrderId!.Value;
        await StoreOn(db).RemoveLineAsync(location, "rep-a", unwanted, product.Id);
        Assert.Equal(DraftOrderStatus.Done, (await StoreOn(db).DeleteAsync(location, "rep-a", unwanted)).Status);

        // Copies of the request that starts an order start one.
        Guid startId = Guid.NewGuid();
        DraftOrderResult[] starts = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            await using OrderingDbContext own = CreateContext();
            return await StoreOn(own).StartAsync(location, "rep-a", startId, new OrderEntry(product.Id, 1));
        }));
        Assert.Equal(DraftOrderStatus.Done, Assert.Single(starts.Distinct()).Status);
        Assert.NotNull((await StoreOn(db).ReadAsync(location, "rep-a", starts[0].OrderId)).Order);

        // What was saved reads back, with the state that each order settled in.
        var records = new SavedRecordStore(db, CoverageOn(db), new RepProductStore(db, TimeProvider.System), TestCutOff.FarAway());
        SavedCallRecord savedCall = (await records.ReadCallAsync(location, "rep-a", call.Id))!;
        Assert.Equal("New range", savedCall.PitchNotes);
        Assert.Equal([new RecordedOrder(draft, settled.State)], savedCall.Orders);
        Assert.Equal(new SavedProduct(product.Sku, product.Name), Assert.Single(savedCall.Stock).Product);
        SavedOrderRecord savedOrder = (await records.ReadOrderAsync(location, "rep-a", pending))!;
        Assert.Equal((LocationOrderState.Cancelled, null), (savedOrder.State, savedOrder.Call));
        Assert.Equal(2m, Assert.Single(savedOrder.Lines).UnitPrice);

        // The suggested list and the category filter use queries that only SQL Server can prove.
        db.LocationOrders.Add(new LocationOrder
        {
            LocationId = location,
            RepId = "rep-a",
            State = LocationOrderState.Accepted,
            CapturedAtUtc = DateTimeOffset.UtcNow,
            Lines = [new LocationOrderLine { ProductId = product.Id, Quantity = 3 }]
        });
        db.Calls.Add(new Call
        {
            SubmissionId = Guid.NewGuid(),
            LocationId = location,
            RepId = "rep-a",
            Channel = CallChannel.InPerson,
            CapturedAtUtc = DateTimeOffset.UtcNow,
            StockLines = [new CallStockLine { ProductId = product.Id, Count = 5, IsLow = false }]
        });
        await db.SaveChangesAsync();
        int category = (await new CategoryStore(db).AddAsync("First aid", null)).Category!.Id;
        await db.CatalogItems.ExecuteUpdateAsync(item => item.SetProperty(i => i.CategoryId, category));
        var products = new RepProductStore(db, TimeProvider.System);
        SuggestedStock suggested = (await new StockSuggestionStore(db, CoverageOn(db), products)
            .ReadAsync(location, "rep-a"))!;
        Assert.Equal(
            [new SuggestedProduct(product.Id, product.Sku, product.Name, true, 5, UnitOfMeasure.Each, false, true)], suggested.Items);
        Assert.Equal(category, Assert.Single(await products.ReadCategoriesAsync("rep-a")).Id);
        Assert.Equal([product], (await products.SearchAsync("rep-a", "plasters", category)).Items);

        // What a follow-up counts is the current reading, and the first call keeps what it said.
        var visit = new CallSubmission(
            Guid.NewGuid(), CallChannel.InPerson, "Visit", [new StockEntry(product.Id, null, false)], [])
        {
            CompetitorNotes =
            [
                new CompetitorNoteEntry("Cheaper", CompetitorNoteLink.Products, [product.Id], null),
                new CompetitorNoteEntry("New stand", CompetitorNoteLink.Category, [], category)
            ]
        };
        var calls = new CallStore(db, CoverageOn(db), new RepProductStore(db, TimeProvider.System), TimeProvider.System);
        int visited = (await calls.SaveAsync(location, "rep-a", visit)).CallId!.Value;
        var suggestions = new StockSuggestionStore(db, CoverageOn(db), new RepProductStore(db, TimeProvider.System));
        Assert.Single((await suggestions.ReadFollowUpAsync(location, "rep-a", visited))!.NotChecked);
        int added = (await calls.SaveAsync(location, "rep-a", new CallSubmission(
            Guid.NewGuid(), CallChannel.Phone, null, [new StockEntry(product.Id, 3, true)], [], visited))).CallId!.Value;
        Assert.Empty((await suggestions.ReadFollowUpAsync(location, "rep-a", added))!.NotChecked);
        Assert.Equal(3, Assert.Single((await suggestions.ReadAsync(location, "rep-a"))!.Items).LastCount);
        Assert.Equal(3, Assert.Single((await StoreOn(db).ReadAsync(location, "rep-a", null)).Order!.Low!.Items).Count);
        SavedCallRecord followedUp = (await records.ReadCallAsync(location, "rep-a", visited))!;
        Assert.Null(Assert.Single(followedUp.Stock).Count);
        Assert.Equal(added, Assert.Single(followedUp.FollowUps).Id);
        Assert.Equal(["Cheaper", "New stand"], followedUp.CompetitorNotes.Select(note => note.Text));
        Assert.Equal(product.Name, Assert.Single(followedUp.CompetitorNotes[0].Products)!.Name);
        Assert.Equal(["First aid"], followedUp.CompetitorNotes[1].CategoryPath);
        Assert.Equal(CorrectCallStatus.Corrected, await new CallCorrectionStore(db, new RepProductStore(db, TimeProvider.System)).CorrectAsync(
            location, "rep-a", visited, new CallCorrection(0, CallChannel.InPerson, "Visit", [])
            {
                CompetitorNotes = [new CompetitorNoteText(2, "Bigger stand")]
            }));
        Assert.Equal("Bigger stand", (await db.CompetitorNotes.AsNoTracking().SingleAsync()).Text);

        // One of several different corrections is saved whole, and the others are told.
        CorrectCallStatus[] corrections = await Task.WhenAll(Enumerable.Range(0, 8).Select(async i =>
        {
            await using OrderingDbContext own = CreateContext();
            return await new CallCorrectionStore(own, new RepProductStore(own, TimeProvider.System)).CorrectAsync(
                location,
                "rep-a",
                call.Id,
                new CallCorrection(0, CallChannel.Phone, $"Range {i}", i % 2 == 0 ? [] : [new StockEntry(product.Id, i, true)]));
        }));
        int winner = Assert.Single(Enumerable.Range(0, 8), i => corrections[i] == CorrectCallStatus.Corrected);
        Assert.Equal(7, corrections.Count(status => status == CorrectCallStatus.Changed));
        Call corrected = await db.Calls.AsNoTracking().Include(c => c.StockLines)
            .SingleAsync(c => c.Id == call.Id);
        Assert.Equal(($"Range {winner}", 1), (corrected.PitchNotes, corrected.Revision));
        Assert.Equal(winner % 2 == 0 ? [] : [winner], corrected.StockLines.Select(line => line.Count!.Value));

        static DraftOrderStore StoreOn(OrderingDbContext context) =>
            new(context, CoverageOn(context), new RepProductStore(context, TimeProvider.System), TestCutOff.FarAway(), TimeProvider.System);

        static CoverageStore CoverageOn(OrderingDbContext context) =>
            new(context, new GeographyStore(context), new RepStore(context), TimeProvider.System);
    }

    [Fact]
    public async Task Should_FindOwnedLocationsWithinASecond_When_TheRepHasOverFiveHundred()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int rathdrum = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        int arklow = (await geography.AddAsync("Arklow", region, county)).Place!.Id;
        int customer = (await new CustomerStore(db).AddAsync("Murphy Group"))!.Id;
        const int perTown = 3000;
        db.Locations.AddRange(new[] { rathdrum, arklow }.SelectMany(town => Enumerable.Range(0, perTown).Select(i =>
            new Location
            {
                CustomerId = customer, TownId = town, Name = $"Murphy's {i:D4}", NormalizedName = $"MURPHY'S {i:D4}"
            })));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var coverage = new CoverageStore(db, geography, new RepStore(db), TimeProvider.System);
        await AssignAsync(new PlaceKey(CoverageLevel.County, county), "rep-a", new ExpectedMove(null, 2 * perTown));
        await AssignAsync(new PlaceKey(CoverageLevel.Town, arklow), "rep-b", new ExpectedMove("rep-a", perTown));
        var store = new RepLocationStore(
            db,
            coverage,
            new LocationPositionStore(db, coverage, TimeProvider.System),
            new TemporaryClosureStore(db, coverage, TimeProvider.System),
            new RepProductStore(db, TimeProvider.System),
            new ChainStore(
                db, coverage, new RepProductStore(db, TimeProvider.System), new BusinessCalendar(TimeProvider.System)),
            new BusinessCalendar(TimeProvider.System));

        // The first search also prepares the query, which later searches do not.
        await store.SearchAsync("rep-a", "murphy 0000", null);
        long started = TimeProvider.System.GetTimestamp();
        RepLocationMatches found = (await store.SearchAsync("rep-a", "murphy’s 2999", null))!;
        RepLocationMatches everything = (await store.SearchAsync("rep-a", null, null))!;
        TimeSpan elapsed = TimeProvider.System.GetElapsedTime(started);

        Assert.Equal("Rathdrum", Assert.Single(found.Items).Town);
        Assert.Equal(CursorPagination.DefaultPageLimit, everything.Items.Count);
        Assert.NotNull(everything.Next);
        Assert.Empty((await store.SearchAsync("rep-a", "arklow", null))!.Items);
        Assert.Empty((await store.SearchAsync("REP-A", null, null))!.Items);
        Assert.Empty((await store.SearchAsync("rep-a", "%", null))!.Items);
        Assert.InRange(elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(1));

        RepLocation hub = (await store.FindAsync(found.Items[0].Id, "rep-a"))!;
        Assert.True(hub.IsAssigned);
        Assert.Empty(hub.Recent);
        Assert.Null(hub.Chain);
        Assert.Null(await store.FindAsync(hub.Location.Id, "rep-b"));

        // The same location with a chain of 200 branches in the other rep's town, and one in its own.
        int master = hub.Location.Id;
        await db.Locations.Where(l => l.Id != master && (l.NormalizedName == "MURPHY'S 0000"
                ? l.TownId == rathdrum
                : l.TownId == arklow && string.Compare(l.NormalizedName, "MURPHY'S 0201") < 0))
            .ExecuteUpdateAsync(l => l.SetProperty(x => x.MasterLocationId, master));
        var range = new ProductRange { Name = "Everyday", NormalizedName = "EVERYDAY" };
        db.AddRange(
            new AgreedRange { MasterLocationId = master, RangeId = 0, Range = range, AgreedAtUtc = FixedUtcNow },
            new RangeProposal
            {
                CallId = 0,
                Call = new Call
                {
                    SubmissionId = Guid.NewGuid(), LocationId = master, RepId = "rep-a",
                    Channel = CallChannel.InPerson, CapturedAtUtc = FixedUtcNow
                },
                Changes = [new ProposedRangeChange { RangeId = 0, Range = range, Kind = RangeChangeKind.Remove }]
            });
        await db.SaveChangesAsync();
        Chain chain = (await store.FindAsync(master, "rep-a"))!.Chain!;
        Assert.Equal(201, chain.Branches.Count);
        Assert.Equal(1, chain.Branches.Count(branch => branch.CanOpen && branch.IsReaders));
        Assert.Equal("Everyday", Assert.Single(chain.AgreedRanges).Name);
        Assert.Equal(["Everyday"], Assert.Single(chain.Proposals).Remove);

        // A specialist finds what they are attached to as fast. Their scopes overlap, and one has every kind of condition.
        var brand = new Brand { Name = "SunCo", NormalizedName = "SUNCO" };
        var profile = new LocationProfile { Name = "Large", NormalizedName = "LARGE" };
        db.AddRange(brand, profile);
        await db.SaveChangesAsync();
        db.LocationProfileLinks.Add(
            new LocationProfileLink { LocationId = hub.Location.Id, ProfileId = profile.Id });
        await db.SaveChangesAsync();
        var specialists = new SpecialistStore(
            db, new RepStore(db), new RepProductStore(db, TimeProvider.System), TimeProvider.System);
        ScopeGroupEntry[] entries =
        [
            new("murphy group", new PlaceKey(CoverageLevel.County, county), "rathdrum", brand.Id, [profile.Id]),
            new(null, new PlaceKey(CoverageLevel.Region, region), null, null, [])
        ];
        (IReadOnlyList<ScopeGroup> groups, IReadOnlyList<ScopeProblem> problems) =
            await specialists.ResolveAsync(entries);
        Assert.Empty(problems);
        Assert.Equal(2 * perTown, (await specialists.PreviewAsync("rep-b", groups)).Locations);
        Assert.Equal(1, (await specialists.PreviewAsync("rep-b", [groups[0]])).Locations);

        // Managers who send the same scope at once make one assignment.
        int[] saved = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new SpecialistStore(
                    own, new RepStore(own), new RepProductStore(own, TimeProvider.System), TimeProvider.System)
                .AssignAsync(new StaffMember("rep-b", "rep-b", null), groups, "manager");
        }));
        Assert.Single(saved.Distinct());
        Assert.Equal(2 * perTown, (await specialists.FindAsync(saved[0]))!.Matching);

        await store.SearchAsync("rep-b", "murphy 0000", null);
        started = TimeProvider.System.GetTimestamp();
        RepLocationMatches attached = (await store.SearchAsync("rep-b", "murphy’s 2999", null))!;
        Assert.NotNull((await store.SearchAsync("rep-b", null, null))!.Next);
        elapsed = TimeProvider.System.GetElapsedTime(started);
        Assert.Equal(
            [("Arklow", false), ("Rathdrum", true)], attached.Items.Select(item => (item.Town, item.IsSpecialist)));
        Assert.InRange(elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(1));
        Assert.Equal("rep-a", (await store.FindAsync(hub.Location.Id, "rep-b"))!.Specialist!.PrimaryRep);
        Assert.Null(await store.FindAsync(hub.Location.Id, "REP-B"));

        async Task AssignAsync(PlaceKey place, string repId, ExpectedMove move) => Assert.Equal(
            AssignStatus.Assigned,
            await coverage.AssignAsync(place, new StaffMember(repId, repId, null), "manager", [move]));
    }

    [Fact]
    public async Task Should_SeekRepAssignmentsAndBoundReads_When_OtherTerritoriesAreLarge()
    {
        await MigrateAsync();
        await using (OrderingDbContext seed = CreateContext())
        {
            var geography = new GeographyStore(seed);
            int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
            int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
            int rathdrum = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
            int arklow = (await geography.AddAsync("Arklow", region, county)).Place!.Id;
            int customer = (await new CustomerStore(seed).AddAsync("Murphy Group"))!.Id;

            seed.Locations.AddRange(Enumerable.Range(0, 60).Select(i => new Location
            {
                CustomerId = customer, TownId = rathdrum, Name = $"Rathdrum {i:D3}", NormalizedName = $"RATHDRUM {i:D3}"
            }));
            seed.Locations.AddRange(Enumerable.Range(0, 100).Select(i => new Location
            {
                CustomerId = customer, TownId = arklow, Name = $"Arklow {i:D3}", NormalizedName = $"ARKLOW {i:D3}"
            }));
            await seed.SaveChangesAsync();

            int overriddenOut = await seed.Locations.AsNoTracking()
                .Where(l => l.TownId == rathdrum && l.NormalizedName == "RATHDRUM 000")
                .Select(l => l.Id)
                .SingleAsync();
            int overriddenIn = await seed.Locations.AsNoTracking()
                .Where(l => l.TownId == arklow && l.NormalizedName == "ARKLOW 000")
                .Select(l => l.Id)
                .SingleAsync();
            seed.ChangeTracker.Clear();

            var coverage = new CoverageStore(seed, geography, new RepStore(seed), TimeProvider.System);
            await AssignOnAsync(coverage, new PlaceKey(CoverageLevel.County, county), "rep-a", new ExpectedMove(null, 160));
            await AssignOnAsync(coverage, new PlaceKey(CoverageLevel.Town, arklow), "rep-b", new ExpectedMove("rep-a", 100));
            await AssignOnAsync(
                coverage, new PlaceKey(CoverageLevel.Location, overriddenOut), "rep-b", new ExpectedMove("rep-a", 1));
            await AssignOnAsync(
                coverage, new PlaceKey(CoverageLevel.Location, overriddenIn), "rep-a", new ExpectedMove("rep-b", 1));

            // Seed 10,000 unrelated locations across 20 other towns and reps.
            await seed.Database.ExecuteSqlRawAsync("""
                INSERT INTO Regions (Name, NormalizedName) VALUES ('Munster', 'MUNSTER');
                DECLARE @otherRegion int = SCOPE_IDENTITY();

                INSERT INTO Counties (RegionId, Name, NormalizedName)
                SELECT @otherRegion, CONCAT('County ', value), CONCAT('COUNTY ', value)
                FROM GENERATE_SERIES(1, 10);

                INSERT INTO Towns (CountyId, Name, NormalizedName)
                SELECT c.Id, CONCAT('Town ', c.Id, '-', g.value), CONCAT('TOWN ', c.Id, '-', g.value)
                FROM Counties c
                CROSS JOIN GENERATE_SERIES(1, 2) g
                WHERE c.RegionId = @otherRegion;

                DECLARE @customerId int = (SELECT TOP 1 Id FROM Customers);
                INSERT INTO Locations (CustomerId, TownId, Name, NormalizedName)
                SELECT @customerId, t.Id, CONCAT('Other ', t.Id, '-', g.value), CONCAT('OTHER ', t.Id, '-', g.value)
                FROM Towns t
                JOIN Counties c ON c.Id = t.CountyId
                CROSS JOIN GENERATE_SERIES(1, 500) g
                WHERE c.RegionId = @otherRegion;

                INSERT INTO Reps (Id, Name)
                SELECT CONCAT('other-rep-', value), CONCAT('Other Rep ', value)
                FROM GENERATE_SERIES(1, 20);

                WITH OtherTowns AS (
                    SELECT t.Id, ROW_NUMBER() OVER (ORDER BY t.Id) AS RowNum
                    FROM Towns t
                    JOIN Counties c ON c.Id = t.CountyId
                    WHERE c.RegionId = @otherRegion
                )
                INSERT INTO TerritoryAssignments (TownId, RepId, AssignedById, AssignedAtUtc)
                SELECT Id, CONCAT('other-rep-', RowNum), 'manager', '2026-01-01'
                FROM OtherTowns;

                WITH OtherLocations AS (
                    SELECT TOP (1000) l.Id, ROW_NUMBER() OVER (ORDER BY l.Id) AS RowNum
                    FROM Locations l
                    JOIN Towns t ON t.Id = l.TownId
                    JOIN Counties c ON c.Id = t.CountyId
                    WHERE c.RegionId = @otherRegion
                )
                INSERT INTO TerritoryAssignments (LocationId, RepId, AssignedById, AssignedAtUtc, EndedAtUtc)
                SELECT Id, CONCAT('other-rep-', (RowNum % 20) + 1), 'manager', '2025-01-01',
                       CASE WHEN RowNum <= 500 THEN '2025-06-01' ELSE NULL END
                FROM OtherLocations;

                UPDATE STATISTICS Regions WITH FULLSCAN;
                UPDATE STATISTICS Counties WITH FULLSCAN;
                UPDATE STATISTICS Towns WITH FULLSCAN;
                UPDATE STATISTICS Customers WITH FULLSCAN;
                UPDATE STATISTICS Locations WITH FULLSCAN;
                UPDATE STATISTICS TerritoryAssignments WITH FULLSCAN;
                """);
        }

        var capture = new ListQuerySqlCaptureInterceptor();
        await using var db = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString)
            .AddInterceptors(capture)
            .Options);
        var queryCoverage = new CoverageStore(db, new GeographyStore(db), new RepStore(db), TimeProvider.System);
        var store = new RepLocationStore(
            db,
            queryCoverage,
            new LocationPositionStore(db, queryCoverage, TimeProvider.System),
            new TemporaryClosureStore(db, queryCoverage, TimeProvider.System),
            new RepProductStore(db, TimeProvider.System),
            new ChainStore(
                db, queryCoverage, new RepProductStore(db, TimeProvider.System), new BusinessCalendar(TimeProvider.System)),
            new BusinessCalendar(TimeProvider.System));

        RepLocationMatches first = (await store.SearchAsync("rep-a", null, null))!;
        RepLocationMatches second = (await store.SearchAsync("rep-a", null, first.Next))!;

        RepLocationMatch[] all = [.. first.Items, .. second.Items];
        Assert.Equal(60, all.Length);
        Assert.Equal(60, all.DistinctBy(match => match.Id).Count());
        Assert.Null(second.Next);
        Assert.Contains(all, match => match.Name == "Arklow 000");
        Assert.DoesNotContain(all, match => match.Name == "Rathdrum 000");

        var searchCommands = capture.Commands
            .Where(command => command.Sql.Contains("TerritoryAssignments", StringComparison.Ordinal))
            .ToArray();
        var pageCommands = searchCommands
            .Where(command => command.Sql.Contains("ORDER BY", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.Equal(2, pageCommands.Length);

        foreach ((string sql, IReadOnlyList<(string Name, object? Value)> parameters) in searchCommands)
        {
            long locationReads = await SqlServerQueryDiagnostics.MeasureLogicalReadsAsync(
                _connectionString, sql, parameters, "Locations");
            XDocument plan = await SqlServerQueryDiagnostics.CapturePlanAsync(_connectionString, sql, parameters);

            string[] accesses = plan.Descendants(SqlServerQueryDiagnostics.ShowPlanNs + "IndexScan")
                .Select(access =>
                {
                    string? idx = access.Element(SqlServerQueryDiagnostics.ShowPlanNs + "Object")?.Attribute("Index")?.Value;
                    bool isSeek = access.Element(SqlServerQueryDiagnostics.ShowPlanNs + "SeekPredicates") is not null;
                    return $"{(isSeek ? "Seek" : "Scan")}:{idx}";
                })
                .ToArray();

            if (sql.Contains("ORDER BY", StringComparison.OrdinalIgnoreCase))
            {
                Assert.True(plan.SeeksIndex("IX_TerritoryAssignments_RepId"),
                    $"Expected seek on IX_TerritoryAssignments_RepId (Locations reads={locationReads}, accesses=[{string.Join(", ", accesses)}]) for:\n{sql}");
            }

            bool scansLocations = plan.Descendants(SqlServerQueryDiagnostics.ShowPlanNs + "IndexScan").Any(access =>
                access.Element(SqlServerQueryDiagnostics.ShowPlanNs + "SeekPredicates") is null &&
                access.Element(SqlServerQueryDiagnostics.ShowPlanNs + "Object")?.Attribute("Table")?.Value == "[Locations]");
            Assert.False(scansLocations, $"Expected no scan of Locations, but read {locationReads} pages for:\n{sql}");
            Assert.InRange(locationReads, 1, 200);
        }

        static async Task AssignOnAsync(CoverageStore coverage, PlaceKey place, string repId, ExpectedMove move) =>
            Assert.Equal(
                AssignStatus.Assigned,
                await coverage.AssignAsync(place, new StaffMember(repId, repId, null), "manager", [move]));
    }

    [Theory]
    [InlineData("catalog", "IX_CatalogItems_Sku")]
    [InlineData("own orders", "IX_Orders_CustomerSubjectId_CreatedAtUtc_Sequence")]
    [InlineData("all orders", "IX_Orders_CreatedAtUtc_Sequence")]
    public async Task Should_ReadEachPageFromOneIndex_When_ListsAreLarge(string list, string index)
    {
        await MigrateAsync();
        var capture = new ListQuerySqlCaptureInterceptor();
        await using var db = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString)
            .AddInterceptors(capture)
            .Options);
        await using (OrderingDbContext seed = CreateContext())
            await SeedLargeListsAsync(seed);

        Func<string?, Task<string?>> readPage = list == "catalog"
            ? async cursor => (await new CatalogStore(db, TimeProvider.System).ListAsync(CatalogStore.MaxPageLimit, cursor)).NextCursor
            : async cursor => (await new OrderStore(db, TimeProvider.System).ListForUserAsync(
                "customer-7", includeAll: list == "all orders", OrderStore.MaxPageLimit, cursor)).NextCursor;
        await readPage(await readPage(null));

        // Each catalog page has items in run-out. Two more queries look up the links to what replaces them, and then
        // the replacements themselves.
        int perPage = list == "catalog" ? 3 : 1;
        Assert.Equal(2 * perPage, capture.Commands.Count);
        foreach ((string sql, IReadOnlyList<(string Name, object? Value)> parameters) in
                 capture.Commands.Where((_, i) => i % perPage != 0))
        {
            long reads = await SqlServerQueryDiagnostics.MeasureLogicalReadsAsync(_connectionString, sql, parameters);
            Assert.True(reads is >= 1 and <= 100, $"Read {reads} pages for:\n{sql}");
        }

        var pages = capture.Commands.Where((_, i) => i % perPage == 0).ToList();
        foreach ((string sql, IReadOnlyList<(string Name, object? Value)> parameters) in pages)
        {
            long reads = await SqlServerQueryDiagnostics.MeasureLogicalReadsAsync(_connectionString, sql, parameters);
            XDocument plan = await SqlServerQueryDiagnostics.CapturePlanAsync(_connectionString, sql, parameters);
            string?[] indexes = plan.Descendants(SqlServerQueryDiagnostics.ShowPlanNs + "IndexScan")
                .Select(access => access.Element(SqlServerQueryDiagnostics.ShowPlanNs + "Object")?.Attribute("Index")?.Value)
                .ToArray();

            // Whether an item can be ordered depends on its ranges and, in run-out, on what was ordered of it. Those are
            // looked up one item at a time.
            if (list == "catalog")
            {
                indexes = [.. indexes.Where(used => used is not (
                    "[IX_RangeProducts_ProductId]" or "[PK_ProductRanges]" or "[PK_CatalogItems]" or
                    "[IX_LocationOrderLines_ProductId]" or "[PK_LocationOrders]" or
                    "[IX_LocationOrders_State_SubmittedAtUtc]" or
                    "[IX_Orders_CatalogItemId_CreatedAtUtc]"))];
                Assert.InRange(reads, 1, 1000);
            }

            Assert.True(indexes is [string only] && only == $"[{index}]",
                $"Expected only {index}, but {string.Join(" and ", indexes)} read {reads} pages for:\n{sql}");
        }
    }

    [Fact]
    public async Task Should_CountAvailableProductsInOneQuery_When_RangesAreLarge()
    {
        await MigrateAsync();
        var capture = new ListQuerySqlCaptureInterceptor();
        await using var db = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString)
            .AddInterceptors(capture)
            .Options);
        await using (OrderingDbContext seed = CreateContext())
            await SeedLargeListsAsync(seed);
        var ranges = new ProductRangeStore(db);

        IReadOnlyList<RangeAvailability> active = await ranges.ListAsync(), archived = await ranges.ListAsync(archived: true);
        Assert.Equal(2, capture.Commands.Count);

        // Every range has the same 3,500 products. Of those, 50 are temporarily unavailable, and those in run-out have
        // some left or none.
        int available = await db.OrderableItems()
            .CountAsync(item => db.RangeProducts.Any(link => link.ProductId == item.Id));
        Assert.InRange(available, 1, 3450);
        Assert.Equal(["Range 1", "Range 3"], active.Select(listed => listed.Range.Name));
        Assert.Equal(["Range 2", "Range 4"], archived.Select(listed => listed.Range.Name));
        Assert.All(active.Concat(archived), listed =>
            Assert.Equal((3500, available), (listed.Range.ProductCount, listed.Available)));

        // Each product of the two ranges in a list is looked up by itself, in a few pages.
        foreach ((string sql, IReadOnlyList<(string Name, object? Value)> parameters) in capture.Commands.Take(2))
        {
            long reads = await SqlServerQueryDiagnostics.MeasureLogicalReadsAsync(_connectionString, sql, parameters);
            Assert.True(reads is >= 1 and <= 5 * 7000, $"Read {reads} pages for:\n{sql}");
        }
    }

    private static async Task SeedLargeListsAsync(OrderingDbContext db)
    {
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        await customers.AddLocationAsync(customer, "Murphy's Rathdrum", town);
        await new RepStore(db).SaveAsync(new StaffMember("rep-a", "Colm", null));
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO CatalogItems (Id, Sku, Name, UnitPrice)
            SELECT NEWID(), CONCAT('SKU-', FORMAT(value, '00000')), CONCAT('Item number ', value), 9.99
            FROM GENERATE_SERIES(1, 5000);

            INSERT INTO Orders (Id, CustomerSubjectId, CatalogItemId, ItemName, Quantity, UnitPrice, TotalPrice, CreatedAtUtc)
            SELECT NEWID(), CONCAT('customer-', value % 20), NEWID(), CONCAT('Item number ', value), 2, 9.99, 19.98,
                   DATEADD(SECOND, value, '2026-01-01')
            FROM GENERATE_SERIES(1, 20000);

            INSERT INTO ProductRanges (Name, NormalizedName, IsArchived)
            SELECT CONCAT('Range ', value), CONCAT('RANGE ', value), IIF(value % 2 = 0, 1, 0) FROM GENERATE_SERIES(1, 4);

            INSERT INTO RangeProducts (RangeId, ProductId)
            SELECT r.Id, i.Id FROM ProductRanges r CROSS JOIN CatalogItems i WHERE i.Sku LIKE '%[0-6]';

            INSERT INTO ProductReplacements (ProductId, ReplacementId)
            SELECT old.Id, new.Id FROM CatalogItems old JOIN CatalogItems new
                ON new.Sku = CONCAT('SKU-', FORMAT(TRY_CAST(RIGHT(old.Sku, 5) AS int) + 1, '00000'))
            WHERE LEN(old.Sku) = 9;

            UPDATE Orders SET CatalogItemId = item.Id
            FROM Orders JOIN CatalogItems item ON item.Sku = CONCAT('SKU-', FORMAT(Orders.Sequence % 5000 + 1, '00000'));

            INSERT INTO LocationOrders (LocationId, RepId, State, CapturedAtUtc, SubmittedAtUtc, Despatched, Revision)
            SELECT (SELECT Id FROM Locations), 'rep-a', 2 + value % 3, '2026-01-01', '2026-01-01', 0, 1
            FROM GENERATE_SERIES(1, 5000);

            INSERT INTO LocationOrderLines (OrderId, ProductId, Quantity, Unit)
            SELECT o.Id, i.Id, 2, 0
            FROM LocationOrders o JOIN CatalogItems i ON CAST(RIGHT(i.Sku, 5) AS int) % 500 = o.Id % 500;

            UPDATE CatalogItems SET MarkedAs = 3, RunOutQuantity = 1000, RunOutSinceUtc = '2026-01-01' WHERE Sku LIKE '%50';

            UPDATE CatalogItems SET MarkedAs = 4, ExpectedBack = '2099-01-01' WHERE Sku LIKE '%60';

            UPDATE STATISTICS CatalogItems WITH FULLSCAN;
            UPDATE STATISTICS RangeProducts WITH FULLSCAN;
            UPDATE STATISTICS LocationOrders WITH FULLSCAN;
            UPDATE STATISTICS LocationOrderLines WITH FULLSCAN;
            UPDATE STATISTICS Orders WITH FULLSCAN;
            """);
    }

    [Fact]
    public async Task Should_SeekCoveringLocationHistoryIndexes_When_LocationHistoryIsLarge()
    {
        await MigrateAsync();
        (int locationId, int draftOrderId) = await SeedLargeLocationHistoryAsync();

        var capture = new ListQuerySqlCaptureInterceptor();
        await using var db = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString)
            .AddInterceptors(capture)
            .Options);
        var coverage = new CoverageStore(db, new GeographyStore(db), new RepStore(db), TimeProvider.System);
        var products = new RepProductStore(db, TimeProvider.System);

        // 1 & 2: RepLocationStore.ReadRecentAsync (top-10 Calls and top-10 standalone LocationOrders).
        capture.Commands.Clear();
        var positions = new LocationPositionStore(db, coverage, TimeProvider.System);
        var closures = new TemporaryClosureStore(db, coverage, TimeProvider.System);
        var calendar = new BusinessCalendar(TimeProvider.System);
        var chains = new ChainStore(db, coverage, products, calendar);
        RepLocation? repLocation = await new RepLocationStore(
                db, coverage, positions, closures, products, chains, calendar)
            .FindAsync(locationId, "rep-a");
        Assert.NotNull(repLocation);
        Assert.Equal(RepLocationStore.RecentLimit, repLocation.Recent.Count);

        var recentCallsCommand = Assert.Single(capture.Commands, command =>
            command.Sql.Contains("FROM [Calls]", StringComparison.OrdinalIgnoreCase) &&
            !command.Sql.Contains("FROM [LocationOrders]", StringComparison.OrdinalIgnoreCase) &&
            command.Sql.Contains("ORDER BY", StringComparison.OrdinalIgnoreCase));
        await AssertCoveringIndexSeekAsync(
            "RepLocationStore recent calls",
            recentCallsCommand,
            table: "Calls",
            index: "IX_Calls_LocationId_CapturedAtUtc_Id",
            maxTableLogicalReads: 30);

        var standaloneOrdersCommand = Assert.Single(capture.Commands, command =>
            command.Sql.Contains("FROM [LocationOrders]", StringComparison.OrdinalIgnoreCase) &&
            command.Sql.Contains("[CallId] IS NULL", StringComparison.OrdinalIgnoreCase));
        await AssertCoveringIndexSeekAsync(
            "RepLocationStore standalone orders",
            standaloneOrdersCommand,
            table: "LocationOrders",
            index: "IX_LocationOrders_LocationId_CapturedAtUtc_Id",
            maxTableLogicalReads: 30);

        // 3 & 4: StockSuggestionStore.ReadAsync (last stock check + follow-ups query, and top-3 accepted orders).
        capture.Commands.Clear();
        SuggestedStock? suggested = await new StockSuggestionStore(db, coverage, products)
            .ReadAsync(locationId, "rep-a");
        Assert.NotNull(suggested);
        Assert.NotNull(suggested.LastCheckedAt);
        Assert.NotEmpty(suggested.Items);

        var stockChecksCommand = Assert.Single(capture.Commands, command =>
            command.Sql.Contains("FROM [Calls]", StringComparison.OrdinalIgnoreCase) &&
            command.Sql.Contains("ORDER BY", StringComparison.OrdinalIgnoreCase));
        // StockSuggestionStore.ReadAtAsync uses a correlated NOT EXISTS across locationIds, so logical reads
        // scale with the per-location call count, but the covering index still eliminates KeyLookups and sorts.
        await AssertCoveringIndexSeekAsync(
            "StockSuggestionStore last stock check and follow-ups",
            stockChecksCommand,
            table: "Calls",
            index: "IX_Calls_LocationId_CapturedAtUtc_Id",
            maxTableLogicalReads: null,
            allowSmallConcatenationSort: true);

        var recentAcceptedOrdersCommand = Assert.Single(capture.Commands, command =>
            command.Sql.Contains("FROM [LocationOrders]", StringComparison.OrdinalIgnoreCase) &&
            command.Sql.Contains("ORDER BY", StringComparison.OrdinalIgnoreCase));
        await AssertCoveringIndexSeekAsync(
            "StockSuggestionStore recent accepted orders",
            recentAcceptedOrdersCommand,
            table: "LocationOrders",
            index: "IX_LocationOrders_LocationId_CapturedAtUtc_Id",
            maxTableLogicalReads: 30,
            allowDistinctSortOnly: true);

        // 6 & 7: DraftOrderStore.ReadAsync (top-1 latest call and top-20 usual-quantity orders).
        capture.Commands.Clear();
        (DraftOrderStatus status, DraftOrder? draftOrder) = await new DraftOrderStore(
                db, coverage, products, TestCutOff.FarAway(), TimeProvider.System)
            .ReadAsync(locationId, "rep-a", draftOrderId);
        Assert.Equal(DraftOrderStatus.Done, status);
        Assert.NotNull(draftOrder);
        Assert.NotNull(draftOrder.Low);

        var latestCallCommand = Assert.Single(capture.Commands, command =>
            command.Sql.Contains("FROM [Calls]", StringComparison.OrdinalIgnoreCase) &&
            command.Sql.Contains("DESC", StringComparison.OrdinalIgnoreCase));
        await AssertCoveringIndexSeekAsync(
            "DraftOrderStore latest call",
            latestCallCommand,
            table: "Calls",
            index: "IX_Calls_LocationId_CapturedAtUtc_Id",
            maxTableLogicalReads: 30);

        var usualQuantitiesCommand = Assert.Single(capture.Commands, command =>
            command.Sql.Contains("FROM [LocationOrders]", StringComparison.OrdinalIgnoreCase) &&
            command.Sql.Contains("DESC", StringComparison.OrdinalIgnoreCase));
        await AssertCoveringIndexSeekAsync(
            "DraftOrderStore usual quantities orders",
            usualQuantitiesCommand,
            table: "LocationOrders",
            index: "IX_LocationOrders_LocationId_CapturedAtUtc_Id",
            maxTableLogicalReads: 30);
    }

    private async Task AssertCoveringIndexSeekAsync(
        string queryName,
        (string Sql, IReadOnlyList<(string Name, object? Value)> Parameters) command,
        string table,
        string index,
        long? maxTableLogicalReads,
        bool allowSmallConcatenationSort = false,
        bool allowDistinctSortOnly = false)
    {
        long? reads = maxTableLogicalReads is not null
            ? await SqlServerQueryDiagnostics.MeasureLogicalReadsAsync(
                _connectionString, command.Sql, command.Parameters, table)
            : null;
        XDocument plan = await SqlServerQueryDiagnostics.CapturePlanAsync(
            _connectionString, command.Sql, command.Parameters);

        Assert.True(
            plan.SeeksIndex(index),
            $"{queryName}: expected an Index Seek on [{index}], got plan:\n{plan}");

        XElement[] sorts =
        [
            .. plan.Descendants(SqlServerQueryDiagnostics.ShowPlanNs + "RelOp")
                .Where(op => string.Equals(op.Attribute("PhysicalOp")?.Value, "Sort", StringComparison.OrdinalIgnoreCase))
        ];
        if (allowDistinctSortOnly)
        {
            Assert.All(sorts, sort => Assert.Equal("Distinct Sort", sort.Attribute("LogicalOp")?.Value));
        }
        else if (allowSmallConcatenationSort)
        {
            foreach (XElement sort in sorts)
            {
                long actualRows = sort.Elements(SqlServerQueryDiagnostics.ShowPlanNs + "RunTimeInformation")
                    .Elements(SqlServerQueryDiagnostics.ShowPlanNs + "RunTimeCountersPerThread")
                    .Sum(counter => long.Parse(counter.Attribute("ActualRows")?.Value ?? "0"));
                Assert.InRange(actualRows, 0, 20);
            }
        }
        else
        {
            Assert.Empty(sorts);
        }

        bool hasKeyLookup = plan.Descendants(SqlServerQueryDiagnostics.ShowPlanNs + "IndexScan")
            .Any(scan =>
                string.Equals(scan.Attribute("Lookup")?.Value, "1", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(scan.Attribute("Lookup")?.Value, "true", StringComparison.OrdinalIgnoreCase));
        Assert.False(hasKeyLookup, $"{queryName}: expected no KeyLookup operator, got plan:\n{plan}");

        if (maxTableLogicalReads is long limit)
        {
            Assert.InRange(reads!.Value, 1, limit);
        }
    }

    private async Task<(int LocationId, int DraftOrderId)> SeedLargeLocationHistoryAsync()
    {
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int locationId = (await customers.AddLocationAsync(customer, "Murphy's Rathdrum", town)).Location!.Id;
        int otherLocationId = (await customers.AddLocationAsync(customer, "Murphy's Arklow", town)).Location!.Id;

        var reps = new RepStore(db);
        await reps.SaveAsync(new StaffMember("rep-a", "Colm", null));
        await reps.SaveAsync(new StaffMember("rep-b", "Niamh", null));
        var coverage = new CoverageStore(db, geography, reps, TimeProvider.System);
        Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, locationId),
            new StaffMember("rep-a", "Colm", null),
            "manager",
            [new ExpectedMove(null, 1)]));

        var catalog = new CatalogStore(db, TimeProvider.System);
        Guid product1 = (await catalog.TryAddAsync("PLA-1", "Fabric Plasters", 2m)).Item!.Id;
        Guid product2 = (await catalog.TryAddAsync("BAN-1", "Crepe Bandage", 3m)).Item!.Id;

        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO Calls (LocationId, RepId, Channel, CapturedAtUtc, PitchNotes, SubmissionId, Revision)
            SELECT {locationId},
                   CASE WHEN value % 4 = 0 THEN N'rep-b' ELSE N'rep-a' END,
                   CASE WHEN value % 5 = 0 THEN {(int)CallChannel.InPerson} ELSE {(int)CallChannel.Phone} END,
                   DATEADD(MINUTE, value, '2020-01-01'),
                   REPLICATE(N'Historical visit notes ', 15),
                   NEWID(),
                   1
            FROM GENERATE_SERIES(1, 4000);

            INSERT INTO Calls (LocationId, RepId, Channel, CapturedAtUtc, PitchNotes, SubmissionId, Revision)
            SELECT {otherLocationId},
                   N'rep-b',
                   {(int)CallChannel.InPerson},
                   DATEADD(MINUTE, value, '2020-01-01'),
                   REPLICATE(N'Other location notes ', 15),
                   NEWID(),
                   1
            FROM GENERATE_SERIES(1, 1000);

            DECLARE @lastInPersonCallId int = (
                SELECT TOP(1) Id FROM Calls
                WHERE LocationId = {locationId} AND Channel = {(int)CallChannel.InPerson}
                ORDER BY CapturedAtUtc DESC, Id DESC
            );

            INSERT INTO CallStockLines (CallId, ProductId, Count, IsLow, Unit)
            SELECT Id, {product1}, 4, 1, 0
            FROM Calls
            WHERE Channel = {(int)CallChannel.InPerson};

            INSERT INTO CallStockLines (CallId, ProductId, Count, IsLow, Unit)
            SELECT Id, {product2}, 10, 0, 0
            FROM Calls
            WHERE Channel = {(int)CallChannel.InPerson};

            INSERT INTO Calls (LocationId, RepId, Channel, FollowUpOfId, CapturedAtUtc, PitchNotes, SubmissionId, Revision)
            VALUES (
                {locationId},
                N'rep-a',
                {(int)CallChannel.Phone},
                @lastInPersonCallId,
                DATEADD(MINUTE, 4001, '2020-01-01'),
                N'Follow-up stock reading',
                NEWID(),
                1
            );

            DECLARE @followUpCallId int = SCOPE_IDENTITY();
            INSERT INTO CallStockLines (CallId, ProductId, Count, IsLow, Unit)
            VALUES (@followUpCallId, {product1}, 2, 1, 0);

            INSERT INTO LocationOrders (LocationId, RepId, CallId, State, CapturedAtUtc, SubmittedAtUtc, AcceptedAtUtc, Despatched, Revision)
            SELECT {locationId},
                   CASE WHEN value % 4 = 0 THEN N'rep-b' ELSE N'rep-a' END,
                   CASE WHEN value % 3 = 0 THEN NULL ELSE @lastInPersonCallId END,
                   CASE
                       WHEN value % 10 = 0 THEN {(int)LocationOrderState.Accepted}
                       WHEN value % 5 = 0 THEN {(int)LocationOrderState.Pending}
                       WHEN value % 3 = 0 THEN {(int)LocationOrderState.Cancelled}
                       ELSE {(int)LocationOrderState.Draft}
                   END,
                   DATEADD(MINUTE, value, '2020-01-01'),
                   DATEADD(MINUTE, value, '2020-01-01'),
                   CASE WHEN value % 10 = 0 THEN DATEADD(MINUTE, value + 60, '2020-01-01') ELSE NULL END,
                   0,
                   1
            FROM GENERATE_SERIES(1, 4000);

            INSERT INTO LocationOrders (LocationId, RepId, CallId, State, CapturedAtUtc, SubmittedAtUtc, Despatched, Revision)
            SELECT {otherLocationId},
                   N'rep-b',
                   NULL,
                   {(int)LocationOrderState.Accepted},
                   DATEADD(MINUTE, value, '2020-01-01'),
                   DATEADD(MINUTE, value, '2020-01-01'),
                   0,
                   1
            FROM GENERATE_SERIES(1, 1000);

            INSERT INTO LocationOrderLines (OrderId, ProductId, Quantity, Unit, UnitPrice)
            SELECT Id, {product1}, 5, 0, 2.00
            FROM LocationOrders
            WHERE State IN ({(int)LocationOrderState.Pending}, {(int)LocationOrderState.Accepted});
            """);

        var draft = new LocationOrder
        {
            LocationId = locationId,
            RepId = "rep-a",
            State = LocationOrderState.Draft,
            CapturedAtUtc = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(4005),
            Lines = [new LocationOrderLine { ProductId = product1, Quantity = 12, Unit = UnitOfMeasure.Each }]
        };
        db.LocationOrders.Add(draft);
        await db.SaveChangesAsync();

        await db.Database.ExecuteSqlRawAsync("""
            UPDATE STATISTICS Calls WITH FULLSCAN;
            UPDATE STATISTICS CallStockLines WITH FULLSCAN;
            UPDATE STATISTICS LocationOrders WITH FULLSCAN;
            UPDATE STATISTICS LocationOrderLines WITH FULLSCAN;
            """);

        return (locationId, draft.Id);
    }

    [Fact]
    public async Task Should_FindShortProductsFromTheWaitingOrdersAlone_When_TheHistoryIsLarge()
    {
        await MigrateAsync();
        await SeedOrderHistoryAsync();
        var capture = new ListQuerySqlCaptureInterceptor();
        await using var db = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString)
            .AddInterceptors(capture)
            .Options);

        IReadOnlyList<ShortProductSummary> all = await new StockShortfallQueryService(db).ReadShortProductsAsync();

        // 400 orders wait for 3 each of 5 products. Half of them got 1 of each, and one was released 2 of one product.
        Assert.Equal(300, all.Count);
        Assert.Equal(400 * 5 * 3 - 200 * 5 - 2, all.Sum(product => product.TotalOutstanding));
        (string Sql, IReadOnlyList<(string Name, object? Value)> Parameters)[] reads =
            [.. capture.Commands.Where(command => command.Sql.Contains("[LocationOrders]", StringComparison.Ordinal))];
        Assert.Equal(3, reads.Length);
        foreach ((string sql, IReadOnlyList<(string Name, object? Value)> parameters) in reads)
        {
            long pages = await SqlServerQueryDiagnostics.MeasureLogicalReadsAsync(_connectionString, sql, parameters);
            Assert.True(pages is >= 1 and <= 5000, $"Read {pages} pages for:\n{sql}");
            long orderPages = await SqlServerQueryDiagnostics.MeasureLogicalReadsAsync(
                _connectionString, sql, parameters, "LocationOrders");
            Assert.True(orderPages <= 10, $"Read {orderPages} pages of LocationOrders for:\n{sql}");
        }

        // A few products are named in the query instead, and that says the same.
        foreach (ShortProductSummary[] few in all.Chunk(StockShortfallQueryService.MaxNamedProducts))
        {
            Dictionary<Guid, OutstandingSummary> named = await StockShortfallQueryService.ReadAcceptedOutstandingAsync(
                db, few.ToDictionary(product => product.ProductId, product => product.Unit), CancellationToken.None);
            Assert.All(few, product => Assert.Equal(
                (product.TotalOutstanding, product.WaitingOrderCount),
                (named[product.ProductId].Total, named[product.ProductId].OrderCount)));
        }
    }

    [Fact]
    public async Task Should_LookUpOnlyOrdersThatLostProducts_When_ListingWhatToTellCustomers()
    {
        await MigrateAsync();
        await SeedOrderHistoryAsync();
        var capture = new ListQuerySqlCaptureInterceptor();
        await using var db = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString)
            .AddInterceptors(capture)
            .Options);

        IReadOnlyList<NotSuppliedOrder> told = await new NotSuppliedStore(
                db, new RepProductStore(db, TimeProvider.System), new BusinessCalendar(TimeProvider.System), TimeProvider.System)
            .ReadAsync("rep-a");

        // 200 orders lost a product, and the last call came before the last two of them.
        Assert.Equal(2, told.Count);
        foreach ((string sql, IReadOnlyList<(string Name, object? Value)> parameters) in capture.Commands)
        {
            long pages = await SqlServerQueryDiagnostics.MeasureLogicalReadsAsync(
                _connectionString, sql, parameters, "LocationOrders", "NotSuppliedLines", "Calls", "TerritoryAssignments");
            Assert.True(pages <= 200 * 6 + 50, $"Read {pages} pages for:\n{sql}");
            XDocument plan = await SqlServerQueryDiagnostics.CapturePlanAsync(_connectionString, sql, parameters);
            Assert.False(plan.Descendants(SqlServerQueryDiagnostics.ShowPlanNs + "IndexScan").Any(access =>
                    access.Element(SqlServerQueryDiagnostics.ShowPlanNs + "SeekPredicates") is null &&
                    access.Element(SqlServerQueryDiagnostics.ShowPlanNs + "Object")?.Attribute("Table")?.Value == "[LocationOrders]"),
                $"Expected no scan of LocationOrders for:\n{sql}");
        }
    }

    [Fact]
    public async Task Should_ReadOnlyThisMonthsFreeLines_When_WorkingOutWhatARepMayStillGive()
    {
        await MigrateAsync();
        await SeedOrderHistoryAsync();
        var capture = new ListQuerySqlCaptureInterceptor();
        await using var db = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString)
            .AddInterceptors(capture)
            .Options);
        await db.Reps.ExecuteUpdateAsync(rep => rep.SetProperty(r => r.FreePerMonth, 50));
        var clock = new FakeTimeProvider(FixedUtcNow);
        var coverage = new CoverageStore(db, new GeographyStore(db), new RepStore(db), clock);

        (_, decimal remaining) = await new DraftOrderStore(
            db, coverage, new RepProductStore(db, clock), TestCutOff.FarAway(), clock).ReadAllowancesAsync("rep-a");

        // 980 orders have a free product, and 19 of those are from this month.
        Assert.Equal(50m - 19m, remaining);
        (string sql, IReadOnlyList<(string Name, object? Value)> parameters) = Assert.Single(
            capture.Commands, command => command.Sql.Contains("[LocationOrderLines]", StringComparison.Ordinal));
        XDocument plan = await SqlServerQueryDiagnostics.CapturePlanAsync(_connectionString, sql, parameters);
        Assert.True(plan.SeeksIndex("IX_LocationOrderLines_GivenOn"), $"Expected a seek, got plan:\n{plan}");
        Assert.InRange(
            await SqlServerQueryDiagnostics.MeasureLogicalReadsAsync(_connectionString, sql, parameters, "LocationOrderLines"), 1, 5);
    }

    /// <summary>
    ///     Adds 20,000 orders of a rep at 40 locations, a minute apart, with 3 each of 5 of the 300 products. All but the last
    ///     400 were despatched, and every hundredth lost a product at its cut-off. The rep called with all but the last 150.
    /// </summary>
    private async Task SeedOrderHistoryAsync()
    {
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        await new RepStore(db).SaveAsync(new StaffMember("rep-a", "Colm", null));

        await db.Database.ExecuteSqlAsync($"""
            CREATE TABLE #Locations (Number int PRIMARY KEY, Id int NOT NULL);
            INSERT INTO Locations (CustomerId, TownId, Name, NormalizedName)
            SELECT {customer}, {town}, CONCAT('Shop ', value), CONCAT('SHOP ', value) FROM GENERATE_SERIES(0, 39);
            INSERT INTO #Locations SELECT ROW_NUMBER() OVER (ORDER BY Id) - 1, Id FROM Locations;
            CREATE TABLE #Products (Number int PRIMARY KEY, Id uniqueidentifier NOT NULL);
            INSERT INTO #Products SELECT value, NEWID() FROM GENERATE_SERIES(0, 299);
            INSERT INTO CatalogItems (Id, Sku, Name, UnitPrice, Unit, MinimumQuantity, QuantityStep, MarkedAs, HasLeftRange, IsWatched)
            SELECT Id, CONCAT('SKU-', Number), CONCAT('Product ', Number), 5, 0, 1, 1, 0, 0, 0 FROM #Products;
            INSERT INTO ProductStocks (ProductId, OnHand, Revision, UpdatedAtUtc, UpdatedById)
            SELECT Id, 0, 1, '2026-01-01', 'head-office' FROM #Products;

            DECLARE @orders TABLE (Id int PRIMARY KEY, Number int NOT NULL);
            MERGE INTO LocationOrders
            USING (SELECT value, l.Id AS LocationId FROM GENERATE_SERIES(1, 20000) JOIN #Locations l ON l.Number = value % 40) AS source ON 1 = 0
            WHEN NOT MATCHED THEN
                INSERT (LocationId, RepId, State, Despatched, IsFlagged, Revision, CapturedAtUtc, SubmittedAtUtc, AcceptedAtUtc)
                VALUES (LocationId, 'rep-a', {(int)LocationOrderState.Accepted},
                    CASE WHEN value <= 19600 THEN {(int)DespatchProgress.All} WHEN value % 2 = 0 THEN {(int)DespatchProgress.Part} ELSE {(int)DespatchProgress.None} END,
                    0, 1, DATEADD(MINUTE, value, '2026-12-01'), DATEADD(MINUTE, value, '2026-12-01'), DATEADD(MINUTE, value, '2026-12-01'))
                OUTPUT inserted.Id, source.value INTO @orders;

            INSERT INTO LocationOrderLines (OrderId, ProductId, IsFree, IsReward, IsInOffer, Quantity, QuantityBeforeRunOut, Unit, UnitPrice)
            SELECT o.Id, p.Id, 0, 0, 0, 3, 0, 0, 5
            FROM @orders o CROSS JOIN GENERATE_SERIES(0, 4) line JOIN #Products p ON p.Number = (o.Number + line.value * 61) % 300;
            INSERT INTO LocationOrderLines (OrderId, ProductId, IsFree, IsReward, IsInOffer, Quantity, QuantityBeforeRunOut, Unit, GivenOn)
            SELECT o.Id, p.Id, 1, 0, 0, 1, 0, 0, IIF(o.Number % 1000 = 0, '2026-12-05', '2026-11-05')
            FROM @orders o JOIN #Products p ON p.Number = o.Number % 300 WHERE o.Number <= 19600 AND o.Number % 20 = 0;

            INSERT INTO Despatches (OrderId, DespatchedOn, RecordedAtUtc, RecordedById, SubmissionId)
            SELECT Id, '2026-12-15', '2026-12-15', 'head-office', NEWID() FROM LocationOrders WHERE Despatched <> {(int)DespatchProgress.None};
            INSERT INTO DespatchLines (DespatchId, ProductId, Quantity)
            SELECT d.Id, line.ProductId, IIF(o.Despatched = {(int)DespatchProgress.All}, 3, 1)
            FROM Despatches d JOIN LocationOrders o ON o.Id = d.OrderId JOIN LocationOrderLines line ON line.OrderId = o.Id AND line.IsFree = 0;
            INSERT INTO AllocationReleases (ProductId, ReleasedAtUtc, ReleasedById, SubmissionId, Unit)
            SELECT Id, '2026-12-16', 'head-office', NEWID(), 0 FROM #Products WHERE Number = 19999 % 300;
            INSERT INTO AllocationReleaseLines (ReleaseId, OrderId, ReleasedQuantity)
            SELECT SCOPE_IDENTITY(), Id, 2 FROM @orders WHERE Number = 19999;

            INSERT INTO NotSuppliedLines (OrderId, ProductId, IsFree, IsReward, Quantity, Reason, RemovedAtUtc, Unit, UnitPrice)
            SELECT o.Id, p.Id, 0, 0, 2, 1, DATEADD(MINUTE, o.Number, '2026-12-01'), 0, 5
            FROM @orders o JOIN #Products p ON p.Number = (o.Number + 7) % 300 WHERE o.Number % 100 = 0;
            INSERT INTO Calls (LocationId, RepId, Channel, CapturedAtUtc, SubmissionId, Revision)
            SELECT l.Id, 'rep-a', {(int)CallChannel.Phone}, DATEADD(MINUTE, value, '2026-12-01'), NEWID(), 1
            FROM GENERATE_SERIES(1, 19850) JOIN #Locations l ON l.Number = value % 40;
            """);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE STATISTICS LocationOrders WITH FULLSCAN;
            UPDATE STATISTICS LocationOrderLines WITH FULLSCAN;
            UPDATE STATISTICS Despatches WITH FULLSCAN;
            UPDATE STATISTICS DespatchLines WITH FULLSCAN;
            UPDATE STATISTICS NotSuppliedLines WITH FULLSCAN;
            UPDATE STATISTICS Calls WITH FULLSCAN;
            """);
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
    public async Task Should_NeverGiveMoreFreeThanTheAllowance_When_OrdersRaceForTheLastOfIt()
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
        var rep = new StaffMember("rep-a", "Colm", null);
        await new CoverageStore(db, geography, new RepStore(db), TimeProvider.System).AssignAsync(
            new PlaceKey(CoverageLevel.Location, location), rep, "manager", [new ExpectedMove(null, 1)]);
        await new RepAllowanceStore(db, new RepStore(db)).SetAsync(rep, new Allowances(0m, 10));
        Guid product = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("PLA-1", "Plasters", 2m)).Item!.Id;
        await db.CatalogItems.Where(item => item.Id == product)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.MarkedAs, ProductAvailability.Discontinuing));

        // Four orders want 4 each, so only two can have it. Each request is sent twice, as a double click does.
        Guid[] submissions = [.. Enumerable.Range(0, 4).Select(_ => Guid.NewGuid())];
        DraftOrderResult[] results = await Task.WhenAll(submissions.Concat(submissions).Select(async submission =>
        {
            await using OrderingDbContext own = CreateContext();
            return await new DraftOrderStore(
                    own,
                    new CoverageStore(own, new GeographyStore(own), new RepStore(own), TimeProvider.System),
                    new RepProductStore(own, TimeProvider.System),
                    TestCutOff.FarAway(),
                    TimeProvider.System)
                .StartFreeAsync(location, "rep-a", submission, new OrderEntry(product, 4m));
        }));

        Assert.Equal(4, results.Count(result => result.Status == DraftOrderStatus.Done));
        Assert.Equal(4, results.Count(result => result.Status == DraftOrderStatus.OverFreeAllowance));
        Assert.Equal(2, await db.LocationOrders.CountAsync());
        Assert.Equal(8m, await db.LocationOrderLines.SumAsync(line => line.Quantity));
    }

    [Fact]
    public async Task Should_KeepPromotionsAsTheyWere_When_BundlesAreAdded()
    {
        await using OrderingDbContext db = CreateContext();
        await db.Database.MigrateAsync("AddPromotions");
        var product = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO CatalogItems (Id, Sku, Name, UnitPrice, Unit, MinimumQuantity, QuantityStep, HasLeftRange, MarkedAs)
             VALUES ({product}, 'SPF-30', 'SPF30', 10, 0, 1, 1, 0, 0);
             INSERT INTO Promotions (Name, NormalizedName, TriggerProductId, TriggerQuantity, TriggerUnit, RewardProductId,
                 RewardQuantity, RewardUnit, RewardPrice, CreatedAtUtc)
             VALUES ('Summer', 'SUMMER', {product}, 10, 0, {product}, 2, 0, 0, '2026-07-01T23:30:00');
             """);

        await db.Database.MigrateAsync();

        // Its first day is the one on which it was created in Ireland, where it was past midnight.
        PromotionSummary promotion =
            Assert.Single((await new PromotionStore(db, TimeProvider.System).ListAsync()).Items).Promotion;
        Assert.Equal((new DateOnly(2026, 7, 2), null), (promotion.StartsOn, promotion.EndsOn));
        Assert.Empty(promotion.PriceTiers.Concat(promotion.Customers));
        BuyXGetYTerms terms = Assert.IsType<BuyXGetYTerms>(promotion.Terms);
        Assert.Equal(("SPF30", 10m, 2m, 0m), (terms.TriggerName, terms.TriggerQuantity, terms.RewardQuantity, terms.RewardPrice));
    }

    [Fact]
    public async Task Should_AddTheRewardOnce_When_PromotionsAndSubmissionsRace()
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
        await new CoverageStore(db, geography, new RepStore(db), TimeProvider.System).AssignAsync(
            new PlaceKey(CoverageLevel.Location, location), new StaffMember("rep-a", "Colm", null), "manager",
            [new ExpectedMove(null, 1)]);
        var catalog = new CatalogStore(db, TimeProvider.System);
        Guid spf30 = (await catalog.TryAddAsync("SPF-30", "SPF30", 10m)).Item!.Id;
        Guid aftersun = (await catalog.TryAddAsync("AFT-1", "Aftersun", 8m)).Item!.Id;
        int range = (await new ProductRangeStore(db).CreateAsync("Suncare", new HashSet<Guid> { spf30 })).Range!.Id;

        // Two people create the same promotion, and only one of them can use its name.
        AddPromotionResult[] added = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            await using OrderingDbContext own = CreateContext();
            return await new PromotionStore(own, TimeProvider.System).AddAsync(new NewPromotion(
                "Summer", null, range, 10m, UnitOfMeasure.Each, aftersun, 2m, UnitOfMeasure.Each, 0m, null));
        }));
        Assert.Equal([AddPromotionStatus.Added, AddPromotionStatus.DuplicateName], added.Select(result => result.Status).Order());
        int promotion = added.Single(result => result.Id is not null).Id!.Value;

        int order = (await Store(db).StartAsync(location, "rep-a", Guid.NewGuid(), new OrderEntry(spf30, 20m))).OrderId!.Value;
        DraftOrderResult[] submitted = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using OrderingDbContext own = CreateContext();
            return await Store(own).SubmitAsync(
                location, "rep-a", order, [new ReviewedLine(spf30, 20m, 10m)], [new ReviewedOffer(promotion, 4m, 0m)]);
        }));

        Assert.All(submitted, result => Assert.Equal(DraftOrderStatus.Done, result.Status));
        LocationOrderLine reward = await db.LocationOrderLines.AsNoTracking().SingleAsync(line => line.IsReward);
        Assert.Equal((aftersun, 4m, 0m), (reward.ProductId, reward.Quantity, reward.UnitPrice!.Value));
        Assert.Equal(4m, (await db.LocationOrderOffers.AsNoTracking().SingleAsync()).Quantity);

        // Once it has ended, the name can be used again.
        var promotions = new PromotionStore(db, TimeProvider.System);
        Assert.True(await promotions.EndAsync(promotion));
        Assert.Equal(AddPromotionStatus.Added, (await promotions.AddAsync(new NewPromotion(
            "Summer", spf30, null, 10m, UnitOfMeasure.Each, spf30, 1m, UnitOfMeasure.Each, 5m, 1))).Status);

        // A bundle is read from the same table, and applies only to an order with all of it.
        int bundle = (await promotions.AddBundleAsync("Starter", 15m,
            [new(spf30, 1m, UnitOfMeasure.Each), new(aftersun, 1m, UnitOfMeasure.Each)])).Id!.Value;
        int second = (await Store(db).StartAsync(location, "rep-a", Guid.NewGuid(), new OrderEntry(spf30, 2m))).OrderId!.Value;
        Assert.Empty((await Store(db).ReadAsync(location, "rep-a", second)).Order!.Offers);
        await Store(db).SetLineAsync(new SetLineRequest(location, "rep-a", second, new OrderEntry(aftersun, 2m)));
        DraftOrderOffer applied = Assert.Single((await Store(db).ReadAsync(location, "rep-a", second)).Order!.Offers);
        Assert.Equal((bundle, 2m, 6m), (applied.PromotionId, applied.Quantity, applied.Discount));
        Assert.Equal(DraftOrderStatus.Done, (await Store(db).SubmitAsync(
            location, "rep-a", second, [new(spf30, 2m, 10m), new(aftersun, 2m, 8m)], [new(bundle, 2m, 6m)])).Status);

        // So is a mix and match, whose saving is shared out over the lines that it stored.
        int category = (await new CategoryStore(db).AddAsync("Suncare", null)).Category!.Id;
        await db.CatalogItems.Where(item => item.Id == spf30 || item.Id == aftersun)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.CategoryId, category));
        int mix = (await promotions.AddMixAndMatchAsync(new NewMixAndMatch("Any 3", 3, 18m, null, category, []))).Id!.Value;
        int third = (await Store(db).StartAsync(location, "rep-a", Guid.NewGuid(), new OrderEntry(aftersun, 3m))).OrderId!.Value;
        await Store(db).SetLineAsync(new SetLineRequest(location, "rep-a", third, new OrderEntry(spf30, 1m)));
        applied = Assert.Single((await Store(db).ReadAsync(location, "rep-a", third)).Order!.Offers);
        Assert.Equal((mix, 1m, 8m), (applied.PromotionId, applied.Quantity, applied.Discount));
        Assert.Equal(DraftOrderStatus.Done, (await Store(db).SubmitAsync(
            location, "rep-a", third, [new(spf30, 1m, 10m), new(aftersun, 3m, 8m)], [new(mix, 1m, 8m)])).Status);
        Assert.Equal(DraftOrderStatus.Done, (await Store(db).SetLineAsync(
            new SetLineRequest(location, "rep-a", third, new OrderEntry(spf30, 2m), LocationOrderState.Pending))).Status);
        Assert.Equal([1m, 2m], await db.Set<OfferMatch>().Select(match => match.Quantity).OrderBy(q => q).ToListAsync());

        await db.CatalogItems.Where(item => item.Id == aftersun)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.MarkedAs, ProductAvailability.Unavailable));
        var later = new FakeTimeProvider(DateTimeOffset.UtcNow.AddDays(2));
        await new OrderAcceptanceStore(db, TestCutOff.At(17, later), later).AcceptDueAsync();
        Assert.Equal(3.33m, (await db.LocationOrderOffers.AsNoTracking().SingleAsync(offer => offer.OrderId == second)).Discount);

        // 20 of the 28 that saved 10 is left.
        Assert.Equal(7.14m, (await db.LocationOrderOffers.AsNoTracking().SingleAsync(offer => offer.OrderId == third)).Discount);

        // A spend threshold is in the same table too, and needs no products.
        // It is for a tier, and a better one for another customer does not count.
        int tier = (await new PriceTierStore(db).AddAsync("Tier A", 0m))!.Id;
        db.CustomerPriceTiers.Add(new CustomerPriceTier { CustomerId = customer, TierId = tier });
        await db.SaveChangesAsync();
        int stranger = (await customers.AddAsync("Byrne Group"))!.Id;
        await promotions.AddSpendThresholdAsync("Not theirs", 20m, 5m, new NewReach(null, null, [], [stranger]));
        int threshold = (await promotions.AddSpendThresholdAsync(
            "Spend 20", 20m, 2.5m, new NewReach(null, null, [tier], []))).Id!.Value;
        Assert.Equal("Byrne Group", Assert.Single((await promotions.ReadChoicesAsync("byrne", [customer])).Found).Name);

        // A promotion that another one beats for the customers of the tier is not added until the caller has seen that.
        var toTier = new NewReach(null, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30)), [tier], []);
        PromotionOverlap overlap = Assert.Single((await promotions.AddSpendThresholdAsync("Less", 20m, 2m, toTier, [])).Overlaps!);
        Assert.Equal((threshold, 2.5m, 2m), (overlap.Promotion.Id, overlap.Saving, overlap.AddedSaving));
        overlap = Assert.Single((await promotions.AddMixAndMatchAsync(
            new NewMixAndMatch("Dearer", 3, 19m, null, category, []), toTier, [])).Overlaps!, found => found.Promotion.Id == mix);
        Assert.Equal((6m, 5m, 1, 1), (overlap.Saving, overlap.AddedSaving, overlap.Others, overlap.OthersBeaten));
        int fourth = (await Store(db).StartAsync(location, "rep-a", Guid.NewGuid(), new OrderEntry(spf30, 2m))).OrderId!.Value;
        Assert.Equal(DraftOrderStatus.Done, (await Store(db).SubmitAsync(
            location, "rep-a", fourth, [new(spf30, 2m, 10m)], [new(threshold, 1m, 2.5m)])).Status);
        LocationOrderOffer spend = Assert.Single(await SavedOffer.ReadAsync(db, fourth, TestContext.Current.CancellationToken));
        Assert.Equal((20m, 2.5m), (Assert.IsType<SpendThresholdPromotion>(spend.Promotion).MinimumSpend, spend.Discount));

        // Aftersun is retired by now, so the bundle cannot apply, and the first promotion has ended.
        Assert.Equal(
            [("Any 3", 2, null), ("Not theirs", null, null), ("Spend 20", null, null),
                ("Starter", 2, PromotionObstacleReason.ProductsUnavailable), ("Summer", (int?)1, (PromotionObstacleReason?)null)],
            (await promotions.ListAsync()).Items
                .Select(listed => (listed.Promotion.Terms.Name, listed.ProductCount, listed.Obstacle?.Reason)));
        Assert.Empty((await promotions.ListAsync(PromotionStatus.Scheduled)).Items);
        ListedPromotion ended = Assert.Single((await promotions.ListAsync(PromotionStatus.Ended)).Items);
        Assert.Equal((promotion, 2), (ended.Promotion.Id, ended.ProductCount));
        Assert.NotNull(ended.EndedEarlyOn);

        static DraftOrderStore Store(OrderingDbContext own) => new(
            own,
            new CoverageStore(own, new GeographyStore(own), new RepStore(own), TimeProvider.System),
            new RepProductStore(own, TimeProvider.System),
            TestCutOff.FarAway(),
            TimeProvider.System);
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
    public async Task Should_SeekFilteredPlaceIndexesForCurrentOwnership_When_HistoryGrows()
    {
        await MigrateAsync();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero));
        await using OrderingDbContext seed = CreateContext();
        var geography = new GeographyStore(seed);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        int otherTown = (await geography.AddAsync("Arklow", region, county)).Place!.Id;
        var customers = new CustomerStore(seed);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int shop = (await customers.AddLocationAsync(customer, "Murphy's Rathdrum", town)).Location!.Id;
        int otherShop = (await customers.AddLocationAsync(customer, "Murphy's Arklow", otherTown)).Location!.Id;
        var coverageSeed = new CoverageStore(seed, geography, new RepStore(seed), clock);

        await AssignAsync(new PlaceKey(CoverageLevel.County, county), "rep-a", "Colm");
        clock.Advance(TimeSpan.FromDays(1));
        await AssignAsync(new PlaceKey(CoverageLevel.Town, town), "rep-b", "Aoife");
        clock.Advance(TimeSpan.FromDays(1));
        await AssignAsync(new PlaceKey(CoverageLevel.Region, region), "rep-c", "Brian");
        clock.Advance(TimeSpan.FromDays(1));
        await AssignAsync(new PlaceKey(CoverageLevel.Region, region), "rep-a", "Colm");
        await AssignAsync(new PlaceKey(CoverageLevel.Location, otherShop), "rep-a", "Colm");
        await new RepStore(seed).SaveAsync(new StaffMember("rep-never", "Niamh", null));
        await new RepStore(seed).SaveAsync(new StaffMember("rep-history", "History", null));

        // Seed 2,000 ended history rows first, then measure before growing history further.
        await InsertEndedHistoryAsync(seed, otherShop, count: 2000, offsetDays: 10);

        var capture = new ListQuerySqlCaptureInterceptor();
        await using var db = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString)
            .AddInterceptors(capture)
            .Options);
        var coverage = new CoverageStore(db, new GeographyStore(db), new RepStore(db), clock);

        Assert.True(await coverage.OwnsAsync(shop, "rep-b"));
        Assert.False(await coverage.OwnsAsync(shop, "REP-B"));
        Assert.False(await coverage.OwnsAsync(shop, "rep-a"));
        Assert.False(await coverage.OwnsAsync(shop, "rep-never"));

        capture.Commands.Clear();
        Assert.Equal(RepOwnership.Current, await coverage.ReadOwnershipAsync(shop, "rep-b"));
        (string currentSql, IReadOnlyList<(string Name, object? Value)> currentParams) = Assert.Single(capture.Commands);
        long readsBeforeGrowth = await SqlServerQueryDiagnostics.MeasureLogicalReadsAsync(
            _connectionString, currentSql, currentParams, "TerritoryAssignments");
        XDocument currentPlan = await SqlServerQueryDiagnostics.CapturePlanAsync(
            _connectionString, currentSql, currentParams);

        foreach (string index in new[]
        {
            "IX_TerritoryAssignments_LocationId",
            "IX_TerritoryAssignments_TownId",
            "IX_TerritoryAssignments_CountyId",
            "IX_TerritoryAssignments_RegionId"
        })
        {
            Assert.True(currentPlan.SeeksIndex(index),
                $"Expected current ownership plan to seek {index}.\nSQL:\n{currentSql}\nPlan:\n{currentPlan}");
        }

        Assert.DoesNotContain(
            currentPlan.Descendants(SqlServerQueryDiagnostics.ShowPlanNs + "IndexScan"),
            scan => scan.Element(SqlServerQueryDiagnostics.ShowPlanNs + "SeekPredicates") is null &&
                scan.Element(SqlServerQueryDiagnostics.ShowPlanNs + "Object")?.Attribute("Table")?.Value == "[TerritoryAssignments]");

        // Grow ended history by 10,000 more rows and verify current ownership reads stay constant,
        // while the legacy unfiltered 4-way OR query scans the growing table.
        await InsertEndedHistoryAsync(seed, otherShop, count: 10000, offsetDays: 1000);
        long readsAfterGrowth = await SqlServerQueryDiagnostics.MeasureLogicalReadsAsync(
            _connectionString, currentSql, currentParams, "TerritoryAssignments");
        Assert.Equal(readsBeforeGrowth, readsAfterGrowth);
        Assert.InRange(readsAfterGrowth, 1, 20);

        const string legacyHistorySql = """
            SELECT a.RepId, a.AssignedAtUtc, a.EndedAtUtc
            FROM Locations AS l
            INNER JOIN Towns AS t ON l.TownId = t.Id
            INNER JOIN Counties AS c ON t.CountyId = c.Id
            CROSS JOIN TerritoryAssignments AS a
            WHERE l.Id = @locationId
              AND (a.LocationId = l.Id OR a.TownId = l.TownId OR a.CountyId = t.CountyId OR a.RegionId = c.RegionId)
            """;
        long legacyReadsAfterGrowth = await SqlServerQueryDiagnostics.MeasureLogicalReadsAsync(
            _connectionString, legacyHistorySql, [("@locationId", shop)], "TerritoryAssignments");
        Assert.True(readsAfterGrowth * 5 < legacyReadsAfterGrowth,
            $"Expected indexed current check ({readsAfterGrowth} reads) to be far cheaper than legacy full scan ({legacyReadsAfterGrowth} reads).");

        // Unrelated rep returns Never via the RepId index without scanning TerritoryAssignments.
        capture.Commands.Clear();
        Assert.Equal(RepOwnership.Never, await coverage.ReadOwnershipAsync(shop, "rep-never"));
        Assert.Equal(4, capture.Commands.Count);
        (string repCheckSql, IReadOnlyList<(string Name, object? Value)> repCheckParams) = capture.Commands[^1];
        XDocument repCheckPlan = await SqlServerQueryDiagnostics.CapturePlanAsync(
            _connectionString, repCheckSql, repCheckParams);
        Assert.True(repCheckPlan.SeeksIndex("IX_TerritoryAssignments_RepId"),
            $"Expected RepId pre-check to seek IX_TerritoryAssignments_RepId.\nSQL:\n{repCheckSql}\nPlan:\n{repCheckPlan}");
        Assert.DoesNotContain(
            repCheckPlan.Descendants(SqlServerQueryDiagnostics.ShowPlanNs + "IndexScan"),
            scan => scan.Element(SqlServerQueryDiagnostics.ShowPlanNs + "SeekPredicates") is null &&
                scan.Element(SqlServerQueryDiagnostics.ShowPlanNs + "Object")?.Attribute("Table")?.Value == "[TerritoryAssignments]");

        // Former and overridden-former outcomes remain exact on SQL Server.
        Assert.Equal(RepOwnership.Former, await coverage.ReadOwnershipAsync(shop, "rep-a"));
        Assert.Equal(RepOwnership.Never, await coverage.ReadOwnershipAsync(shop, "rep-c"));

        async Task AssignAsync(PlaceKey place, string repId, string name)
        {
            AssignmentImpact impact = (await coverageSeed.PreviewAsync(place, repId))!;
            Assert.Equal(AssignStatus.Assigned, await coverageSeed.AssignAsync(
                place,
                new StaffMember(repId, name, null),
                "manager",
                [.. impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count))]));
        }

        static Task InsertEndedHistoryAsync(OrderingDbContext context, int locationId, int count, int offsetDays) =>
            context.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO TerritoryAssignments (LocationId, RepId, AssignedById, AssignedAtUtc, EndedAtUtc)
                SELECT {0}, 'rep-history', 'manager',
                       DATEADD(MINUTE, value, DATEADD(DAY, {1}, '2025-01-01')),
                       DATEADD(MINUTE, value + 1, DATEADD(DAY, {1}, '2025-01-01'))
                FROM GENERATE_SERIES(1, {2});
                UPDATE STATISTICS TerritoryAssignments WITH FULLSCAN;
                """,
                locationId, offsetDays, count);
    }

    [Fact]
    public void Should_HaveAMigrationForEveryModelChange()
    {
        using OrderingDbContext db = CreateContext();
        Assert.False(db.Database.HasPendingModelChanges());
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

    private OrderingDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<OrderingDbContext>().UseSqlServer(_connectionString).Options);

    private async Task MigrateAsync()
    {
        await using OrderingDbContext db = CreateContext();
        await db.Database.MigrateAsync();
    }

    private WebApplicationFactory<SalesApiEntryPoint> CreateFactory(string environment) =>
        new WebApplicationFactory<SalesApiEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("AllowedHosts", "localhost");
            builder.UseSetting("ConnectionStrings:OrderingDb", _connectionString);
            builder.UseSetting("OrderCutOff:Time", TestCutOff.FarAwayTime());
            builder.UseTestAuthentication();
        });

    private static HttpClient CreateClient(WebApplicationFactory<SalesApiEntryPoint> factory, string identity)
    {
        HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, identity);
        return client;
    }
}
