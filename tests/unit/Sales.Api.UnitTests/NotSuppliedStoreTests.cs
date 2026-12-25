using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class NotSuppliedStoreTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";
    private const string Aoife = "rep-aoife";
    private static readonly DateTimeOffset CutOff = new(2026, 12, 23, 17, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(CutOff.AddHours(1));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private int _rathdrum;
    private int _arklow;
    private Guid _cream;
    private Guid _gel;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _rathdrum = await AddLocationAsync("Rathdrum");
        _arklow = await AddLocationAsync("Arklow");
        await new RepStore(_db).SaveAsync(new StaffMember(Colm, "Colm", null));
        await new RepStore(_db).SaveAsync(new StaffMember(Aoife, "Aoife", null));
        var catalog = new CatalogStore(_db, _clock);
        _cream = (await catalog.TryAddAsync("CREAM", "Cream", 2m)).Item!.Id;
        _gel = (await catalog.TryAddAsync("GEL", "Gel", 2m)).Item!.Id;

        async Task<int> AddLocationAsync(string town) => (await customers.AddLocationAsync(
            customer, $"Murphy's {town}", (await geography.AddAsync(town, region, county)).Place!.Id)).Location!.Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_ListTheRepsOrdersThatLostProducts_When_NobodyToldTheCustomer()
    {
        int older = await AddOrderAsync(_rathdrum, CutOff.AddDays(-30), LocationOrderState.Accepted, _gel, _cream);
        int cancelled = await AddOrderAsync(_arklow, CutOff, LocationOrderState.Cancelled, _cream);
        await AddOrderAsync(_rathdrum, CutOff, LocationOrderState.Accepted);
        int others = await AddOrderAsync(_rathdrum, CutOff, LocationOrderState.Accepted, Aoife, _cream);

        IReadOnlyList<NotSuppliedOrder> orders = await ReadAsync(Colm);

        Assert.Equal([cancelled, older], orders.Select(order => order.Order.Id));
        Assert.Equal(("Murphy's Arklow", "Murphy Group", "Arklow", LocationOrderState.Cancelled, null),
            (orders[0].Location, orders[0].Customer, orders[0].Town, orders[0].Order.State, orders[0].ToldAt));
        Assert.Equal(
            [
                new RepNotSuppliedLine(_cream, new SavedProduct("CREAM", "Cream"), 3m, UnitOfMeasure.Each, NotSuppliedReason.Retired),
                new RepNotSuppliedLine(_gel, new SavedProduct("GEL", "Gel"), 3m, UnitOfMeasure.Each, NotSuppliedReason.Retired)
            ],
            orders[1].Lines);
        Assert.Equal(others, Assert.Single(await ReadAsync(Aoife)).Order.Id);
    }

    [Fact]
    public async Task Should_KeepTheOrderForTheRestOfTheDay_When_TheRepToldTheCustomer()
    {
        int order = await AddOrderAsync(_rathdrum, CutOff, LocationOrderState.Accepted, _cream, _gel);
        int other = await AddOrderAsync(_rathdrum, CutOff, LocationOrderState.Accepted, _cream);
        DateTimeOffset told = _clock.GetUtcNow();

        Assert.True(await TellAsync(order));
        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True(await TellAsync(order));

        Assert.All(await _db.NotSuppliedLines.AsNoTracking().Where(line => line.OrderId == order).ToListAsync(),
            line => Assert.Equal(told, line.ToldAtUtc));
        Assert.Equal([(other, null), (order, told)],
            (await ReadAsync(Colm)).Select(row => (row.Order.Id, row.ToldAt)));

        // Irish midnight, which is UTC midnight in December.
        _clock.SetUtcNow(new DateTimeOffset(2026, 12, 23, 23, 59, 59, TimeSpan.Zero));
        Assert.Equal(2, (await ReadAsync(Colm)).Count);
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(other, Assert.Single(await ReadAsync(Colm)).Order.Id);
    }

    [Fact]
    public async Task Should_AskAgain_When_TheRepTakesItBack()
    {
        int order = await AddOrderAsync(_rathdrum, CutOff, LocationOrderState.Accepted, _cream, _gel);
        await TellAsync(order);

        Assert.True(await UndoAsync(order));
        Assert.True(await UndoAsync(order));

        Assert.Null(Assert.Single(await ReadAsync(Colm)).ToldAt);
    }

    [Fact]
    public async Task Should_ClearOnlyThatLocationsEarlierOrders_When_AnyRepRecordsACallThere()
    {
        int elsewhere = await AddOrderAsync(_arklow, CutOff, LocationOrderState.Accepted, _cream);
        int told = await AddOrderAsync(_rathdrum, CutOff, LocationOrderState.Accepted, _cream);
        await AddOrderAsync(_rathdrum, CutOff, LocationOrderState.Cancelled, _cream);
        await TellAsync(told);
        await AddCallAsync(_rathdrum, CutOff.AddMinutes(-1), Colm);
        Assert.Equal(3, (await ReadAsync(Colm)).Count);

        await AddCallAsync(_rathdrum, CutOff.AddMinutes(1), Aoife);
        Assert.Equal(elsewhere, Assert.Single(await ReadAsync(Colm)).Order.Id);

        int later = await AddOrderAsync(_rathdrum, CutOff.AddDays(1), LocationOrderState.Accepted, _gel);
        Assert.Equal([later, elsewhere], (await ReadAsync(Colm)).Select(order => order.Order.Id));
    }

    [Fact]
    public async Task Should_ChangeNothing_When_TheOrderIsNotTheRepsOrLostNothing()
    {
        int others = await AddOrderAsync(_rathdrum, CutOff, LocationOrderState.Accepted, Aoife, _cream);
        int whole = await AddOrderAsync(_rathdrum, CutOff, LocationOrderState.Accepted);
        int order = await AddOrderAsync(_rathdrum, CutOff, LocationOrderState.Accepted, _cream);

        foreach ((int location, int id) in new[] { (_rathdrum, others), (_rathdrum, whole), (_arklow, order) })
        {
            Assert.False(await Store().TellAsync(location, Colm, id));
            Assert.False(await Store().UndoAsync(location, Colm, id));
        }

        Assert.All(await _db.NotSuppliedLines.AsNoTracking().ToListAsync(), line => Assert.Null(line.ToldAtUtc));
    }

    [Fact]
    public async Task Should_LeaveOutTheName_When_TheRepMayNotSeeTheProduct()
    {
        await AddOrderAsync(_rathdrum, CutOff, LocationOrderState.Accepted, _cream, _gel);
        var group = new RestrictionGroup { Name = "Group", NormalizedName = "GROUP" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        await _db.CatalogItems.Where(item => item.Id == _cream)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.RestrictionGroupId, group.Id));

        Assert.Equal([new SavedProduct("GEL", "Gel"), null],
            Assert.Single(await ReadAsync(Colm)).Lines.Select(line => line.Product));
    }

    private NotSuppliedStore Store() => new(_db, new RepProductStore(_db, _clock), new BusinessCalendar(_clock), _clock);
    private Task<IReadOnlyList<NotSuppliedOrder>> ReadAsync(string repId) => Store().ReadAsync(repId);
    private Task<bool> TellAsync(int order) => Store().TellAsync(_rathdrum, Colm, order);
    private Task<bool> UndoAsync(int order) => Store().UndoAsync(_rathdrum, Colm, order);

    private async Task AddCallAsync(int locationId, DateTimeOffset at, string repId)
    {
        _db.Calls.Add(new Call
        {
            SubmissionId = Guid.NewGuid(),
            LocationId = locationId, RepId = repId, Channel = CallChannel.Phone, CapturedAtUtc = at
        });
        await _db.SaveChangesAsync();
    }

    private Task<int> AddOrderAsync(
        int locationId, DateTimeOffset cutOff, LocationOrderState state, params Guid[] notSupplied) =>
        AddOrderAsync(locationId, cutOff, state, Colm, notSupplied);

    private async Task<int> AddOrderAsync(
        int locationId, DateTimeOffset cutOff, LocationOrderState state, string repId, params Guid[] notSupplied)
    {
        var order = new LocationOrder
        {
            LocationId = locationId, RepId = repId, State = state,
            CapturedAtUtc = cutOff.AddHours(-1), SubmittedAtUtc = cutOff.AddHours(-1),
            NotSuppliedLines =
            [
                .. notSupplied.Select(product => new NotSuppliedLine
                {
                    ProductId = product, Quantity = 3, Unit = UnitOfMeasure.Each, UnitPrice = 2m,
                    Reason = NotSuppliedReason.Retired, RemovedAtUtc = cutOff
                })
            ]
        };
        _db.LocationOrders.Add(order);
        await _db.SaveChangesAsync();
        return order.Id;
    }
}
