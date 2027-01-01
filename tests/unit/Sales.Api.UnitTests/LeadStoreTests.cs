using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Prospecting;
using Sales.Api.Features.Tablet;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

/// <summary>It is half past midnight on Friday 9 October in Ireland, and still Thursday in UTC.</summary>
public sealed class LeadStoreTests : OrderingTestBase
{
    private const string Colm = "rep-colm";

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 8, 23, 30, 0, TimeSpan.Zero));
    private LeadStore _store = null!;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _store = Store(_db);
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
    public async Task Should_CountFromWhenTheRepFollowedUp_When_ATabletSendsItLater()
    {
        (LeadEntry entry, Guid snapshot) = await AddLeadOnTabletAsync();
        _clock.Advance(TimeSpan.FromDays(20));
        DateTimeOffset followedUp = _clock.GetUtcNow();
        _clock.Advance(TimeSpan.FromDays(1));
        LeadUpdate update = new(entry.SubmissionId, null, new OfflineCapture(snapshot, followedUp));

        UpdateLeadResult first = await _store.UpdateOfflineAsync(Colm, update);
        UpdateLeadResult again = await _store.UpdateOfflineAsync(Colm, update);

        Assert.Empty(first.Saved!.Changes);
        Assert.Equal((first.Saved.Id, 0), (again.Saved!.Id, again.Saved.Changes.Count));
        Lead saved = await _db.Leads.AsNoTracking().SingleAsync();
        Assert.Equal((followedUp, null), (saved.FollowedUpAtUtc, saved.ClosedAtUtc));

        // One that arrives late does not hide a later one.
        await _store.FollowUpAsync(Colm, saved.Id);
        Assert.Empty((await _store.UpdateOfflineAsync(Colm, update)).Saved!.Changes);
        Assert.Equal(_clock.GetUtcNow(), (await _db.Leads.AsNoTracking().SingleAsync()).FollowedUpAtUtc);
    }

    [Fact]
    public async Task Should_CloseTheLeadOnceForWhenTheRepDid_When_ATabletSendsItLater()
    {
        (LeadEntry entry, Guid snapshot) = await AddLeadOnTabletAsync();
        _clock.Advance(TimeSpan.FromHours(2));
        DateTimeOffset closed = _clock.GetUtcNow();
        _clock.Advance(TimeSpan.FromDays(1));
        LeadUpdate update = new(entry.SubmissionId, "Unit never opened", new OfflineCapture(snapshot, closed));

        Assert.Empty((await _store.UpdateOfflineAsync(Colm, update)).Saved!.Changes);
        Assert.Empty((await _store.UpdateOfflineAsync(Colm, update)).Saved!.Changes);
        Assert.Equal(
            [CaptureChange.LeadSettled],
            (await _store.UpdateOfflineAsync(Colm, update with { ClosedReason = "Now a bank" })).Saved!.Changes);
        Assert.Equal(
            [CaptureChange.LeadSettled],
            (await _store.UpdateOfflineAsync(Colm, update with { ClosedReason = null })).Saved!.Changes);

        Lead saved = await _db.Leads.AsNoTracking().SingleAsync();
        Assert.Equal((closed, "Unit never opened", null), (saved.ClosedAtUtc, saved.ClosedReason, saved.FollowedUpAtUtc));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_KeepWhatCameLater_When_ATabletClosesALeadThatWentOn(bool isConverted)
    {
        (LeadEntry entry, Guid snapshot) = await AddLeadOnTabletAsync();
        DateTimeOffset closed = _clock.GetUtcNow();
        _clock.Advance(TimeSpan.FromHours(1));
        int id = (await _db.Leads.AsNoTracking().SingleAsync()).Id;
        if (isConverted)
            await _db.Leads.ExecuteUpdateAsync(lead => lead.SetProperty(l => l.ConvertedAtUtc, _clock.GetUtcNow()));
        else
            await _store.FollowUpAsync(Colm, id);

        UpdateLeadResult result = await _store.UpdateOfflineAsync(
            Colm, new LeadUpdate(entry.SubmissionId, "Unit never opened", new OfflineCapture(snapshot, closed)));

        Assert.Equal([isConverted ? CaptureChange.LeadSettled : CaptureChange.LeadFollowedUp], result.Saved!.Changes);
        Assert.Null((await _db.Leads.AsNoTracking().SingleAsync()).ClosedAtUtc);
    }

    [Fact]
    public async Task Should_ChangeNothing_When_TheLeadOrTheSnapshotOfAnUpdateIsNotTheReps()
    {
        (LeadEntry entry, Guid snapshot) = await AddLeadOnTabletAsync();
        LeadUpdate update = new(entry.SubmissionId, "Mine now", new OfflineCapture(snapshot, _clock.GetUtcNow()));

        Assert.Equal(UpdateLeadStatus.NotInSnapshot, (await _store.UpdateOfflineAsync("rep-aoife", update)).Status);
        Assert.Equal(
            UpdateLeadStatus.NotFound,
            (await _store.UpdateOfflineAsync(Colm, update with { LeadSubmissionId = Guid.NewGuid() })).Status);
        Assert.Null((await _db.Leads.AsNoTracking().SingleAsync()).ClosedAtUtc);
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

    /// <summary>A lead of Colm's, and the id of a snapshot that a tablet of theirs took at the same moment.</summary>
    private async Task<(LeadEntry Lead, Guid Snapshot)> AddLeadOnTabletAsync()
    {
        LeadEntry entry = Entry();
        await _store.CaptureAsync(Colm, entry);
        await new RepStore(_db).SaveAsync(new StaffMember(Colm, "Colm", null));
        var snapshot = new RepSnapshot { Id = Guid.NewGuid(), RepId = Colm, TakenAtUtc = _clock.GetUtcNow(), LocationIds = [] };
        _db.RepSnapshots.Add(snapshot);
        await _db.SaveChangesAsync();
        return (entry, snapshot.Id);
    }

    private static LeadEntry Entry(DateOnly? actionableFrom = null) =>
        new(Guid.NewGuid(), "New chemist, Main Street Arklow", "Mentioned by Murphy's Rathdrum", actionableFrom);
}
