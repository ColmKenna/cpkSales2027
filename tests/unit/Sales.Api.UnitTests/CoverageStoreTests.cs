using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.UnitTests;

public sealed class CoverageStoreTests : IAsyncLifetime
{
    private static readonly StaffMember Colm = new("rep-colm", "Colm", "colm@example.com");
    private static readonly StaffMember Aoife = new("rep-aoife", "Aoife", "aoife@example.com");
    private static readonly StaffMember Brian = new("rep-brian", "Brian", "brian@example.com");

    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CoverageStore _store = null!;
    private PlaceKey _leinster;
    private PlaceKey _wicklow;
    private PlaceKey _rathdrum;
    private PlaceKey _arklow;
    private int _customerId;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _store = StoreOn(_db);
        var geography = new GeographyStore(_db);
        _leinster = new PlaceKey(CoverageLevel.Region, (await geography.AddAsync("Leinster", null, null)).Place!.Id);
        _wicklow = new PlaceKey(
            CoverageLevel.County, (await geography.AddAsync("Wicklow", _leinster.Id, null)).Place!.Id);
        _rathdrum = await AddTownAsync("Rathdrum");
        _arklow = await AddTownAsync("Arklow");
        _customerId = (await new CustomerStore(_db).AddAsync("Murphy Group"))!.Id;

        async Task<PlaceKey> AddTownAsync(string name) =>
            new(CoverageLevel.Town, (await geography.AddAsync(name, _leinster.Id, _wicklow.Id)).Place!.Id);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_MoveOnlyTheTown_When_ItsCountyBelongsToAnotherRep()
    {
        await AddLocationsAsync(_rathdrum, 23);
        await AddLocationsAsync(_arklow, 2);
        await AssignAsync(_wicklow, Colm);

        AssignmentImpact impact = (await _store.PreviewAsync(_rathdrum, Aoife.Id))!;
        Assert.Equal([new OwnedLocations(Colm.Id, "Colm", 23)], impact.Moving);
        Assert.Equal((0, 0), (impact.Unchanged, impact.Excepted.Count));
        Assert.Equal("Colm", (await OwnerAsync(_rathdrum))!.RepName);

        await AssignAsync(_rathdrum, Aoife);

        TerritoryPage towns = (await _store.ListAsync(_leinster.Id, _wicklow.Id, null))!;
        Assert.Equal(
            [("Arklow", "Colm via Wicklow"), ("Rathdrum", "Aoife via Rathdrum")],
            towns.Items.Select(town => (town.Name, Describe(town.Owner))));
        TerritoryPage rathdrum = (await _store.ListLocationsAsync(_rathdrum.Id, null))!;
        Assert.Equal(23, rathdrum.Items.Count);
        Assert.All(rathdrum.Items, location => Assert.Equal("Aoife via Rathdrum", Describe(location.Owner)));
        TerritoryPage arklow = (await _store.ListLocationsAsync(_arklow.Id, null))!;
        Assert.All(arklow.Items, location => Assert.Equal("Colm via Wicklow", Describe(location.Owner)));
    }

    [Fact]
    public async Task Should_LetTheMostSpecificAssignmentWin_When_EveryLevelIsAssigned()
    {
        PlaceKey shop = (await AddLocationsAsync(_rathdrum, 1))[0];
        Assert.Null(await OwnerAsync(shop));

        await AssignAsync(_leinster, Colm);
        Assert.Equal("Colm via Leinster", Describe(await OwnerAsync(shop)));
        await AssignAsync(_wicklow, Aoife);
        Assert.Equal("Aoife via Wicklow", Describe(await OwnerAsync(shop)));
        await AssignAsync(_rathdrum, Brian);
        Assert.Equal("Brian via Rathdrum", Describe(await OwnerAsync(shop)));
        await AssignAsync(shop, Colm);
        Assert.Equal("Colm via Shop 00", Describe(await OwnerAsync(shop)));

        // The broader assignments are untouched, and replacing one does not reach what is assigned below it.
        await AssignAsync(_leinster, Brian);
        Assert.Equal("Colm via Shop 00", Describe(await OwnerAsync(shop)));
        Assert.Equal("Aoife via Wicklow", Describe(await OwnerAsync(_wicklow)));
    }

    [Fact]
    public async Task Should_SeparateMovingUnchangedAndExcepted_When_ThePlaceIsPartlyAssigned()
    {
        PlaceKey[] rathdrum = await AddLocationsAsync(_rathdrum, 5);
        await AddLocationsAsync(_arklow, 3);
        await AssignAsync(_rathdrum, Aoife);
        await AssignAsync(rathdrum[0], Brian);

        AssignmentImpact region = (await _store.PreviewAsync(_leinster, Colm.Id))!;
        Assert.Equal([new OwnedLocations(null, null, 3)], region.Moving);
        Assert.Equal(
            [new OwnedLocations(Aoife.Id, "Aoife", 4), new OwnedLocations(Brian.Id, "Brian", 1)], region.Excepted);

        AssignmentImpact town = (await _store.PreviewAsync(_rathdrum, Brian.Id))!;
        Assert.Equal([new OwnedLocations(Aoife.Id, "Aoife", 4)], town.Moving);
        Assert.Equal([new OwnedLocations(Brian.Id, "Brian", 1)], town.Excepted);

        await AssignAsync(_leinster, Colm);
        AssignmentImpact county = (await _store.PreviewAsync(_wicklow, Colm.Id))!;
        Assert.Empty(county.Moving);
        Assert.Equal(3, county.Unchanged);

        AssignmentImpact shop = (await _store.PreviewAsync(rathdrum[0], Aoife.Id))!;
        Assert.Equal([new OwnedLocations(Brian.Id, "Brian", 1)], shop.Moving);
        Assert.Empty(shop.Excepted);
    }

    [Fact]
    public async Task Should_KeepEveryAssignmentInTheHistory_When_RepsChange()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero));
        CoverageStore store = StoreOn(_db, clock);
        DateTimeOffset start = clock.GetUtcNow();
        Assert.Equal(AssignStatus.Assigned, await store.AssignAsync(_wicklow, Colm, "manager-1", []));
        clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(AssignStatus.Assigned, await store.AssignAsync(_wicklow, Aoife, "manager-2", []));
        clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(AssignStatus.Assigned, await store.AssignAsync(_wicklow, Aoife, "manager-3", []));

        var history = await _db.TerritoryAssignments.AsNoTracking().OrderBy(a => a.Id)
            .Select(a => new { a.CountyId, a.RepId, a.AssignedById, a.AssignedAtUtc, a.EndedAtUtc })
            .ToListAsync();

        Assert.Equal(
            [
                new { CountyId = (int?)_wicklow.Id, RepId = Colm.Id, AssignedById = "manager-1", AssignedAtUtc = start, EndedAtUtc = (DateTimeOffset?)start.AddDays(1) },
                new { CountyId = (int?)_wicklow.Id, RepId = Aoife.Id, AssignedById = "manager-2", AssignedAtUtc = start.AddDays(1), EndedAtUtc = (DateTimeOffset?)null }
            ],
            history);
    }

    [Fact]
    public async Task Should_ShowEveryAssignmentAndItsEffect_When_ReadingALocationsCoverage()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        _store = StoreOn(_db, clock);
        DateTimeOffset start = clock.GetUtcNow();
        PlaceKey[] shops = await AddLocationsAsync(_rathdrum, 2);
        Assert.Empty((await _store.FindLocationCoverageAsync(shops[0].Id))!.History.Assignments);

        PlaceKey[] places = [_wicklow, _rathdrum, _leinster, _arklow, shops[1], _rathdrum];
        StaffMember[] reps = [Colm, Aoife, Brian, Brian, Colm, Brian];
        foreach ((PlaceKey place, StaffMember rep) in places.Zip(reps))
        {
            await AssignAsync(place, rep);
            clock.Advance(TimeSpan.FromDays(1));
        }

        LocationCoverage coverage = (await _store.FindLocationCoverageAsync(shops[0].Id))!;

        // Neither Arklow nor the other shop is part of it, and Leinster came after more specific assignments.
        Assert.Equal("Brian via Rathdrum", Describe(coverage.Path[^1].Owner));
        Assert.Equal(
            [
                new(Brian.Id, "Brian", CoverageLevel.Town, "Rathdrum", start.AddDays(5), null, AssignmentEffect.OwnerNow),
                new(Brian.Id, "Brian", CoverageLevel.Region, "Leinster", start.AddDays(2), null, AssignmentEffect.NeverOwner),
                new(Aoife.Id, "Aoife", CoverageLevel.Town, "Rathdrum", start.AddDays(1), start.AddDays(5), AssignmentEffect.OwnerBefore),
                new AssignmentPeriod(Colm.Id, "Colm", CoverageLevel.County, "Wicklow", start, null, AssignmentEffect.OwnerBefore)
            ],
            coverage.History.Assignments);
        Assert.Empty(coverage.History.TownMoves);
    }

    [Fact]
    public async Task Should_ChangeNothing_When_TheMovesAreNotTheOnesAgreedTo()
    {
        await AddLocationsAsync(_rathdrum, 2);
        await AssignAsync(_wicklow, Colm);
        ExpectedMove[] agreed = [new(Colm.Id, 2)];

        await AddLocationsAsync(_arklow, 1);
        Assert.Equal(AssignStatus.ImpactChanged, await _store.AssignAsync(_wicklow, Aoife, "manager", agreed));
        Assert.Equal(AssignStatus.ImpactChanged, await _store.AssignAsync(_wicklow, Aoife, "manager", []));
        Assert.Equal("Colm via Wicklow", Describe(await OwnerAsync(_arklow)));

        // A change elsewhere does not matter while the same locations move.
        Assert.Equal(AssignStatus.Assigned, await _store.AssignAsync(_rathdrum, Aoife, "manager", agreed));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_KeepTheOtherAssignment_When_AnotherManagerSavesFirst(bool isAssignedAlready)
    {
        await AddLocationsAsync(_rathdrum, 1);
        if (isAssignedAlready)
            await AssignAsync(_wicklow, Colm);
        ExpectedMove[] agreed = [new(isAssignedAlready ? Colm.Id : null, 1)];
        await using OrderingDbContext other = _database.CreateContext();
        bool hasRun = false;
        await using OrderingDbContext db = _database.CreateContext(new BeforeTransactionInterceptor(async () =>
        {
            if (hasRun)
                return;
            hasRun = true;
            Assert.Equal(AssignStatus.Assigned, await StoreOn(other).AssignAsync(_wicklow, Brian, "first", agreed));
        }));

        Assert.Equal(AssignStatus.ImpactChanged, await StoreOn(db).AssignAsync(_wicklow, Aoife, "second", agreed));

        Assert.True(hasRun);
        Assert.Equal("Brian via Wicklow", Describe(await OwnerAsync(_wicklow)));
        Assert.Equal(1, await _db.TerritoryAssignments.CountAsync(a => a.EndedAtUtc == null));
    }

    [Fact]
    public async Task Should_ShowTheLatestName_When_ARepIsAssignedAgain()
    {
        await AssignAsync(_rathdrum, Aoife);
        await AssignAsync(_arklow, Aoife with { Name = "Aoife Byrne" });

        Assert.Equal("Aoife Byrne", (await OwnerAsync(_rathdrum))!.RepName);
    }

    [Fact]
    public async Task Should_ListEveryLocationOnce_When_NamesRepeatAcrossPages()
    {
        const int total = 60;
        for (int i = 0; i < total; i++)
        {
            int customer = (await new CustomerStore(_db).AddAsync($"Customer {i}"))!.Id;
            await new CustomerStore(_db).AddLocationAsync(customer, "Main Street", _rathdrum.Id);
        }

        TerritoryPage first = (await _store.ListLocationsAsync(_rathdrum.Id, null))!;
        TerritoryPage second = (await _store.ListLocationsAsync(_rathdrum.Id, int.Parse(first.Next!)))!;

        Assert.Null(second.Next);
        Assert.Equal(total, first.Items.Concat(second.Items).Select(location => location.Customer).Distinct().Count());
        Assert.Equal(total, first.Items.Count + second.Items.Count);
    }

    [Fact]
    public async Task Should_FindNothing_When_ThePlaceDoesNotExist()
    {
        Assert.Null(await _store.FindLocationCoverageAsync(9999));
        foreach (CoverageLevel level in Enum.GetValues<CoverageLevel>())
        {
            var missing = new PlaceKey(level, 9999);

            Assert.Null(await _store.FindAsync(missing));
            Assert.Null(await _store.PreviewAsync(missing, Colm.Id));
            Assert.Equal(AssignStatus.PlaceNotFound, await _store.AssignAsync(missing, Colm, "manager", []));
        }
    }

    [Fact]
    public async Task Should_CheckCurrentOwnershipWithMostSpecificPrecedence_When_AssignmentsOverlap()
    {
        PlaceKey shop = (await AddLocationsAsync(_rathdrum, 1))[0];
        Assert.False(await _store.OwnsAsync(shop.Id, Colm.Id));
        Assert.False(await _store.OwnsAsync(int.MaxValue, Colm.Id));

        await AssignAsync(_leinster, Colm);
        Assert.True(await _store.OwnsAsync(shop.Id, Colm.Id));

        await AssignAsync(_wicklow, Aoife);
        Assert.False(await _store.OwnsAsync(shop.Id, Colm.Id));
        Assert.True(await _store.OwnsAsync(shop.Id, Aoife.Id));

        await AssignAsync(_rathdrum, Brian);
        Assert.False(await _store.OwnsAsync(shop.Id, Aoife.Id));
        Assert.True(await _store.OwnsAsync(shop.Id, Brian.Id));

        await AssignAsync(shop, Colm);
        Assert.False(await _store.OwnsAsync(shop.Id, Brian.Id));
        Assert.True(await _store.OwnsAsync(shop.Id, Colm.Id));

        // Replacing the location assignment makes Colm a former owner, not current.
        await AssignAsync(shop, Aoife);
        Assert.False(await _store.OwnsAsync(shop.Id, Colm.Id));
        Assert.True(await _store.OwnsAsync(shop.Id, Aoife.Id));

        var capture = new SqlCaptureInterceptor();
        await using OrderingDbContext observed = _database.CreateContext(capture);
        Assert.True(await StoreOn(observed).OwnsAsync(shop.Id, Aoife.Id));
        string sql = Assert.Single(capture.Commands);
        Assert.Contains("EndedAtUtc", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("IS NULL", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_DistinguishCurrentFormerOverriddenFormerAndNever_When_ReadingOwnership()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero));
        CoverageStore store = StoreOn(_db, clock);
        PlaceKey shop = (await AddLocationsAsync(_rathdrum, 1))[0];

        // Day 1: Colm owns Wicklow county -> owns shop.
        await AssignWithClockAsync(store, _wicklow, Colm);
        // Day 2: Aoife takes Rathdrum town -> Colm's county assignment is still active, but Colm is now Former for shop.
        clock.Advance(TimeSpan.FromDays(1));
        await AssignWithClockAsync(store, _rathdrum, Aoife);
        // Day 3: Brian takes Leinster region -> always shadowed by Rathdrum town, so Brian never owned shop.
        clock.Advance(TimeSpan.FromDays(1));
        await AssignWithClockAsync(store, _leinster, Brian);
        // Day 4: Brian's region assignment is replaced -> still overridden-former (Never) for shop.
        clock.Advance(TimeSpan.FromDays(1));
        await AssignWithClockAsync(store, _leinster, Colm);

        var capture = new SqlCaptureInterceptor();
        await using OrderingDbContext observed = _database.CreateContext(capture);
        CoverageStore observedStore = StoreOn(observed, clock);

        // Current owner returns in a single current-only query without reading assignment history.
        Assert.Equal(RepOwnership.Current, await observedStore.ReadOwnershipAsync(shop.Id, Aoife.Id));
        string currentSql = Assert.Single(capture.Commands);
        Assert.Contains("EndedAtUtc", currentSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("IS NULL", currentSql, StringComparison.OrdinalIgnoreCase);

        // Former owner via overridden ancestor assignment.
        Assert.Equal(RepOwnership.Former, await observedStore.ReadOwnershipAsync(shop.Id, Colm.Id));
        // Overridden-former owner (had region assignment, but town was always assigned to Aoife).
        Assert.Equal(RepOwnership.Never, await observedStore.ReadOwnershipAsync(shop.Id, Brian.Id));

        // Unrelated rep short-circuits after the current check, location/town-move lookups, and RepId check without loading full place history.
        capture.Commands.Clear();
        Assert.Equal(RepOwnership.Never, await observedStore.ReadOwnershipAsync(shop.Id, "rep-never"));
        Assert.Equal(4, capture.Commands.Count);
        Assert.Contains("RepId", capture.Commands[^1], StringComparison.OrdinalIgnoreCase);

        // Missing location returns Never.
        Assert.Equal(RepOwnership.Never, await observedStore.ReadOwnershipAsync(int.MaxValue, Aoife.Id));

        static async Task AssignWithClockAsync(CoverageStore coverage, PlaceKey place, StaffMember rep)
        {
            AssignmentImpact impact = (await coverage.PreviewAsync(place, rep.Id))!;
            Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
                place, rep, "manager", [.. impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count))]));
        }
    }

    private static string? Describe(EffectiveOwner? owner) =>
        owner is null ? null : $"{owner.RepName} via {owner.ViaName}";

    private static CoverageStore StoreOn(OrderingDbContext db, TimeProvider? clock = null) =>
        new(db, new GeographyStore(db), new RepStore(db), clock ?? TimeProvider.System);

    private async Task<EffectiveOwner?> OwnerAsync(PlaceKey place) => (await _store.FindAsync(place))![^1].Owner;

    private async Task AssignAsync(PlaceKey place, StaffMember rep)
    {
        AssignmentImpact impact = (await _store.PreviewAsync(place, rep.Id))!;
        Assert.Equal(AssignStatus.Assigned, await _store.AssignAsync(
            place, rep, "manager", [.. impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count))]));
    }

    private async Task<PlaceKey[]> AddLocationsAsync(PlaceKey town, int count)
    {
        var customers = new CustomerStore(_db);
        List<PlaceKey> added = [];
        for (int i = 0; i < count; i++)
            added.Add(new PlaceKey(
                CoverageLevel.Location,
                (await customers.AddLocationAsync(_customerId, $"Shop {i:D2}", town.Id)).Location!.Id));
        return [.. added];
    }
}
