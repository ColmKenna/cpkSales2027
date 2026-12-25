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

public sealed class DespatchStoreTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";
    private const string Office = "office-aoife";
    private static readonly DateTimeOffset Accepted = new(2026, 10, 9, 16, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly AcceptedOn = new(2026, 10, 9);
    private static readonly DateOnly Today = new(2026, 10, 12);

    // Half past midnight on the 12th in Ireland, which is still the 11th in UTC.
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 11, 23, 30, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private int _shop;
    private Guid _cream;
    private Guid _plasters;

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
        await new RepStore(_db).SaveAsync(new StaffMember(Colm, "Colm", null));
        Guid[] products = await _db.CatalogItems.OrderBy(item => item.Sku).Select(item => item.Id).Take(2).ToArrayAsync();
        (_cream, _plasters) = (products[0], products[1]);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_DespatchTheOrderInFull_When_EverythingOutstandingIsSent()
    {
        int order = await AddOrderAsync();
        HeadOfficeOrderDetails before = await FindAsync(order);
        Assert.Equal((DespatchProgress.None, new DespatchWindow(AcceptedOn, Today)), (before.Despatched, before.DespatchWindow));

        RecordDespatchResult result = await RecordAsync(order, Sent(0, Today, (_cream, 36), (_plasters, 5)));

        Assert.Equal((RecordDespatchStatus.Done, DespatchProgress.All), (result.Status, result.Despatched));
        HeadOfficeOrderDetails after = await FindAsync(order);
        Assert.Equal((LocationOrderState.Accepted, DespatchProgress.All, null, 1),
            (after.State, after.Despatched, after.DespatchWindow, after.Revision));
        Despatch stored = await _db.Despatches.AsNoTracking().SingleAsync();
        Assert.Equal((Office, _clock.GetUtcNow()), (stored.RecordedById, stored.RecordedAtUtc));
        Assert.Equal(RecordDespatchStatus.OrderChanged, (await RecordAsync(order, Sent(1, Today, (_cream, 1)))).Status);
    }

    [Fact]
    public async Task Should_ListEachDayOfALine_When_TheOrderIsSentInParts()
    {
        int order = await AddOrderAsync();
        Assert.Equal(DespatchProgress.Part, (await RecordAsync(order, Sent(0, Today, (_cream, 24)))).Despatched);
        Assert.Equal(DespatchProgress.Part, (await RecordAsync(order, Sent(1, AcceptedOn, (_cream, 4)))).Despatched);
        Assert.Equal(DespatchProgress.Part, (await RecordAsync(order, Sent(2, Today, (_cream, 3)))).Despatched);

        HeadOfficeOrderDetails part = await FindAsync(order);
        Assert.Equal([new LineDespatch(AcceptedOn, 4), new LineDespatch(Today, 27)], DespatchesOf(part.Lines, _cream));
        Assert.Empty(DespatchesOf(part.Lines, _plasters));
        SavedOrderRecord seenByRep = (await new SavedRecordStore(
            _db,
            new CoverageStore(_db, new GeographyStore(_db), new RepStore(_db), _clock),
            new RepProductStore(_db, TimeProvider.System),
            TestCutOff.At(17, _clock)).ReadOrderAsync(_shop, Colm, order))!;
        Assert.Equal((LocationOrderState.Accepted, DespatchProgress.Part), (seenByRep.State, seenByRep.Despatched));
        Assert.Equal(DespatchesOf(part.Lines, _cream), DespatchesOf(seenByRep.Lines, _cream));

        Assert.Equal(DespatchProgress.All,
            (await RecordAsync(order, Sent(3, Today, (_cream, 5), (_plasters, 5)))).Despatched);
    }

    [Fact]
    public async Task Should_RecordNothing_When_MoreIsSentThanIsOutstanding()
    {
        int order = await AddOrderAsync();
        RecordDespatchResult first = await RecordAsync(order, Sent(0, Today, (_cream, 40), (_plasters, 5)));
        Assert.Equal(RecordDespatchStatus.TooMany, first.Status);
        Assert.Equal(new Dictionary<Guid, decimal> { [_cream] = 36 }, first.Outstanding);

        Assert.Equal(RecordDespatchStatus.Done, (await RecordAsync(order, Sent(0, Today, (_cream, 30)))).Status);
        var unknown = Guid.NewGuid();
        RecordDespatchResult second = await RecordAsync(order, Sent(1, Today, (_cream, 7), (unknown, 1)));
        Assert.Equal(new Dictionary<Guid, decimal> { [_cream] = 6, [unknown] = 0 }, second.Outstanding);
        Assert.Equal(1, await _db.Despatches.CountAsync());
        Assert.Equal(1, (await FindAsync(order)).Revision);
    }

    [Fact]
    public async Task Should_RecordItOnce_When_TheSameDespatchIsSentAgain()
    {
        int order = await AddOrderAsync();
        NewDespatch despatch = Sent(0, Today, (_cream, 12));
        await RecordAsync(order, despatch);

        Assert.Equal((RecordDespatchStatus.Done, DespatchProgress.Part), Describe(await RecordAsync(order, despatch)));

        // The same id with other contents, and another person's copy of the same report.
        Assert.Equal(RecordDespatchStatus.OrderChanged,
            (await RecordAsync(order, despatch with { Lines = [new DespatchEntry(_cream, 13)] })).Status);
        Assert.Equal(RecordDespatchStatus.OrderChanged,
            (await RecordAsync(order, despatch with { SubmissionId = Guid.NewGuid() })).Status);
        Assert.Equal(1, await _db.Despatches.CountAsync());

        static (RecordDespatchStatus, DespatchProgress) Describe(RecordDespatchResult result) =>
            (result.Status, result.Despatched);
    }

    [Theory]
    [InlineData(true, nameof(RecordDespatchStatus.Done))]
    [InlineData(false, nameof(RecordDespatchStatus.OrderChanged))]
    public async Task Should_RecordOneOfThem_When_AnotherRequestSavesFirst(bool isCopy, string expected)
    {
        int order = await AddOrderAsync();
        NewDespatch despatch = Sent(0, Today, (_cream, 12));
        NewDespatch other = isCopy ? despatch : despatch with { SubmissionId = Guid.NewGuid() };
        bool isFirst = true;
        await using OrderingDbContext late = _database.CreateContext(new BeforeSaveInterceptor(async () =>
        {
            if (!isFirst)
                return;
            isFirst = false;
            Assert.Equal(RecordDespatchStatus.Done, (await RecordAsync(order, other)).Status);
        }));

        RecordDespatchResult result =
            await new DespatchStore(late, new BusinessCalendar(_clock), _clock).RecordAsync(order, Office, despatch);

        Assert.Equal(Enum.Parse<RecordDespatchStatus>(expected), result.Status);
        Assert.Equal(other.SubmissionId, (await _db.Despatches.AsNoTracking().SingleAsync()).SubmissionId);
    }

    [Fact]
    public async Task Should_TakeOnlyDaysFromTheAcceptanceUntilToday()
    {
        int order = await AddOrderAsync();
        foreach (DateOnly day in new[] { AcceptedOn.AddDays(-1), Today.AddDays(1) })
            Assert.Equal(RecordDespatchStatus.InvalidDate, (await RecordAsync(order, Sent(0, day, (_cream, 1)))).Status);
        Assert.Equal(RecordDespatchStatus.Done, (await RecordAsync(order, Sent(0, AcceptedOn, (_cream, 1)))).Status);
    }

    [Theory]
    [InlineData(nameof(LocationOrderState.Draft), nameof(RecordDespatchStatus.NotFound))]
    [InlineData(nameof(LocationOrderState.Pending), nameof(RecordDespatchStatus.OrderChanged))]
    [InlineData(nameof(LocationOrderState.Cancelled), nameof(RecordDespatchStatus.OrderChanged))]
    public async Task Should_RecordNothing_When_TheOrderIsNotAccepted(string state, string expected)
    {
        int order = await AddOrderAsync(Enum.Parse<LocationOrderState>(state));

        Assert.Equal(Enum.Parse<RecordDespatchStatus>(expected),
            (await RecordAsync(order, Sent(0, Today, (_cream, 1)))).Status);
        Assert.False(await _db.Despatches.AnyAsync());
    }

    [Fact]
    public async Task Should_SendPartOfAUnit_When_TheLineIsSoldByMeasure()
    {
        int order = await AddOrderAsync();
        await _db.LocationOrders.Where(o => o.Id == order).SelectMany(o => o.Lines)
            .Where(line => line.ProductId == _cream)
            .ExecuteUpdateAsync(line => line
                .SetProperty(l => l.Unit, UnitOfMeasure.Kilogram).SetProperty(l => l.Quantity, 2.5m));

        Assert.Equal(RecordDespatchStatus.NotWhole,
            (await RecordAsync(order, Sent(0, Today, (_plasters, 0.5m)))).Status);
        Assert.Equal(RecordDespatchStatus.Done,
            (await RecordAsync(order, Sent(0, Today, (_cream, 1.234m), (_plasters, 5)))).Status);
        RecordDespatchResult tooMany = await RecordAsync(order, Sent(1, Today, (_cream, 1.267m)));
        Assert.Equal(RecordDespatchStatus.TooMany, tooMany.Status);
        Assert.Equal(1.266m, tooMany.Outstanding[_cream]);
        RecordDespatchResult last = await RecordAsync(order, Sent(1, Today, (_cream, 1.266m)));
        Assert.Equal((RecordDespatchStatus.Done, DespatchProgress.All), (last.Status, last.Despatched));
    }

    private static IReadOnlyList<LineDespatch> DespatchesOf(IEnumerable<SavedOrderLine> lines, Guid product) =>
        lines.Single(line => line.ProductId == product).Despatches;

    private static NewDespatch Sent(int revision, DateOnly on, params (Guid Product, decimal Quantity)[] lines) =>
        new(Guid.NewGuid(), revision, on, [.. lines.Select(line => new DespatchEntry(line.Product, line.Quantity))]);

    private Task<RecordDespatchResult> RecordAsync(int order, NewDespatch despatch) =>
        new DespatchStore(_db, new BusinessCalendar(_clock), _clock).RecordAsync(order, Office, despatch);

    private async Task<HeadOfficeOrderDetails> FindAsync(int order) =>
        (await new HeadOfficeOrderStore(_db, TestCutOff.At(17, _clock), new BusinessCalendar(_clock)).FindAsync(order))!;

    private async Task<int> AddOrderAsync(LocationOrderState state = LocationOrderState.Accepted)
    {
        var order = new LocationOrder
        {
            LocationId = _shop, RepId = Colm, State = state, CapturedAtUtc = Accepted.AddHours(-3),
            SubmittedAtUtc = state == LocationOrderState.Draft ? null : Accepted.AddHours(-2),
            AcceptedAtUtc = state == LocationOrderState.Accepted ? Accepted : null,
            Lines =
            [
                new LocationOrderLine { ProductId = _cream, Quantity = 36, UnitPrice = 2m },
                new LocationOrderLine { ProductId = _plasters, Quantity = 5, UnitPrice = 1m }
            ]
        };
        _db.LocationOrders.Add(order);
        await _db.SaveChangesAsync();
        return order.Id;
    }
}
