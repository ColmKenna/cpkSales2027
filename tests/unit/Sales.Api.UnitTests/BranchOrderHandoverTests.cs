using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Tablet;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

/// <summary>
///     Colm syncs at 9:00 on Thursday 8 October and builds an order at 10:00 for branches of a chain, without a connection.
///     Whatever happens on the website happens at 11:00, just before the order arrives.
/// </summary>
public sealed class BranchOrderHandoverTests : IAsyncLifetime
{
    private static readonly StaffMember Aoife = new("rep-aoife", "Aoife", null);
    private static readonly StaffMember Colm = new("rep-colm", "Colm", null);
    private static readonly DateTimeOffset Ten = new(2026, 10, 8, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(Ten.AddHours(-1));
    private readonly Guid _snapshot = Guid.NewGuid(), _submission = Guid.NewGuid();
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CoverageStore _coverage = null!;
    private MultiBranchOrderStore _website = null!;
    private BranchOrderHandoverStore _handovers = null!;
    private int _customer, _town, _master, _arklow, _bray, _carlow;
    private Guid _balm, _gauze;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        _town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        _customer = (await new CustomerStore(_db).AddAsync("Murphy Group"))!.Id;
        _coverage = new CoverageStore(_db, geography, new RepStore(_db), _clock);
        var calendar = new BusinessCalendar(_clock);
        var products = new RepProductStore(_db, _clock);
        _website = new MultiBranchOrderStore(
            _db, _coverage, new ChainStore(_db, _coverage, products, calendar), products, calendar, _clock);
        _handovers = new BranchOrderHandoverStore(_db, _coverage, _clock);
        _master = await AddLocationAsync("Head office", null);
        _arklow = await AddLocationAsync("Arklow", _master);
        _bray = await AddLocationAsync("Bray", _master);
        _carlow = await AddLocationAsync("Carlow", _master);
        await AssignAsync(Colm);
        _balm = await AddProductAsync("Balm");
        _gauze = await AddProductAsync("Gauze");
        _db.RepSnapshots.Add(new RepSnapshot
        {
            Id = _snapshot, RepId = Colm.Id, TakenAtUtc = _clock.GetUtcNow(), LocationIds = [_master]
        });
        await _db.SaveChangesAsync();
        _clock.Advance(TimeSpan.FromHours(2));
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_StartTheOrderOnTheWebsite_When_TheRepHasNoneThere()
    {
        Assert.Empty(await SendAsync([_arklow, _bray], Line(_balm, 24m, (_bray, 12m)), Line(_gauze, 0m, (_arklow, 3m))));

        OpenMultiBranchOrder order = await ReadAsync();
        Assert.Equal([_arklow, _bray], order.ChosenIds);
        Assert.Equal((24m, 12m), (Quantity(order, _balm, _arklow), Quantity(order, _balm, _bray)));
        Assert.Equal((3m, 0m), (Quantity(order, _gauze, _arklow), Quantity(order, _gauze, _bray)));
        Assert.Equal(Ten, await _db.MultiBranchOrders.Select(o => o.StartedAtUtc).SingleAsync());
    }

    [Fact]
    public async Task Should_ChangeNothing_When_TheSameOrderArrivesAgain()
    {
        await SendAsync([_arklow], Line(_balm, 24m));
        Assert.Equal(MultiBranchStatus.Done,
            await _website.SetLineAsync(_master, Colm.Id, _balm, 6m, UnitOfMeasure.Each, []));

        Assert.Empty(await SendAsync([_arklow], Line(_balm, 24m)));
        Assert.Equal(6m, Quantity(await ReadAsync(), _balm, _arklow));

        // Also when the rep finished or deleted the one on the website in the meantime.
        await _db.MultiBranchOrders.ExecuteDeleteAsync();
        await SendAsync([_arklow], Line(_balm, 24m));
        Assert.False((await ReadAsync()).IsStarted);
        Assert.Single(_db.BranchOrderHandovers);
    }

    [Fact]
    public async Task Should_KeepWhatTheWebsiteHas_When_TheRepStartedAnOrderThereToo()
    {
        Guid tea = await AddProductAsync("Tea");
        await _website.SetBranchesAsync(_master, Colm.Id, [_arklow, _bray]);
        await SetAsync(_balm, 5m, (_bray, 7m));
        await SetAsync(_gauze, 2m);
        int revision = (await ReadAsync()).Revision;

        // Bray is on both, Arklow only on the website and Carlow only on the tablet.
        Assert.Equal([CaptureChange.OrderMerged], await SendAsync([_bray, _carlow], Line(_balm, 24m), Line(tea, 1m)));

        OpenMultiBranchOrder order = await ReadAsync();
        Assert.True(order.Revision > revision);
        Assert.Equal([_arklow, _bray, _carlow], order.ChosenIds.Order());
        AssertQuantities(order, _balm, 5m, 24m, 24m);
        AssertQuantities(order, _gauze, 2m, 2m, 0m);
        AssertQuantities(order, tea, 0m, 1m, 1m);
    }

    [Fact]
    public async Task Should_DropOnlyTheOtherBranchesQuantity_When_TheProductIsSoldByAnotherUnitNow()
    {
        await _website.SetBranchesAsync(_master, Colm.Id, [_arklow, _bray]);
        await SetAsync(_balm, 5m);
        await SendAsync([_bray], new CapturedBranchLine(_balm, 2.5m, UnitOfMeasure.Kilogram, []));

        AssertQuantities(await ReadAsync(), _balm, 0m, 2.5m, null);
    }

    [Fact]
    public async Task Should_SaveTheOrderAndSayWhatChanged_When_TheChainIsNoLongerTheReps()
    {
        await AssignAsync(Aoife);
        _db.PermanentClosures.Add(new PermanentClosure
        {
            LocationId = _bray, ClosedById = "office", ClosedAtUtc = _clock.GetUtcNow()
        });
        await _db.SaveChangesAsync();
        await _db.Locations.Where(l => l.Id == _carlow)
            .ExecuteUpdateAsync(l => l.SetProperty(x => x.MasterLocationId, (int?)null));

        CaptureChange[] changes = [CaptureChange.LocationReassigned, CaptureChange.BranchesLeft];
        Assert.Equal(changes, await SendAsync([_arklow, _bray, _carlow], Line(_balm, 24m)));
        // The answer stays the same, whatever happens after the first.
        await AssignAsync(Colm);
        Assert.Equal(changes, await SendAsync([_arklow, _bray, _carlow], Line(_balm, 24m)));

        OpenMultiBranchOrder order = await ReadAsync();
        Assert.True(order.IsStarted);
        Assert.Equal(24m, Quantity(order, _balm, _arklow));
    }

    [Fact]
    public async Task Should_RefuseTheOrder_When_ItCannotComeFromTheRepsTablet()
    {
        Assert.Equal(HandoverStatus.NotInSnapshot, await StatusAsync(Aoife, _master, Order()));
        Assert.Equal(HandoverStatus.NotInSnapshot, await StatusAsync(Colm, _arklow, Order()));
        Assert.Equal(HandoverStatus.Unknown, await StatusAsync(Colm, _master, Order() with { BranchIds = [_arklow, 987] }));
        Assert.Equal(HandoverStatus.Unknown,
            await StatusAsync(Colm, _master, Order() with { Lines = [Line(Guid.NewGuid(), 1m)] }));
        Assert.Empty(_db.MultiBranchOrders);

        Guid second = Guid.NewGuid();
        _db.RepSnapshots.Add(new RepSnapshot
        {
            Id = second, RepId = Colm.Id, TakenAtUtc = Ten.AddHours(-1), LocationIds = [_master]
        });
        await _db.SaveChangesAsync();
        Assert.Equal(HandoverStatus.Saved, await StatusAsync(Colm, _master, Order()));
        Assert.Equal(HandoverStatus.SavedDifferently,
            await StatusAsync(Colm, _master, Order() with { Captured = new OfflineCapture(second, Ten) }));

        CapturedBranchOrder Order() =>
            new(_submission, new OfflineCapture(_snapshot, Ten), [_arklow], [Line(_balm, 1m)]);

        async Task<HandoverStatus> StatusAsync(StaffMember rep, int master, CapturedBranchOrder order) =>
            (await _handovers.SaveAsync(master, rep.Id, order)).Status;
    }

    /// <summary>Sends the order as the tablet does, in a context of its own like every request, and returns what changed.</summary>
    private async Task<CaptureChange[]> SendAsync(int[] branches, params CapturedBranchLine[] lines)
    {
        _db.ChangeTracker.Clear();
        HandoverResult result = await _handovers.SaveAsync(_master, Colm.Id,
            new CapturedBranchOrder(_submission, new OfflineCapture(_snapshot, Ten), branches, lines));
        _db.ChangeTracker.Clear();
        Assert.Equal(HandoverStatus.Saved, result.Status);
        return [.. result.Saved!.Changes];
    }

    private static CapturedBranchLine Line(Guid product, decimal quantity, params (int Branch, decimal Quantity)[] own) =>
        new(product, quantity, UnitOfMeasure.Each, [.. own.Select(o => new BranchQuantity(o.Branch, o.Quantity))]);

    private async Task SetAsync(Guid product, decimal quantity, params (int Branch, decimal Quantity)[] own) =>
        Assert.Equal(MultiBranchStatus.Done, await _website.SetLineAsync(_master, Colm.Id, product, quantity,
            UnitOfMeasure.Each, [.. own.Select(o => new BranchQuantity(o.Branch, o.Quantity))]));

    private async Task<OpenMultiBranchOrder> ReadAsync()
    {
        (MultiBranchStatus status, OpenMultiBranchOrder? order) = await _website.ReadAsync(_master, Colm.Id);
        Assert.Equal(MultiBranchStatus.Done, status);
        return order!;
    }

    private void AssertQuantities(
        OpenMultiBranchOrder order, Guid product, decimal arklow, decimal bray, decimal? carlow)
    {
        Assert.Equal((arklow, bray), (Quantity(order, product, _arklow), Quantity(order, product, _bray)));
        if (carlow is not null)
            Assert.Equal(carlow, Quantity(order, product, _carlow));
    }

    private static decimal Quantity(OpenMultiBranchOrder order, Guid product, int branch)
    {
        var line = order.Lines.Single(l => l.ProductId == product);
        return line.Adjustments.FirstOrDefault(own => own.BranchId == branch)?.Quantity ?? line.Quantity;
    }

    private async Task<Guid> AddProductAsync(string name) =>
        (await new CatalogStore(_db, _clock).TryAddAsync(name.ToUpperInvariant(), name, 2m)).Item!.Id;

    private async Task<int> AddLocationAsync(string name, int? master)
    {
        int location = (await new CustomerStore(_db).AddLocationAsync(_customer, name, _town)).Location!.Id;
        if (master is not null)
            Assert.Equal(SetLocationSetupStatus.Saved, await new LocationSetupStore(_db).SetAsync(
                _customer, location, new LocationSetup(null, [], master), new LocationSetup(null, [], null)));
        return location;
    }

    private async Task AssignAsync(StaffMember rep)
    {
        var place = new PlaceKey(CoverageLevel.Location, _master);
        AssignmentImpact impact = (await _coverage.PreviewAsync(place, rep.Id))!;
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            place, rep, "manager", [.. impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count))]));
    }
}
