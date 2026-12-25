using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.UnitTests;

public sealed class BatchReversalStoreTests : IAsyncLifetime
{
    private static readonly StaffMember _colm = new("rep-colm", "Colm", null);
    private static readonly StaffMember _aoife = new("rep-aoife", "Aoife", null);
    private static readonly StaffMember _brian = new("rep-brian", "Brian", null);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 25, 9, 0, 0, TimeSpan.Zero));
    private readonly HashSet<string> _reps = [_colm.Id, _aoife.Id, _brian.Id];
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CoverageStore _coverage = null!;
    private BatchStore _batches = null!;
    private BatchReversalStore _store = null!;
    private int _wicklow;
    private int _rathdrum;
    private int _direct;
    private int _derived;
    private int _other;

    // Colm holds Wicklow, and also has one of its three locations by itself.
    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        var geography = new GeographyStore(_db);
        var customers = new CustomerStore(_db);
        _coverage = new CoverageStore(_db, geography, new RepStore(_db), _clock);
        _batches = new BatchStore(_db, _coverage, new RepStore(_db), _clock);
        _store = new BatchReversalStore(_db, _batches, _clock);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        _wicklow = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        _rathdrum = (await geography.AddAsync("Rathdrum", region, _wicklow)).Place!.Id;
        int murphy = (await customers.AddAsync("Murphy Group"))!.Id;
        _direct = (await customers.AddLocationAsync(murphy, "A direct", _rathdrum)).Location!.Id;
        _derived = (await customers.AddLocationAsync(murphy, "B derived", _rathdrum)).Location!.Id;
        _other = (await customers.AddLocationAsync(murphy, "C other", _rathdrum)).Location!.Id;
        await AssignAsync(CoverageLevel.County, _wicklow, _colm);
        await AssignAsync(CoverageLevel.Location, _direct, _colm);
        _clock.Advance(TimeSpan.FromDays(1));
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_RestoreHowEachLocationWasAssigned_When_NothingChangedSince()
    {
        int batch = await ReassignAsync(_colm, _aoife, _direct, _derived);

        IReadOnlyList<BatchReturn> returns = await PreviewAsync(batch);
        Assert.All(returns, item => Assert.Equal(BatchReturnState.Unchanged, item.State));
        Assert.Equal(["Aoife via A direct", "Aoife via B derived"], returns.Select(item => Text(item.Owner)));
        Assert.Equal(["Colm via A direct", "Colm via Wicklow"], returns.Select(item => Text(item.ReturnsTo)));
        int before = await _db.TerritoryAssignments.CountAsync();

        OwnedLocations returned = Assert.Single((await ReverseAsync(batch, returns))!);

        Assert.Equal((_colm.Id, "Colm", 2), (returned.RepId, returned.RepName, returned.Count));
        Assert.Equal("Colm via A direct", await OwnerAsync(_direct));
        Assert.Equal("Colm via Wicklow", await OwnerAsync(_derived));

        // Nothing was removed: both of the batch's rows ended, and one was added.
        DateTimeOffset now = _clock.GetUtcNow();
        Assert.Equal(before + 1, await _db.TerritoryAssignments.CountAsync());
        Assert.All(
            await _db.TerritoryAssignments.AsNoTracking().Where(a => a.BatchId == batch).ToListAsync(),
            a => Assert.Equal(now, a.EndedAtUtc));
        TerritoryAssignment restored = await _db.TerritoryAssignments.AsNoTracking()
            .SingleAsync(a => a.LocationId == _direct && a.EndedAtUtc == null);
        Assert.Equal((now, "reverser", null), (restored.AssignedAtUtc, restored.AssignedById, restored.BatchId));
        BatchReversal reversal = await _db.BatchReversals.AsNoTracking().SingleAsync();
        Assert.Equal(
            (batch, now, "reverser", 2),
            (reversal.BatchId, reversal.ReversedAtUtc, reversal.ReversedById, reversal.LocationCount));
        BatchDetails details = (await _batches.FindAsync(batch))!;
        Assert.Equal((2, 2), (details.Batch.Locations, details.Locations.Count));
        Assert.Equal(new ReversalSummary(now, 2), Assert.Single(details.Reversals));

        // Aoife stays in the history as an owner before.
        LocationHistory history = (await _coverage.FindLocationCoverageAsync(_derived))!.History;
        Assert.Equal(
            [("Aoife", AssignmentEffect.OwnerBefore), ("Colm", AssignmentEffect.OwnerNow)],
            history.Assignments.Select(period => (period.RepName, period.Effect)));
        Assert.Equal(RepOwnership.Former, await _coverage.ReadOwnershipAsync(_derived, _aoife.Id));
    }

    [Fact]
    public async Task Should_FlagButStillOffer_When_ALocationIsReassignedSince()
    {
        int batch = await ReassignAsync(_colm, _aoife, _direct, _derived);
        await AssignAsync(CoverageLevel.Location, _direct, _brian);

        IReadOnlyList<BatchReturn> returns = await PreviewAsync(batch);

        Assert.Equal(
            [BatchReturnState.ChangedSince, BatchReturnState.Unchanged], returns.Select(item => item.State));
        Assert.Equal("Brian via A direct", Text(returns[0].Owner));
        Assert.NotNull(await ReverseAsync(batch, [returns[1]]));
        Assert.Equal("Brian via A direct", await OwnerAsync(_direct));
        Assert.NotNull(await ReverseAsync(batch, [returns[0]]));
        Assert.Equal("Colm via A direct", await OwnerAsync(_direct));
        Assert.Equal(2, (await _batches.FindAsync(batch))!.Reversals.Count);

        // There is nothing left to return.
        Assert.All(await PreviewAsync(batch), item =>
            Assert.Equal((BatchReturnState.SameOwner, null), (item.State, item.Key)));
    }

    [Fact]
    public async Task Should_FlagWhoGetsIt_When_TheAreaHasAnotherOwnerNow()
    {
        int batch = await ReassignAsync(_colm, _aoife, _direct, _derived);
        await AssignAsync(CoverageLevel.Town, _rathdrum, _brian);

        // The one that was assigned by itself does not follow the area.
        IReadOnlyList<BatchReturn> returns = await PreviewAsync(batch);
        Assert.Equal([BatchReturnState.Unchanged, BatchReturnState.AreaChanged], returns.Select(item => item.State));
        Assert.Equal("Brian via Rathdrum", Text(returns[1].ReturnsTo));

        await AssignAsync(CoverageLevel.Town, _rathdrum, _aoife);
        Assert.Equal(BatchReturnState.SameOwner, (await PreviewAsync(batch))[1].State);

        // What the manager was shown before no longer holds, so not even the other one is returned.
        Assert.Null(await ReverseAsync(batch, returns));
        Assert.Equal("Aoife via A direct", await OwnerAsync(_direct));
        Assert.Empty(await _db.BatchReversals.ToListAsync());
    }

    [Fact]
    public async Task Should_NotOfferIt_When_ItWouldGoToSomeoneWhoIsNoLongerARep()
    {
        int batch = await ReassignAsync(_colm, _aoife, _direct, _derived);
        IReadOnlyList<BatchReturn> before = await PreviewAsync(batch);
        _reps.Remove(_colm.Id);

        Assert.All(await PreviewAsync(batch), item =>
            Assert.Equal((BatchReturnState.NotARep, null), (item.State, item.Key)));
        Assert.Null(await ReverseAsync(batch, before));

        // Once someone else has Colm's area, the location that followed it can go to them.
        await AssignAsync(CoverageLevel.County, _wicklow, _brian);
        Assert.Equal(
            [BatchReturnState.NotARep, BatchReturnState.AreaChanged],
            (await PreviewAsync(batch)).Select(item => item.State));
    }

    [Fact]
    public async Task Should_LeaveItUnassigned_When_NobodyHasTheAreaAnyMore()
    {
        int batch = await ReassignAsync(_colm, _aoife, _derived);
        await _db.TerritoryAssignments.Where(a => a.CountyId == _wicklow)
            .ExecuteUpdateAsync(a => a.SetProperty(x => x.EndedAtUtc, _clock.GetUtcNow()));

        BatchReturn item = Assert.Single(await PreviewAsync(batch));
        Assert.Equal((BatchReturnState.AreaChanged, null), (item.State, item.ReturnsTo));
        OwnedLocations returned = Assert.Single((await ReverseAsync(batch, [item]))!);

        Assert.Equal((null, 1), (returned.RepId, returned.Count));
        Assert.Null(await OwnerAsync(_derived));
    }

    [Fact]
    public async Task Should_StillReverseTheEarlierBatch_When_ALaterOneWasReversedFirst()
    {
        int first = await ReassignAsync(_colm, _aoife, _direct, _derived);
        int second = await ReassignAsync(_aoife, _brian, _direct, _derived);
        Assert.All(await PreviewAsync(first), item => Assert.Equal(BatchReturnState.ChangedSince, item.State));

        Assert.NotNull(await ReverseAsync(second, await PreviewAsync(second)));

        Assert.Equal("Aoife via B derived", await OwnerAsync(_derived));
        Assert.Equal(2, (await _batches.FindAsync(first))!.Batch.Locations);
        IReadOnlyList<BatchReturn> returns = await PreviewAsync(first);
        Assert.All(returns, item => Assert.Equal(BatchReturnState.Unchanged, item.State));
        Assert.NotNull(await ReverseAsync(first, returns));
        Assert.Equal("Colm via A direct", await OwnerAsync(_direct));
        Assert.Equal("Colm via Wicklow", await OwnerAsync(_derived));
    }

    [Fact]
    public async Task Should_RestoreTheAssignment_When_TheLocationHasNoneOfItsOwnAnyMore()
    {
        int first = await ReassignAsync(_colm, _aoife, _derived);
        int second = await ReassignAsync(_aoife, _brian, _derived);
        Assert.NotNull(await ReverseAsync(first, await PreviewAsync(first)));
        Assert.Equal("Colm via Wicklow", await OwnerAsync(_derived));

        BatchReturn item = Assert.Single(await PreviewAsync(second));
        Assert.Equal(BatchReturnState.ChangedSince, item.State);
        Assert.NotNull(await ReverseAsync(second, [item]));

        Assert.Equal("Aoife via B derived", await OwnerAsync(_derived));
    }

    [Fact]
    public async Task Should_ChangeNothing_When_AKeyOrTheBatchIsUnknown()
    {
        int batch = await ReassignAsync(_colm, _aoife, _derived);
        int another = await ReassignAsync(_colm, _aoife, _other);
        BatchReturn mine = Assert.Single(await PreviewAsync(batch));
        BatchReturn theirs = Assert.Single(await PreviewAsync(another));

        Assert.Null(await ReverseAsync(batch, [mine, theirs]));
        Assert.Null(await _store.ReverseAsync(batch, _reps, ["1"], "reverser"));
        Assert.Null(await ReverseAsync(9999, [mine]));
        Assert.Null(await _store.PreviewAsync(9999, _reps));
        Assert.Equal("Aoife via B derived", await OwnerAsync(_derived));

        // Sending the same reversal twice does it once.
        Assert.NotNull(await ReverseAsync(batch, [mine, mine]));
        Assert.Null(await ReverseAsync(batch, [mine]));
        Assert.Equal(1, (await _db.BatchReversals.AsNoTracking().SingleAsync()).LocationCount);
    }

    private async Task<int> ReassignAsync(StaffMember from, StaffMember to, params int[] locations)
    {
        int id = (await _batches.ReassignAsync("Paternity cover", from.Id, to, locations, "manager"))!.Value;
        _clock.Advance(TimeSpan.FromDays(1));
        return id;
    }

    private async Task<IReadOnlyList<BatchReturn>> PreviewAsync(int batch) =>
        (await _store.PreviewAsync(batch, _reps))!.Locations;

    private async Task<IReadOnlyList<OwnedLocations>?> ReverseAsync(int batch, IEnumerable<BatchReturn> returns)
    {
        _clock.Advance(TimeSpan.FromHours(1));
        return await _store.ReverseAsync(batch, _reps, [.. returns.Select(item => item.Key!)], "reverser");
    }

    private async Task AssignAsync(CoverageLevel level, int id, StaffMember rep)
    {
        var place = new PlaceKey(level, id);
        AssignmentImpact impact = (await _coverage.PreviewAsync(place, rep.Id))!;
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            place, rep, "manager", [.. impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count))]));
        _clock.Advance(TimeSpan.FromHours(1));
    }

    private async Task<string?> OwnerAsync(int location) => Text(
        (await _coverage.FindAsync(new PlaceKey(CoverageLevel.Location, location)))![^1].Owner);

    private static string? Text(EffectiveOwner? owner) => owner is null ? null : $"{owner.RepName} via {owner.ViaName}";
}
