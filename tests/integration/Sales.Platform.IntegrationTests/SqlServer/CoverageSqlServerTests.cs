using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Platform.IntegrationTests.SqlServer;

/// <summary>Covers reps and their territories, on SQL Server.</summary>
public sealed class CoverageSqlServerTests(OrderingSqlServer sqlServer) : OrderingSqlServerTestBase(sqlServer)
{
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
        DateOnly today = new BusinessCalendar(TimeProvider.System).Today;
        db.VisitDues.Add(new VisitDue
        {
            LocationId = shop, StartsOn = today.AddDays(-5), EndsOn = today.AddDays(20), State = VisitDueState.Open
        });
        await db.SaveChangesAsync();
        TransferImpact impact = (await new TransferStore(db, coverage, new RepStore(db), TimeProvider.System)
            .PreviewAsync("colm", places))!;
        Assert.Equal(shop, Assert.Single(impact.Visits.Items).At.Location.Id);
        Assert.Equal(0, (await coverage.ReadMovingVisitsAsync(new PlaceKey(CoverageLevel.Region, region))).Count);

        TransferStatus[] results = await Task.WhenAll(Enumerable.Range(0, 6).Select(async rival =>
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new TransferStore(own, CoverageOn(own), new RepStore(own), TimeProvider.System).TransferAsync(
                "colm", new StaffMember($"rep-{rival}", $"Rep {rival}", null), places,
                new AgreedTransfer(1, [region]), "manager", new VisitChoice(true, null));
        }));

        Assert.Single(results, TransferStatus.Transferred);
        Assert.Equal(5, results.Count(result => result == TransferStatus.ImpactChanged));
        List<TerritoryAssignment> current =
            await db.TerritoryAssignments.AsNoTracking().Where(a => a.EndedAtUtc == null).ToListAsync();
        Assert.Equal(3, current.Count);
        string winner = Assert.Single(current.Select(a => a.RepId).Distinct());
        Assert.StartsWith("rep-", winner);
        Assert.Equal(1, await coverage.OwnedBy(winner).CountAsync());
        Assert.Equal("colm", await db.VisitDues.Select(due => due.LeftWithId).SingleAsync());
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
}
