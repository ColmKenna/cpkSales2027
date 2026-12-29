using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using Sales.Platform.IntegrationTests;

namespace Sales.Api.UnitTests;

public sealed class FreeOfChargeTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";
    private const LocationOrderState Pending = LocationOrderState.Pending;

    // The last evening of November in Ireland.
    private static readonly DateTimeOffset Start = new(2026, 11, 30, 20, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(Start);
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private DraftOrderStore _store = null!;
    private int _shop;
    private Guid _spf30;
    private Guid _balm;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _shop = (await customers.AddLocationAsync(customer, "Murphy's Pharmacy", town)).Location!.Id;
        var coverage = new CoverageStore(_db, geography, new RepStore(_db), _clock);
        Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, _shop), new StaffMember(Colm, "Colm", null), "manager",
            [new ExpectedMove(null, 1)]));
        var catalog = new CatalogStore(_db, _clock);
        _spf30 = (await catalog.TryAddAsync("SPF-30", "SPF30", 10m)).Item!.Id;
        _balm = (await catalog.TryAddAsync("BAL-1", "Balm", 4m)).Item!.Id;
        await MarkAsync(_spf30, ProductAvailability.Discontinuing);
        _store = new DraftOrderStore(
            _db, coverage, new RepProductStore(_db, _clock), TestCutOff.At(17, _clock), _clock);
        await AllowAsync(12);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_AddAFreeLineBesideThePaidOne_When_TheProductIsDiscontinuing()
    {
        int order = await StartAsync(6m);
        Assert.Equal(DraftOrderStatus.Done, await GiveAsync(order, 4m));

        DraftOrder read = await ReadAsync(order);
        Assert.Equal((12, 8m), (read.FreePerMonth, read.FreeRemaining));
        Assert.Equal([(6m, 10m, false, null), (4m, 0m, true, 12m)],
            read.Lines.Select(line => (line.Quantity, line.UnitPrice!.Value, line.IsFree, line.MostFree)));

        // Doing it again changes nothing, and neither line follows the other.
        int revision = await ReadRevisionAsync(order);
        Assert.Equal(DraftOrderStatus.Done, await GiveAsync(order, 4m));
        Assert.Equal(revision, await ReadRevisionAsync(order));
        await _store.SetLineAsync(new SetLineRequest(_shop, Colm, order, new OrderEntry(_spf30, 7m)));
        Assert.Equal([7m, 4m], (await ReadAsync(order)).Lines.Select(line => line.Quantity));
        await _store.RemoveLineAsync(_shop, Colm, order, _spf30);
        Assert.True(Assert.Single((await ReadAsync(order)).Lines).IsFree);
        Assert.Equal(DraftOrderStatus.Changed, (await _store.OverridePriceAsync(
            new PriceOverrideRequest(_shop, Colm, order, _spf30, 1m, "Nothing to lower"))).Status);
    }

    [Fact]
    public async Task Should_KeepToTheAllowance_When_SeveralOrdersHaveFreeLines()
    {
        int first = await StartAsync(6m), second = await StartAsync(6m);
        Assert.Equal(DraftOrderStatus.OverFreeAllowance, await GiveAsync(first, 13m));
        await GiveAsync(first, 8m);
        Assert.Equal(DraftOrderStatus.OverFreeAllowance, await GiveAsync(second, 5m));
        Assert.Equal(DraftOrderStatus.Done, await GiveAsync(second, 4m));
        Assert.Equal(0m, (await ReadAsync(second)).FreeRemaining);

        // Lowering gives back at once, also after the allowance itself shrinks.
        await GiveAsync(first, 6m);
        Assert.Equal(DraftOrderStatus.Done, await GiveAsync(second, 6m));
        await AllowAsync(5);
        Assert.Equal((0m, 6m), ((await ReadAsync(first)).FreeRemaining, FreeLineOf(await ReadAsync(first)).MostFree));
        Assert.Equal(DraftOrderStatus.OverFreeAllowance, await GiveAsync(first, 7m));
        Assert.Equal(DraftOrderStatus.Done, await GiveAsync(first, 3m));

        for (int i = 0; i < 2; i++)
            Assert.Equal(DraftOrderStatus.Done, await RemoveAsync(second));
        Assert.Equal(2m, (await ReadAsync(first)).FreeRemaining);
        await _store.DeleteAsync(_shop, Colm, first);
        Assert.Equal(5m, (await ReadAsync(second)).FreeRemaining);
    }

    [Theory]
    [InlineData(ProductAvailability.Active)]
    [InlineData(ProductAvailability.RunOut)]
    [InlineData(ProductAvailability.TemporarilyUnavailable)]
    [InlineData(ProductAvailability.Unavailable)]
    public async Task Should_OnlyLowerOrRemoveWhatIsFree_When_TheProductIsNotDiscontinuing(ProductAvailability now)
    {
        int order = await StartAsync(6m), other = await StartAsync(6m);
        await GiveAsync(order, 4m);

        await MarkAsync(_spf30, now);

        Assert.Equal(DraftOrderStatus.NotDiscontinuing, await GiveAsync(other, 1m));
        Assert.Equal(DraftOrderStatus.NotDiscontinuing, await GiveAsync(order, 5m));
        Assert.Equal(4m, FreeLineOf(await ReadAsync(order)).MostFree);
        Assert.Equal(DraftOrderStatus.Done, await GiveAsync(order, 3m));
        Assert.Equal(DraftOrderStatus.Done, await SubmitAsync(order, new(_spf30, 6m, 10m), new(_spf30, 3m, 0m)));
        Assert.Equal(DraftOrderStatus.Done, await RemoveAsync(order, Pending));
    }

    [Fact]
    public async Task Should_FixThePriceAtZero_When_TheOrderIsSubmitted()
    {
        int order = await StartAsync(6m);
        await GiveAsync(order, 4m);
        Assert.Equal(DraftOrderStatus.Changed, await SubmitAsync(order, new ReviewedLine(_spf30, 6m, 10m)));
        for (int i = 0; i < 2; i++)
            Assert.Equal(DraftOrderStatus.Done, await SubmitAsync(order, new(_spf30, 6m, 10m), new(_spf30, 4m, 0m)));
        Assert.Equal([(6m, 10m), (4m, 0m)], await ReadStoredAsync(order));

        // It stays open to change until the cut-off, and a new free line has its price at once.
        Assert.Equal(DraftOrderStatus.Closed, await GiveAsync(order, 5m));
        Assert.Equal(DraftOrderStatus.Done, await GiveAsync(order, 5m, Pending));
        await RemoveAsync(order, Pending);
        Assert.Equal(DraftOrderStatus.Done, await GiveAsync(order, 2m, Pending));
        Assert.Equal([(6m, 10m), (2m, 0m)], await ReadStoredAsync(order));
        await _store.RemoveLineAsync(_shop, Colm, order, _spf30, Pending);
        Assert.Equal(DraftOrderStatus.LastLine, await RemoveAsync(order, Pending));

        await _store.CancelAsync(_shop, Colm, order);
        Assert.Equal(12m, (await ReadAsync(null)).FreeRemaining);
    }

    [Fact]
    public async Task Should_CountTheWholeLineInTheNewMonth_When_MoreIsGivenThen()
    {
        int order = await StartAsync(6m);
        await GiveAsync(order, 10m);

        // Midnight in Ireland.
        _clock.SetUtcNow(Start.AddHours(4));
        DraftOrder december = await ReadAsync(order);
        Assert.Equal((12m, 12m), (december.FreeRemaining, FreeLineOf(december).MostFree));
        await GiveAsync(order, 9m);
        Assert.Equal(12m, (await ReadAsync(order)).FreeRemaining);
        Assert.Equal(DraftOrderStatus.OverFreeAllowance, await GiveAsync(order, 13m));
        Assert.Equal(DraftOrderStatus.Done, await GiveAsync(order, 11m));
        Assert.Equal(1m, (await ReadAsync(order)).FreeRemaining);
    }

    [Fact]
    public async Task Should_GiveBackTheAllowance_When_TheCutOffTakesTheLineOff()
    {
        int order = await StartAsync(6m);
        await GiveAsync(order, 4m);
        await _store.SetLineAsync(new SetLineRequest(_shop, Colm, order, new OrderEntry(_balm, 1m)));
        await SubmitAsync(order, new(_spf30, 6m, 10m), new(_spf30, 4m, 0m), new(_balm, 1m, 4m));
        await MarkAsync(_spf30, ProductAvailability.Unavailable);

        // The cut-off is on 1 December, so the allowance is looked at with the clock back in November.
        _clock.SetUtcNow(Start.AddDays(1));
        Assert.Equal(1, await new OrderAcceptanceStore(_db, TestCutOff.At(17, _clock), _clock).AcceptDueAsync());

        Assert.Equal([(1m, 4m)], await ReadStoredAsync(order));
        Assert.Equal([(6m, 10m, false), (4m, 0m, true)], (await _db.NotSuppliedLines.AsNoTracking()
            .OrderBy(line => line.IsFree).ToListAsync()).Select(line => (line.Quantity, line.UnitPrice, line.IsFree)));
        NotSuppliedOrder told = Assert.Single(await new NotSuppliedStore(
            _db, new RepProductStore(_db, _clock), new BusinessCalendar(_clock), _clock).ReadAsync(Colm));
        Assert.Equal([(6m, false), (4m, true)], told.Lines.Select(line => (line.Quantity, line.IsFree)));
        Assert.False(await _db.LocationOrderLines.AnyAsync(line => line.IsFree));
        var earlier = new FakeTimeProvider(Start);
        DraftOrderStore november = new(
            _db, new CoverageStore(_db, new GeographyStore(_db), new RepStore(_db), earlier),
            new RepProductStore(_db, earlier), TestCutOff.At(17, earlier), earlier);
        Assert.Equal(12m, (await november.ReadAsync(_shop, Colm, null)).Order!.FreeRemaining);
    }

    [Fact]
    public async Task Should_StartOneOrder_When_TheFirstLineIsFree()
    {
        var submission = Guid.NewGuid();
        Assert.Equal(DraftOrderStatus.OverFreeAllowance, (await StartFreeAsync(_spf30, 13m)).Status);
        Assert.Equal(DraftOrderStatus.NotDiscontinuing, (await StartFreeAsync(_balm, 1m)).Status);
        Assert.Equal(DraftOrderStatus.QuantityNotAllowed, (await StartFreeAsync(_spf30, 1.5m)).Status);
        Assert.Equal(0, await _db.LocationOrders.CountAsync());

        int order = (await StartFreeAsync(_spf30, 4m)).OrderId!.Value;
        Assert.Equal(order, (await StartFreeAsync(_spf30, 5m)).OrderId);

        Assert.Equal((5m, true), Assert.Single((await ReadAsync(order)).Lines.Select(line => (line.Quantity, line.IsFree))));
        Assert.Equal(DraftOrderStatus.NotFound,
            (await _store.SetFreeLineAsync(_shop, "rep-aoife", order, new OrderEntry(_spf30, 1m))).Status);

        Task<DraftOrderResult> StartFreeAsync(Guid product, decimal quantity) =>
            _store.StartFreeAsync(_shop, Colm, submission, new OrderEntry(product, quantity));
    }

    [Fact]
    public async Task Should_FollowHowTheProductIsSold_When_ItIsSoldByMeasure()
    {
        int order = await StartAsync(6m);
        await GiveAsync(order, 4m);
        await SubmitAsync(order, new(_spf30, 6m, 10m), new(_spf30, 4m, 0m));
        await _db.CatalogItems.Where(item => item.Id == _spf30).ExecuteUpdateAsync(item => item
            .SetProperty(i => i.Unit, UnitOfMeasure.Kilogram)
            .SetProperty(i => i.MinimumQuantity, 0.5m).SetProperty(i => i.QuantityStep, 0.25m));

        // A submitted order keeps one unit for a product, so that it can be despatched as a whole.
        await RemoveAsync(order, Pending);
        Assert.Equal(DraftOrderStatus.Changed, (await _store.SetFreeLineAsync(
            _shop, Colm, order, new OrderEntry(_spf30, 1m, UnitOfMeasure.Kilogram), Pending)).Status);

        int other = (await _store.StartFreeAsync(
            _shop, Colm, Guid.NewGuid(), new OrderEntry(_spf30, 0.75m, UnitOfMeasure.Kilogram))).OrderId!.Value;
        Assert.Equal(11.25m, (await ReadAsync(other)).FreeRemaining);
        Assert.Equal(DraftOrderStatus.QuantityNotAllowed, (await _store.SetFreeLineAsync(
            _shop, Colm, other, new OrderEntry(_spf30, 0.6m, UnitOfMeasure.Kilogram))).Status);
    }

    [Fact]
    public async Task Should_CountWhatWasSentForThePaidLineFirst_When_AProductIsAlsoFree()
    {
        int order = await StartAsync(6m);
        await GiveAsync(order, 4m);
        await SubmitAsync(order, new(_spf30, 6m, 10m), new(_spf30, 4m, 0m));
        _clock.SetUtcNow(Start.AddDays(1));
        await new OrderAcceptanceStore(_db, TestCutOff.At(17, _clock), _clock).AcceptDueAsync();
        var calendar = new BusinessCalendar(_clock);
        var despatches = new DespatchStore(_db, calendar, _clock);
        DateOnly first = calendar.Today;

        Assert.Equal(DespatchProgress.Part, (await SendAsync(5m)).Despatched);
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(RecordDespatchStatus.TooMany, (await SendAsync(6m)).Status);
        Assert.Equal(DespatchProgress.Part, (await SendAsync(3m)).Despatched);

        IReadOnlyList<SavedOrderLine> lines = (await FindAsync()).Lines;
        Assert.Equal([new(first, 5m), new(first.AddDays(1), 1m)], lines[0].Despatches);
        Assert.Equal([new(first.AddDays(1), 2m)], lines[1].Despatches);
        Assert.Equal(DespatchProgress.All, (await SendAsync(2m)).Despatched);

        async Task<RecordDespatchResult> SendAsync(decimal quantity) => await despatches.RecordAsync(order, "office",
            new NewDespatch(Guid.NewGuid(), (await FindAsync()).Revision, calendar.Today, [new(_spf30, quantity)]));
        async Task<HeadOfficeOrderDetails> FindAsync() =>
            (await new HeadOfficeOrderStore(_db, TestCutOff.At(17, _clock), calendar).FindAsync(order))!;
    }

    private Task AllowAsync(int freePerMonth) => new RepAllowanceStore(_db, new RepStore(_db))
        .SetAsync(new StaffMember(Colm, "Colm", null), new Allowances(0m, freePerMonth));

    private Task MarkAsync(Guid product, ProductAvailability availability) =>
        _db.CatalogItems.Where(item => item.Id == product).ExecuteUpdateAsync(item => item
            .SetProperty(i => i.MarkedAs, availability)
            .SetProperty(i => i.RunOutQuantity, availability == ProductAvailability.RunOut ? 100m : null)
            .SetProperty(i => i.RunOutSinceUtc, availability == ProductAvailability.RunOut ? Start : null));

    private async Task<int> StartAsync(decimal quantity) =>
        (await _store.StartAsync(_shop, Colm, Guid.NewGuid(), new OrderEntry(_spf30, quantity))).OrderId!.Value;

    private async Task<DraftOrderStatus> GiveAsync(
        int order, decimal quantity, LocationOrderState state = LocationOrderState.Draft) =>
        (await _store.SetFreeLineAsync(_shop, Colm, order, new OrderEntry(_spf30, quantity), state)).Status;

    private async Task<DraftOrderStatus> RemoveAsync(int order, LocationOrderState state = LocationOrderState.Draft) =>
        (await _store.RemoveFreeLineAsync(_shop, Colm, order, _spf30, state)).Status;

    private async Task<DraftOrderStatus> SubmitAsync(int order, params ReviewedLine[] lines) =>
        (await _store.SubmitAsync(_shop, Colm, order, lines)).Status;

    private async Task<DraftOrder> ReadAsync(int? order) => (await _store.ReadAsync(_shop, Colm, order)).Order!;

    private static DraftOrderLine FreeLineOf(DraftOrder order) => order.Lines.Single(line => line.IsFree);

    private Task<int> ReadRevisionAsync(int order) =>
        _db.LocationOrders.Where(o => o.Id == order).Select(o => o.Revision).SingleAsync();

    private async Task<(decimal, decimal)[]> ReadStoredAsync(int order) =>
    [
        .. (await _db.LocationOrderLines.AsNoTracking().Where(line => line.OrderId == order)
            .OrderBy(line => line.IsFree).ToListAsync()).Select(line => (line.Quantity, line.UnitPrice!.Value))
    ];
}
