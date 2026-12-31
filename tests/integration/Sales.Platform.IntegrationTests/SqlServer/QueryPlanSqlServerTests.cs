using System.Xml.Linq;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Orders;
using Sales.Api.Features.StockAllocation;
using Sales.Api.Features.Targets;
using Sales.Api.Features.Visits;

namespace Sales.Platform.IntegrationTests.SqlServer;

/// <summary>Covers how much the queries read when the tables are large, on SQL Server.</summary>
public sealed class QueryPlanSqlServerTests(OrderingSqlServer sqlServer) : OrderingSqlServerTestBase(sqlServer)
{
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
}
