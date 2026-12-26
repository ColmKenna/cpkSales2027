using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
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
        _store = Store(_db);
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
            first = await Store(other).CaptureAsync(
                Colm, differs ? entry with { Description = "New vet, Aughrim" } : entry)));

        LeadSummary? second = await Store(db).CaptureAsync(Colm, entry);

        Assert.NotNull(first);
        Assert.Equal(differs ? null : first, second);
        Assert.Equal([first], (await _store.ListAsync(Colm)).Leads);
    }

    [Fact]
    public async Task Should_BecomeStaleAndActiveAgain_When_NothingHappensAndTheRepFollowsUp()
    {
        LeadSummary now = (await _store.CaptureAsync(Colm, Entry()))!;
        LeadSummary later = (await _store.CaptureAsync(Colm, Entry(Oct(16))))!;

        // Noon, so that the clocks going back doesn't change the day.
        _clock.Advance(TimeSpan.FromHours(12));

        _clock.Advance(TimeSpan.FromDays(20));
        Assert.All((await _store.ListAsync(Colm)).Leads, lead => Assert.Equal(LeadState.Active, lead.State));

        // Three weeks since it was captured. The other one's weeks count from its day.
        _clock.Advance(TimeSpan.FromDays(1));
        IReadOnlyList<LeadSummary> leads = (await _store.ListAsync(Colm)).Leads;
        Assert.Equal([(later.Id, LeadState.Active, null), (now.Id, LeadState.Stale, 3)],
            leads.Select(lead => (lead.Id, lead.State, lead.WeeksQuiet)));

        LeadChange followedUp = await _store.FollowUpAsync(Colm, now.Id);
        Assert.True(followedUp.IsSaved);
        Assert.Equal(now with { FollowedUpOn = Oct(30) }, followedUp.Lead);

        _clock.Advance(TimeSpan.FromDays(21));
        Assert.All((await _store.ListAsync(Colm)).Leads, lead => Assert.Equal(LeadState.Stale, lead.State));
    }

    [Fact]
    public async Task Should_KeepTheFirstReason_When_ALeadIsClosed()
    {
        int id = (await _store.CaptureAsync(Colm, Entry()))!.Id;
        LeadChange closed = await _store.CloseAsync(Colm, id, "Unit never opened");
        Assert.True(closed.IsSaved);
        Assert.Equal(
            (LeadState.Dead, Oct(9), "Unit never opened"),
            (closed.Lead!.State, closed.Lead.ClosedOn, closed.Lead.ClosedReason));

        // It stays dead, however long ago that was, and closing it again changes nothing.
        _clock.Advance(TimeSpan.FromDays(100));
        Assert.Equal(closed, await _store.CloseAsync(Colm, id, "Unit never opened"));
        Assert.Equal(closed with { IsSaved = false }, await _store.CloseAsync(Colm, id, "Now a bank"));
        Assert.Equal(closed with { IsSaved = false }, await _store.FollowUpAsync(Colm, id));
    }

    [Fact]
    public async Task Should_RefuseTheChange_When_TheLeadIsScheduledOrAnotherReps()
    {
        LeadSummary scheduled = (await _store.CaptureAsync(Colm, Entry(Oct(10))))!;
        Assert.Equal(new LeadChange(scheduled, false), await _store.FollowUpAsync(Colm, scheduled.Id));

        var missing = new LeadChange(null, false);
        Assert.Equal(missing, await _store.FollowUpAsync("rep-aoife", scheduled.Id));
        Assert.Equal(missing, await _store.CloseAsync("rep-aoife", scheduled.Id, "Not mine"));
        Assert.Equal([scheduled], (await _store.ListAsync(Colm)).Leads);
        Assert.True((await _store.CloseAsync(Colm, scheduled.Id, "It will be a bank")).IsSaved);
    }

    private LeadStore Store(OrderingDbContext db) =>
        new(db, _clock, Options.Create(new LeadOptions { StaleAfterWeeks = 3 }));

    private static DateOnly Oct(int day) => new(2026, 10, day);

    private static LeadEntry Entry(DateOnly? actionableFrom = null) =>
        new(Guid.NewGuid(), "New chemist, Main Street Arklow", "Mentioned by Murphy's Rathdrum", actionableFrom);
}
