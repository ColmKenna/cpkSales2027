using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class CallCorrectionStoreTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";
    private static readonly DateTimeOffset Morning = new(2026, 7, 1, 9, 0, 0, TimeSpan.Zero);

    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CallCorrectionStore _store = null!;
    private int _shop;
    private Guid _gauze;
    private Guid _tape;
    private Guid _codeine;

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
        _db.Reps.Add(new Rep { Id = Colm, Name = "Colm" });
        await _db.SaveChangesAsync();
        var catalog = new CatalogStore(_db, TimeProvider.System);
        _gauze = (await catalog.TryAddAsync("GAU-1", "Gauze", 3.5m)).Item!.Id;
        _tape = (await catalog.TryAddAsync("TAP-1", "Tape", 1m)).Item!.Id;
        _codeine = (await catalog.TryAddAsync("COD-1", "Codeine", 5m)).Item!.Id;
        var group = new RestrictionGroup { Name = "Pharmacy", NormalizedName = "PHARMACY" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        await _db.CatalogItems.Where(item => item.Id == _codeine)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.RestrictionGroupId, group.Id));
        _store = new CallCorrectionStore(_db, new RepProductStore(_db, TimeProvider.System));
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_ChangeAndRemoveInPlace_When_TheRepCorrectsTheCall()
    {
        // The rep does not own the shop, which must not stop them from putting their own record right.
        int call = await AddCallAsync();
        var correction = new CallCorrection(0, CallChannel.Phone, "Autumn range", [new StockEntry(_gauze, 12, true)]);

        Assert.Equal(CorrectCallStatus.Corrected, await CorrectAsync(call, correction));

        Call saved = await ReadAsync(call);
        Assert.Equal((CallChannel.Phone, "Autumn range", Morning), (saved.Channel, saved.PitchNotes, saved.CapturedAtUtc));
        Assert.Equal([new StockEntry(_gauze, 12, true)], Entries(saved));
        LocationOrder order = Assert.Single(saved.Orders);
        Assert.Equal((LocationOrderState.Pending, 0), (order.State, order.Revision));
        Assert.Equal(3, Assert.Single(order.Lines).Quantity);

        // A lost reply makes the browser send it again, from the page that it still shows.
        Assert.Equal(CorrectCallStatus.Corrected, await CorrectAsync(call, correction));
        Assert.Equal(1, (await ReadAsync(call)).Revision);
        Assert.Equal(CorrectCallStatus.Changed, await CorrectAsync(call, correction with { PitchNotes = "Late" }));
        Assert.Equal("Autumn range", (await ReadAsync(call)).PitchNotes);
    }

    [Fact]
    public async Task Should_RefuseTheCorrection_When_ItAddsSomething()
    {
        int call = await AddCallAsync();
        int silent = await AddCallAsync(pitchNotes: null);
        StockEntry[] stock = Entries(await ReadAsync(call));

        await AssertRefusedAsync(call, [.. stock, new StockEntry(Guid.NewGuid(), 1, false)], "Spring range");
        await AssertRefusedAsync(call, [new StockEntry(_tape, 1, false)], "Spring range");
        await AssertRefusedAsync(call, [new StockEntry(_tape, null, true)], "Spring range");
        await AssertRefusedAsync(silent, stock, "Forgotten pitch");

        async Task AssertRefusedAsync(int id, StockEntry[] entries, string? notes)
        {
            Assert.Equal(
                CorrectCallStatus.AddsSomething,
                await CorrectAsync(id, new CallCorrection(0, CallChannel.InPerson, notes, entries)));
            Assert.Equal(0, (await ReadAsync(id)).Revision);
        }
    }

    [Fact]
    public async Task Should_KeepSomething_When_TheCorrectionWouldEmptyTheCall()
    {
        int call = await AddCallAsync();

        foreach (StockEntry[] left in new StockEntry[][] { [], [new(_tape, null, false)], [new(_gauze, null, false)] })
            Assert.Equal(
                CorrectCallStatus.NothingLeft,
                await CorrectAsync(call, new CallCorrection(0, CallChannel.InPerson, null, left)));
        Assert.Equal(3, (await ReadAsync(call)).StockLines.Count);

        // Notes alone are enough, and so is one product.
        Assert.Equal(CorrectCallStatus.Corrected, await CorrectAsync(call, new CallCorrection(0, CallChannel.InPerson, "Spring range", [])));
        int other = await AddCallAsync();
        Assert.Equal(CorrectCallStatus.Corrected, await CorrectAsync(
            other, new CallCorrection(0, CallChannel.InPerson, null, [new StockEntry(_gauze, 0, true)])));

        // A call from before contents were recorded can still have its channel put right.
        int empty = await AddCallAsync(null, hasStock: false);
        Assert.Equal(CorrectCallStatus.Corrected, await CorrectAsync(empty, new CallCorrection(0, CallChannel.Phone, null, [])));
    }

    [Fact]
    public async Task Should_OnlyChangeTheTextOrRemove_When_TheCallHasCompetitorNotes()
    {
        int call = await AddCallAsync(null, hasStock: false);
        _db.CompetitorNotes.AddRange(
            new CompetitorNote { CallId = call, Number = 1, Text = "Mistake", Link = CompetitorNoteLink.None },
            new CompetitorNote
            {
                // The rep may not see the product any more, but the words are still theirs to correct.
                CallId = call, Number = 2, Text = "Half pirce", Link = CompetitorNoteLink.Products,
                Products = [new CompetitorNoteProduct { ProductId = _codeine }]
            });
        await _db.SaveChangesAsync();
        var correction = new CallCorrection(0, CallChannel.InPerson, null, [])
        {
            CompetitorNotes = [new CompetitorNoteText(2, "Half price")]
        };

        Assert.Equal(CorrectCallStatus.NothingLeft, await CorrectAsync(call, correction with { CompetitorNotes = [] }));
        Assert.Equal(CorrectCallStatus.AddsSomething, await CorrectAsync(
            call, correction with { CompetitorNotes = [new CompetitorNoteText(3, "Forgotten")] }));
        Assert.Equal(CorrectCallStatus.Corrected, await CorrectAsync(call, correction));
        Assert.Equal(CorrectCallStatus.Corrected, await CorrectAsync(call, correction));

        CompetitorNote kept = await _db.CompetitorNotes.AsNoTracking().Include(note => note.Products).SingleAsync();
        Assert.Equal((2, "Half price"), (kept.Number, kept.Text));
        Assert.Equal(_codeine, Assert.Single(kept.Products).ProductId);
        Assert.Equal(1, (await ReadAsync(call)).Revision);
    }

    [Fact]
    public async Task Should_OnlyKeepOrRemove_When_TheProductIsRestricted()
    {
        int call = await AddCallAsync();
        var changed = new CallCorrection(0, CallChannel.InPerson, "Spring range", [new StockEntry(_codeine, 5, false)]);

        Assert.Equal(CorrectCallStatus.ProductUnavailable, await CorrectAsync(call, changed));
        Assert.Equal(CorrectCallStatus.Corrected, await CorrectAsync(
            call, changed with { Stock = [new StockEntry(_codeine, 4, false), new StockEntry(_gauze, 1, false)] }));
        Assert.Equal(CorrectCallStatus.Corrected, await CorrectAsync(
            call, changed with { Revision = 1, Stock = [new StockEntry(_gauze, 1, false)] }));
        Assert.Equal([new StockEntry(_gauze, 1, false)], Entries(await ReadAsync(call)));
    }

    [Fact]
    public async Task Should_FindNothing_When_TheCallIsNotTheRepsAtThatLocation()
    {
        int call = await AddCallAsync();
        var correction = new CallCorrection(0, CallChannel.InPerson, "Changed", []);

        Assert.Equal(CorrectCallStatus.NotFound, await _store.CorrectAsync(_shop, "rep-aoife", call, correction));
        Assert.Equal(CorrectCallStatus.NotFound, await _store.CorrectAsync(_shop + 1, Colm, call, correction));
        Assert.Equal("Spring range", (await ReadAsync(call)).PitchNotes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_NotUndoTheOther_When_AnotherCorrectionIsSavedFirst(bool isSame)
    {
        int call = await AddCallAsync();
        var correction = new CallCorrection(0, CallChannel.InPerson, "Mine", [new StockEntry(_gauze, 7, false)]);
        CallCorrection winner = isSame ? correction : correction with { PitchNotes = "Theirs", Stock = [] };
        await using OrderingDbContext late = _database.CreateContext(
            new BeforeSaveInterceptor(() => CorrectAsync(call, winner)));

        CorrectCallStatus status = await new CallCorrectionStore(late, new RepProductStore(late, TimeProvider.System))
            .CorrectAsync(_shop, Colm, call, correction);

        Assert.Equal(isSame ? CorrectCallStatus.Corrected : CorrectCallStatus.Changed, status);
        Call saved = await ReadAsync(call);
        Assert.Equal((1, winner.PitchNotes), (saved.Revision, saved.PitchNotes));
        Assert.Equal(winner.Stock, Entries(saved));
    }

    private Task<CorrectCallStatus> CorrectAsync(int call, CallCorrection correction) =>
        _store.CorrectAsync(_shop, Colm, call, correction);

    private Task<Call> ReadAsync(int call) => _db.Calls.AsNoTracking()
        .Include(c => c.StockLines).Include(c => c.Orders).ThenInclude(o => o.Lines).SingleAsync(c => c.Id == call);

    private static StockEntry[] Entries(Call call) =>
        [.. call.StockLines.Select(line => new StockEntry(line.ProductId, line.Count, line.IsLow))];

    private async Task<int> AddCallAsync(string? pitchNotes = "Spring range", bool hasStock = true)
    {
        var call = new Call
        {
            SubmissionId = Guid.NewGuid(),
            LocationId = _shop,
            RepId = Colm,
            Channel = CallChannel.InPerson,
            CapturedAtUtc = Morning,
            PitchNotes = pitchNotes,
            StockLines = !hasStock
                ? []
                :
                [
                    new CallStockLine { ProductId = _gauze, Count = 2, IsLow = false },
                    new CallStockLine { ProductId = _tape, Count = null, IsLow = false },
                    new CallStockLine { ProductId = _codeine, Count = 4, IsLow = false }
                ],
            Orders =
            [
                new LocationOrder
                {
                    LocationId = _shop,
                    RepId = Colm,
                    State = LocationOrderState.Pending,
                    CapturedAtUtc = Morning,
                    Lines = [new LocationOrderLine { ProductId = _gauze, Quantity = 3, UnitPrice = 3.5m }]
                }
            ]
        };
        _db.Calls.Add(call);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return call.Id;
    }
}
