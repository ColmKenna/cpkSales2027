using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Platform.IntegrationTests.SqlServer;

/// <summary>Covers customers, contacts and locations, on SQL Server.</summary>
public sealed class DirectorySqlServerTests(OrderingSqlServer sqlServer) : OrderingSqlServerTestBase(sqlServer)
{
    [Fact]
    public async Task Should_KeepAddressesOfConvertedProspects_When_UpgradingTheDirectory()
    {
        await using OrderingDbContext db = CreateContext();
        await db.Database.MigrateAsync("AddAssignedRanges");
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO Regions (Name, NormalizedName) VALUES ('Leinster', 'LEINSTER');
            INSERT INTO Counties (RegionId, Name, NormalizedName) VALUES (SCOPE_IDENTITY(), 'Wicklow', 'WICKLOW');
            INSERT INTO Towns (CountyId, Name, NormalizedName) VALUES (SCOPE_IDENTITY(), 'Rathdrum', 'RATHDRUM');
            DECLARE @town int = SCOPE_IDENTITY();
            INSERT INTO Customers (Name, NormalizedName, IsProspect) VALUES ('Shop', 'SHOP', 0), ('Vet', 'VET', 1);
            INSERT INTO Locations (CustomerId, TownId, Name, NormalizedName)
            SELECT Id, @town, Name, NormalizedName FROM Customers;
            INSERT INTO Prospects (SubmissionId, RepId, Name, TownId, CreatedAtUtc, Revision, Address, LocationId, ConvertedAtUtc)
            SELECT NEWID(), 'colm', Name, @town, {FixedUtcNow.UtcDateTime}, 1, '12 Main Street', Id,
                CASE WHEN Name = 'Shop' THEN {FixedUtcNow.UtcDateTime} END
            FROM Locations;
            """);

        await db.Database.MigrateAsync();

        var addresses = await db.Locations.AsNoTracking().ToDictionaryAsync(l => l.Name, l => l.Address);
        Assert.Equal("12 Main Street", addresses["Shop"]);
        Assert.Null(addresses["Vet"]);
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
    public async Task Should_UndoNobodysThresholdUnseen_When_TwoPeopleSetOneForALocationAtOnce()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        Guid product = (await new CatalogStore(db, TimeProvider.System).TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int location = (await customers.AddLocationAsync(customer, "Shop", town)).Location!.Id;
        int large = (await new LocationProfileStore(db).AddAsync("Large pharmacy"))!.Id;
        db.LocationProfileLinks.Add(new LocationProfileLink { LocationId = location, ProfileId = large });
        await db.SaveChangesAsync();

        // Nobody set one before, so both saw none. Then both saw the same one.
        OwnThreshold? seen = null;
        for (int round = 0; round < 5; round++)
        {
            decimal[] wanted = [2 * round + 1.5m, 2 * round + 2.5m];
            SetLocationThresholdStatus[] results =
                await Task.WhenAll(wanted.Select(threshold => SetAsync(threshold, seen)));

            Assert.Equal(
                [SetLocationThresholdStatus.Saved, SetLocationThresholdStatus.ThresholdChanged], results.Order());
            seen = (await new LocationThresholdStore(db, new LocationSetupStore(db))
                .FindAsync(customer, location, product))!.Threshold.Own;
            Assert.Equal(wanted[Array.IndexOf(results, SetLocationThresholdStatus.Saved)], seen!.Threshold);
        }

        // The profile can no longer change what is low there, and says so.
        Assert.Equal(
            new LocationProfileImpact(1, 0),
            await new LocationProfileStore(db).PreviewThresholdAsync(large, product, 50m));

        async Task<SetLocationThresholdStatus> SetAsync(decimal threshold, OwnThreshold? replaces)
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new LocationThresholdStore(own, new LocationSetupStore(own)).SetAsync(
                customer, location, product, threshold, UnitOfMeasure.Each, replaces);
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
        Assert.Equal(6m, Assert.Single(overview.Thresholds).FromProfiles?.Value);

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
}
