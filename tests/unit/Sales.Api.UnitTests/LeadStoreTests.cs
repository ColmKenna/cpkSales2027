using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Data;
using Sales.Api.Features.Prospecting;

namespace Sales.Api.UnitTests;

/// <summary>It is half past midnight on Friday 9 October in Ireland, and still Thursday in UTC.</summary>
public sealed class LeadStoreTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 8, 23, 30, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private LeadStore _store = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _store = new LeadStore(_db, _clock);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_BeActiveOrScheduled_When_TheDayHasComeOrNot()
    {
        LeadSummary now = (await _store.CaptureAsync(Colm, Entry()))!;
        LeadSummary today = (await _store.CaptureAsync(Colm, Entry(Oct(9))))!;
        LeadSummary tomorrow = (await _store.CaptureAsync(Colm, Entry(Oct(10))))!;

        Assert.Equal(
            (LeadState.Active, LeadState.Active, LeadState.Scheduled), (now.State, today.State, tomorrow.State));
        Assert.Equal(Oct(9), now.CapturedOn);
        RepLeads mine = await _store.ListAsync(Colm);
        Assert.Equal(Oct(9), mine.Today);
        Assert.Equal([tomorrow, today, now], mine.Leads);
        Assert.Empty((await _store.ListAsync("rep-aoife")).Leads);

        // Its day comes, and nobody has to do anything.
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.All((await _store.ListAsync(Colm)).Leads, lead => Assert.Equal(LeadState.Active, lead.State));
    }

    [Fact]
    public async Task Should_SaveOneLead_When_TheSameOneIsSentAgain()
    {
        LeadEntry entry = Entry(Oct(20));
        LeadSummary saved = (await _store.CaptureAsync(Colm, entry))!;

        Assert.Equal(saved, await _store.CaptureAsync(Colm, entry));
        Assert.Null(await _store.CaptureAsync(Colm, entry with { Source = "Seen from the car" }));
        Assert.Equal([saved], (await _store.ListAsync(Colm)).Leads);

        // Another rep's submission ids have nothing to do with these.
        Assert.NotNull(await _store.CaptureAsync("rep-aoife", entry with { Source = "Seen from the car" }));
        Assert.Equal(2, await _db.Leads.CountAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_FindTheLead_When_ACopyOfTheRequestSavesFirst(bool differs)
    {
        LeadEntry entry = Entry();
        LeadSummary? first = null;
        await using OrderingDbContext other = _database.CreateContext();
        await using OrderingDbContext db = _database.CreateContext(new BeforeSaveInterceptor(async () =>
            first = await new LeadStore(other, _clock).CaptureAsync(
                Colm, differs ? entry with { Description = "New vet, Aughrim" } : entry)));

        LeadSummary? second = await new LeadStore(db, _clock).CaptureAsync(Colm, entry);

        Assert.NotNull(first);
        Assert.Equal(differs ? null : first, second);
        Assert.Equal([first], (await _store.ListAsync(Colm)).Leads);
    }

    private static DateOnly Oct(int day) => new(2026, 10, day);

    private static LeadEntry Entry(DateOnly? actionableFrom = null) =>
        new(Guid.NewGuid(), "New chemist, Main Street Arklow", "Mentioned by Murphy's Rathdrum", actionableFrom);
}
