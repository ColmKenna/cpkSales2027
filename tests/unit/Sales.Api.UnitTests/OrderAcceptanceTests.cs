using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using Sales.Platform.IntegrationTests;

namespace Sales.Api.UnitTests;

public sealed class OrderAcceptanceTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";
    private static readonly DateTimeOffset CutOff = new(2026, 12, 23, 17, 0, 0, TimeSpan.Zero);

    private readonly TimerCountingClock _clock = new(CutOff.AddHours(-1));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private OrderCutOff _cutOff = null!;
    private int _shop;
    private Guid _product;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _cutOff = TestCutOff.At(17, _clock);
        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _shop = (await customers.AddLocationAsync(customer, "Murphy's Pharmacy", town)).Location!.Id;
        await new RepStore(_db).SaveAsync(new StaffMember(Colm, "Colm", null));
        _product = (await _db.CatalogItems.AsNoTracking().FirstAsync()).Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_AcceptOnlyPendingOrdersSubmittedBeforeIt_When_TheCutOffPasses()
    {
        int early = await AddOrderAsync(LocationOrderState.Pending, CutOff.AddMinutes(-30));
        int forgotten = await AddOrderAsync(LocationOrderState.Pending, CutOff.AddDays(-3));
        int late = await AddOrderAsync(LocationOrderState.Pending, CutOff);
        int draft = await AddOrderAsync(LocationOrderState.Draft, null);
        int cancelled = await AddOrderAsync(LocationOrderState.Cancelled, CutOff.AddMinutes(-30));

        _clock.SetUtcNow(CutOff.AddTicks(-1));
        Assert.Equal(1, await AcceptDueAsync());
        Assert.Equal(LocationOrderState.Accepted, (await ReadAsync(forgotten)).State);

        _clock.SetUtcNow(CutOff);
        Assert.Equal(1, await AcceptDueAsync());
        Assert.Equal(0, await AcceptDueAsync());

        LocationOrder accepted = await ReadAsync(early);
        Assert.Equal((LocationOrderState.Accepted, CutOff, 1),
            (accepted.State, accepted.AcceptedAtUtc!.Value, accepted.Revision));
        foreach ((int id, LocationOrderState state) in new[]
                 {
                     (late, LocationOrderState.Pending), (draft, LocationOrderState.Draft),
                     (cancelled, LocationOrderState.Cancelled)
                 })
        {
            LocationOrder other = await ReadAsync(id);
            Assert.Equal((state, null, 0), (other.State, other.AcceptedAtUtc, other.Revision));
        }

        _clock.SetUtcNow(CutOff.AddDays(1));
        Assert.Equal(1, await AcceptDueAsync());
        Assert.Equal(LocationOrderState.Accepted, (await ReadAsync(late)).State);
    }

    [Fact]
    public async Task Should_TakeOffOnlyWhatIsOffSaleForGood_When_TheCutOffPasses()
    {
        Guid retired = await AddProductAsync("RETIRED"), leftRange = await AddProductAsync("LEFT"),
            leftRunOut = await AddProductAsync("LEFT-RUN-OUT"), soldOut = await AddProductAsync("SOLD-OUT"),
            comingBack = await AddProductAsync("COMING-BACK");
        var products = new ProductStore(_db, _clock);
        await products.SetRunOutAsync(soldOut, 5m, UnitOfMeasure.Each);
        await products.SetRunOutAsync(leftRunOut, 5m, UnitOfMeasure.Each);
        int order = await AddOrderAsync(
            LocationOrderState.Pending, CutOff.AddMinutes(-30), _product, retired, leftRange, leftRunOut, soldOut, comingBack);
        int other = await AddOrderAsync(LocationOrderState.Pending, CutOff.AddMinutes(-20), soldOut);
        int late = await AddOrderAsync(LocationOrderState.Pending, CutOff, _product, retired);
        int draft = await AddOrderAsync(LocationOrderState.Draft, null, _product, retired);
        _db.OrderReplacements.AddRange(
            new OrderReplacement { OrderId = order, ProductId = retired, ReplacementId = _product },
            new OrderReplacement { OrderId = order, ProductId = _product, ReplacementId = leftRange });
        await _db.SaveChangesAsync();
        await MarkAsync(retired, ProductAvailability.Unavailable);
        await MarkAsync(comingBack, ProductAvailability.TemporarilyUnavailable);
        await _db.CatalogItems.Where(item => item.Id == leftRange || item.Id == leftRunOut)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.HasLeftRange, true));

        // The two orders asked for more than there was, so the product is unavailable now.
        Assert.False(await _db.ListedItems().AnyAsync(item => item.Id == soldOut));

        _clock.SetUtcNow(CutOff);
        Assert.Equal(2, await AcceptDueAsync());
        Assert.Equal(0, await AcceptDueAsync());

        LocationOrder accepted = await ReadAsync(order);
        Assert.Equal((LocationOrderState.Accepted, CutOff, 1),
            (accepted.State, accepted.AcceptedAtUtc!.Value, accepted.Revision));
        Assert.Equal(new[] { _product, soldOut, comingBack }.Order(), accepted.Lines.Select(line => line.ProductId).Order());
        Assert.Equal(
            new[]
            {
                (retired, NotSuppliedReason.Retired), (leftRange, NotSuppliedReason.NoActiveRange),
                (leftRunOut, NotSuppliedReason.NoActiveRange)
            }.Order(),
            accepted.NotSuppliedLines.Select(line => (line.ProductId, line.Reason)).Order());
        Assert.All(accepted.NotSuppliedLines, line => Assert.Equal((3m, UnitOfMeasure.Each, 2m, CutOff),
            (line.Quantity, line.Unit, line.UnitPrice, line.RemovedAtUtc)));

        // What was ordered instead of another product goes with its line.
        Assert.Equal(_product, Assert.Single(await _db.OrderReplacements.AsNoTracking().ToListAsync()).ReplacementId);

        LocationOrder whole = await ReadAsync(other);
        Assert.Equal((LocationOrderState.Accepted, 1, 0), (whole.State, whole.Lines.Count, whole.NotSuppliedLines.Count));
        foreach ((int id, LocationOrderState state) in new[]
                 {
                     (late, LocationOrderState.Pending), (draft, LocationOrderState.Draft)
                 })
        {
            LocationOrder untouched = await ReadAsync(id);
            Assert.Equal((state, 2, 0), (untouched.State, untouched.Lines.Count, untouched.NotSuppliedLines.Count));
        }

        // The product is back on sale before the next cut-off, so that order keeps it.
        await MarkAsync(retired, ProductAvailability.Active);
        _clock.SetUtcNow(CutOff.AddDays(1));
        Assert.Equal(1, await AcceptDueAsync());
        LocationOrder kept = await ReadAsync(late);
        Assert.Equal((LocationOrderState.Accepted, 2, 0), (kept.State, kept.Lines.Count, kept.NotSuppliedLines.Count));
    }

    [Fact]
    public async Task Should_CancelTheOrder_When_NothingOnItCanBeSupplied()
    {
        Guid retired = await AddProductAsync("RETIRED");
        int empty = await AddOrderAsync(LocationOrderState.Pending, CutOff.AddMinutes(-30), retired);
        int next = await AddOrderAsync(LocationOrderState.Pending, CutOff.AddMinutes(-20), _product, retired);
        await MarkAsync(retired, ProductAvailability.Unavailable);
        _clock.SetUtcNow(CutOff);

        Assert.Equal(1, await AcceptDueAsync());
        Assert.Equal(0, await AcceptDueAsync());

        LocationOrder cancelled = await ReadAsync(empty);
        Assert.Equal((LocationOrderState.Cancelled, null, 1),
            (cancelled.State, cancelled.AcceptedAtUtc, cancelled.Revision));
        Assert.Empty(cancelled.Lines);
        Assert.Equal(CutOff, Assert.Single(cancelled.NotSuppliedLines).RemovedAtUtc);
        Assert.Equal(LocationOrderState.Accepted, (await ReadAsync(next)).State);
    }

    [Fact]
    public async Task Should_RefuseTheRepsChanges_When_TheCutOffPassedButTheOrderIsNotMarkedYet()
    {
        int order = await AddOrderAsync(LocationOrderState.Pending, CutOff.AddMinutes(-30));
        var store = new DraftOrderStore(
            _db,
            new CoverageStore(_db, new GeographyStore(_db), new RepStore(_db), _clock),
            new RepProductStore(_db, TimeProvider.System),
            _cutOff,
            _clock);
        Assert.Equal(CutOff, (await store.ReadAsync(_shop, Colm, order)).Order!.CutOffAt);
        Assert.Equal(DraftOrderStatus.Done, await SetAsync(5));

        _clock.SetUtcNow(CutOff);

        Assert.Equal(DraftOrderStatus.Closed, await SetAsync(6));
        Assert.Equal(DraftOrderStatus.Closed, (await store.CancelAsync(_shop, Colm, order)).Status);
        Assert.Equal(DraftOrderStatus.Closed, (await store.ReadAsync(_shop, Colm, order)).Status);
        LocationOrder stored = await ReadAsync(order);
        Assert.Equal((LocationOrderState.Pending, 5), (stored.State, Assert.Single(stored.Lines).Quantity));

        async Task<DraftOrderStatus> SetAsync(int quantity) => (await store.SetLineAsync(
            _shop, Colm, order, new OrderEntry(_product, quantity), LocationOrderState.Pending)).Status;
    }

    [Fact]
    public async Task Should_AcceptOrdersAtTheCutOff_When_TheServiceRuns()
    {
        _clock.SetUtcNow(CutOff.AddSeconds(-20));
        int order = await AddOrderAsync(LocationOrderState.Pending, CutOff.AddMinutes(-30));
        var logger = new RecordingLogger<OrderAcceptanceService>();
        var failure = new FailFirstUpdate();
        await using ServiceProvider services = new ServiceCollection()
            .AddScoped(_ => _database.CreateContext(failure))
            .AddScoped(provider => new OrderAcceptanceStore(
                provider.GetRequiredService<OrderingDbContext>(), _cutOff, _clock))
            .BuildServiceProvider();
        using var service = new OrderAcceptanceService(
            services.GetRequiredService<IServiceScopeFactory>(), _cutOff, _clock, logger);

        // The first attempt fails, which must not stop the ones after it.
        await service.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => failure.Attempts == 1 && logger.Entries.Count == 1);
        Assert.Equal(LogLevel.Error, Assert.Single(logger.Entries).Level);
        Assert.Equal(LocationOrderState.Pending, (await ReadAsync(order)).State);

        // The wait ends at the cut-off, not a minute after the last attempt. The service logs before it starts to wait,
        // and moving the clock in between would make it wait from the cut-off.
        await WaitUntilAsync(() => _clock.TimerCount == 1);
        _clock.Advance(TimeSpan.FromSeconds(20));
        await WaitUntilAsync(() => logger.Entries.Count == 2);
        await service.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal((LogLevel.Information, "Accepted 1 orders at the order cut-off."),
            (logger.Entries[1].Level, logger.Entries[1].Message));
        LocationOrder accepted = await ReadAsync(order);
        Assert.Equal((LocationOrderState.Accepted, CutOff), (accepted.State, accepted.AcceptedAtUtc!.Value));
    }

    private static async Task WaitUntilAsync(Func<bool> isDone)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (!isDone())
            await Task.Delay(20, timeout.Token);
    }

    private Task<int> AcceptDueAsync() => new OrderAcceptanceStore(_db, _cutOff, _clock).AcceptDueAsync();

    private Task<LocationOrder> ReadAsync(int id) =>
        _db.LocationOrders.AsNoTracking().Include(order => order.Lines).Include(order => order.NotSuppliedLines)
            .SingleAsync(order => order.Id == id);

    private async Task<Guid> AddProductAsync(string sku) =>
        (await new CatalogStore(_db, _clock).TryAddAsync(sku, sku, 2m)).Item!.Id;

    private Task MarkAsync(Guid product, ProductAvailability availability) =>
        _db.CatalogItems.Where(item => item.Id == product)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.MarkedAs, availability));

    /// <summary>Adds an order for 3 of each product, or of the usual one when none is given.</summary>
    private async Task<int> AddOrderAsync(
        LocationOrderState state, DateTimeOffset? submittedAt, params Guid[] products)
    {
        var order = new LocationOrder
        {
            LocationId = _shop, RepId = Colm, State = state, CapturedAtUtc = CutOff.AddDays(-4),
            SubmittedAtUtc = submittedAt,
            Lines =
            [
                .. products.DefaultIfEmpty(_product)
                    .Select(product => new LocationOrderLine { ProductId = product, Quantity = 3, UnitPrice = 2m })
            ]
        };
        _db.LocationOrders.Add(order);
        await _db.SaveChangesAsync();
        return order.Id;
    }

    private sealed class FailFirstUpdate : DbCommandInterceptor
    {
        private int _attempts;

        public int Attempts => Volatile.Read(ref _attempts);

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default) =>
            Interlocked.Increment(ref _attempts) == 1
                ? throw new InvalidOperationException("The database is away.")
                : ValueTask.FromResult(result);
    }

    /// <summary>Tells how many waits have started, because only those end when the clock moves.</summary>
    private sealed class TimerCountingClock(DateTimeOffset start) : FakeTimeProvider(start)
    {
        private int _timerCount;

        public int TimerCount => Volatile.Read(ref _timerCount);

        public override ITimer CreateTimer(
            TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = base.CreateTimer(callback, state, dueTime, period);
            Interlocked.Increment(ref _timerCount);
            return timer;
        }
    }
}
