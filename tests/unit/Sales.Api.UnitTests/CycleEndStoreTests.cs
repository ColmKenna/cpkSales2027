using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

/// <summary>Colm owns the shop. The digest is that of Sunday 11 October.</summary>
public sealed class CycleEndStoreTests : OrderingTestBase
{
    private static readonly StaffMember Colm = new("rep-colm", "Colm", null);
    private static readonly StaffMember Aoife = new("rep-aoife", "Aoife", null);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 11, 9, 0, 0, TimeSpan.Zero));
    private CoverageStore _coverage = null!;
    private CycleEndStore _digest = null!;
    private CallStore _calls = null!;
    private RepStore _reps = null!;
    private int _customer;
    private int _shop;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        var geography = new GeographyStore(_db);
        int town = await geography.AddTownAsync("Rathdrum");
        var customers = new CustomerStore(_db);
        _customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _shop = (await customers.AddLocationAsync(_customer, "Murphy's", town)).Location!.Id;
        _reps = new RepStore(_db);
        _coverage = new CoverageStore(_db, geography, _reps, _clock);
        await AssignAsync(Colm, null);
        _digest = new CycleEndStore(_db, _clock);
        _calls = new CallStore(_db, _coverage, new RepProductStore(_db, _clock), _clock);
    }

    [Theory]
    [InlineData(10, 4)]
    [InlineData(11, 11)]
    [InlineData(12, 11)]
    [InlineData(17, 11)]
    [InlineData(18, 18)]
    public void Should_BringANewDigestEachSunday_When_DaysPass(int today, int digest) =>
        Assert.Equal(Oct(digest), CycleEndRules.DigestDay(Oct(today)));

    [Fact]
    public async Task Should_AskAboutVisitsThatReachedTheirLastDay_When_NobodyMadeThem()
    {
        int earlier = await AddVisitAsync(-10, 4), today = await AddVisitAsync(5, 11, scheduledOn: 13);
        await AddVisitAsync(6, 12);
        await AddVisitAsync(1, 7, VisitDueState.Done);
        await AddVisitAsync(2, 8, VisitDueState.Cancelled);

        CycleEndDigest digest = await _digest.ReadAsync(Colm.Id);

        Assert.Equal((Oct(11), Oct(11)), (digest.Today, digest.Day));
        Assert.Equal([(earlier, null), (today, Oct(13))], digest.Waiting.Select(visit => (visit.Id, visit.ScheduledOn)));
        Assert.Equal(("Murphy's", "Murphy Group", null), (digest.Waiting[0].Location.Name, digest.Waiting[0].Customer, digest.Waiting[0].CoveringFor));
        Assert.Empty(digest.Decided);
        Assert.Equal(2, await _digest.CountWaitingAsync(Colm.Id));
        Assert.Equal(0, await _digest.CountWaitingAsync(Aoife.Id));

        // What ends on Monday waits for the next Sunday.
        _clock.Advance(TimeSpan.FromDays(6));
        Assert.Equal(2, await _digest.CountWaitingAsync(Colm.Id));
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(3, await _digest.CountWaitingAsync(Colm.Id));
    }

    [Fact]
    public async Task Should_StayOverdueAndStopAsking_When_TheRepKeepsIt()
    {
        int visit = await AddVisitAsync(1, 7), other = await AddVisitAsync(2, 8);

        Assert.Equal(new SettledVisits(1, 0), await SettleAsync(visit, CycleEndDecision.KeepOverdue));

        _clock.Advance(TimeSpan.FromDays(7));
        CycleEndDigest digest = await _digest.ReadAsync(Colm.Id);
        Assert.Equal(other, Assert.Single(digest.Waiting).Id);
        EndedVisit kept = Assert.Single(digest.Decided);
        Assert.Equal((visit, CycleEndDecision.KeepOverdue), (kept.Id, kept.Decision));

        // A Call still completes it.
        await CallAsync();
        Assert.Equal(VisitDueState.Done, (await FindAsync(visit)).State);
        Assert.Empty((await _digest.ReadAsync(Colm.Id)).Decided);
    }

    [Fact]
    public async Task Should_AskAgain_When_AKeptVisitGotALaterDeadlineOrAnotherRep()
    {
        int visit = await AddVisitAsync(1, 7);
        await SettleAsync(visit, CycleEndDecision.KeepOverdue);
        await _db.VisitDues.ExecuteUpdateAsync(due => due.SetProperty(d => d.EndsOn, Oct(16)));
        Assert.Equal(0, await _digest.CountWaitingAsync(Colm.Id));
        Assert.Equal(new SettledVisits(0, 1), await SettleAsync(visit, CycleEndDecision.Missed));
        _clock.Advance(TimeSpan.FromDays(7));
        Assert.Equal(1, await _digest.CountWaitingAsync(Colm.Id));

        await SettleAsync(visit, CycleEndDecision.KeepOverdue);
        await AssignAsync(Aoife, Colm.Id);
        Assert.Equal(1, await _digest.CountWaitingAsync(Aoife.Id));
        Assert.Equal(new SettledVisits(0, 1), await SettleAsync(visit, CycleEndDecision.Missed));
    }

    [Fact]
    public async Task Should_CloseTheVisitWithItsReason_When_TheRepMarksItMissed()
    {
        int visit = await AddVisitAsync(1, 7, scheduledOn: 12), past = await AddVisitAsync(2, 8, scheduledOn: 6);
        await _digest.SettleAsync(Colm.Id,
        [
            new VisitSettlement(visit, CycleEndDecision.Missed, "Owner away"), new VisitSettlement(past, CycleEndDecision.Missed)
        ], onlyWaiting: true);

        VisitDue due = await FindAsync(visit);
        Assert.Equal((VisitDueState.Missed, "Owner away", null), (due.State, due.MissedReason, due.ScheduledOn));
        Assert.Equal((Colm.Id, _clock.GetUtcNow()), (due.SettledById, due.SettledAtUtc));
        Assert.Equal(Oct(6), (await FindAsync(past)).ScheduledOn);
        Assert.Equal(0, await _digest.CountWaitingAsync(Colm.Id));

        // Deciding for all the others leaves it alone, and choosing it again doesn't.
        Assert.Equal(new SettledVisits(0, 1), await SettleAsync(visit, CycleEndDecision.KeepOverdue, onlyWaiting: true));
        Assert.Equal(new SettledVisits(1, 0), await SettleAsync(visit, CycleEndDecision.KeepOverdue));
        due = await FindAsync(visit);
        Assert.Equal((VisitDueState.Open, null), (due.State, due.MissedReason));

        // It is final when the next digest is out.
        await SettleAsync(visit, CycleEndDecision.Missed);
        _clock.Advance(TimeSpan.FromDays(7));
        Assert.Empty((await _digest.ReadAsync(Colm.Id)).Decided);
        Assert.Equal(new SettledVisits(0, 1), await SettleAsync(visit, CycleEndDecision.KeepOverdue));
    }

    [Fact]
    public async Task Should_CompleteOnlyTheVisitThatWasOnTime_When_ACallFollowsMissedOnes()
    {
        int late = await AddVisitAsync(1, 7), today = await AddVisitAsync(5, 11);
        await SettleAsync(late, CycleEndDecision.Missed);
        await SettleAsync(today, CycleEndDecision.Missed);

        await CallAsync();

        Assert.Equal(VisitDueState.Missed, (await FindAsync(late)).State);
        VisitDue made = await FindAsync(today);
        Assert.Equal((VisitDueState.Done, null, true), (made.State, made.MissedReason, made.CallId is not null));

        // Somebody was there since, so it can't become overdue again.
        Assert.Empty((await _digest.ReadAsync(Colm.Id)).Decided);
    }

    [Fact]
    public async Task Should_StayMissed_When_TheLocationClosesOrItsVisitsAreGenerated()
    {
        await new VisitPlanStore(_db, new LocationSetupStore(_db), new VisitDueStore(_db, _clock), _clock).SetAsync(
            _shop, new VisitPlan(1, null, Oct(5)), new VisitPlan(null, null, null), "manager");
        int visit = await _db.VisitDues.Where(due => due.EndsOn == Oct(11)).Select(due => due.Id).SingleAsync(TestContext.Current.CancellationToken);
        await SettleAsync(visit, CycleEndDecision.Missed);

        Assert.Equal(0, await new VisitDueStore(_db, _clock).GenerateAsync(TestContext.Current.CancellationToken));
        await new PermanentClosureStore(_db, _clock).SetAsync(_customer, _shop, true, "head-office");

        Assert.Equal(VisitDueState.Missed, (await FindAsync(visit)).State);
        Assert.Empty((await _digest.ReadAsync(Colm.Id)).Decided);
    }

    [Fact]
    public async Task Should_AskTheCoveringRepAndThenTheOwner_When_TheVisitIsCovered()
    {
        int visit = await AddVisitAsync(5, 11), missed = await AddVisitAsync(4, 10);
        await _reps.SaveAsync(Aoife, TestContext.Current.CancellationToken);
        var absence = new PlannedAbsence
        {
            RepId = Colm.Id, StartsOn = Oct(5), EndsOn = Oct(12), ChangedById = "manager", ChangedAtUtc = _clock.GetUtcNow()
        };
        foreach (int id in new[] { visit, missed })
            _db.AbsenceVisits.Add(new AbsenceVisit
            {
                Absence = absence, VisitDueId = id, Decision = AbsenceDecision.Cover, CoveringRepId = Aoife.Id
            });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, await _digest.CountWaitingAsync(Colm.Id));
        Assert.All((await _digest.ReadAsync(Aoife.Id)).Waiting, row => Assert.Equal("Colm", row.CoveringFor));
        await _digest.SettleAsync(Aoife.Id,
            [new VisitSettlement(visit, CycleEndDecision.KeepOverdue), new VisitSettlement(missed, CycleEndDecision.Missed)], true);
        Assert.Single(await new RepHomeStore(_db, new BusinessCalendar(_clock)).ReadCoveringAsync(Aoife.Id));

        // Once the cover ends, the visit that was kept is Colm's to decide about.
        _clock.Advance(TimeSpan.FromDays(2));
        CycleEndDigest digest = await _digest.ReadAsync(Colm.Id);
        Assert.Equal((visit, null), (Assert.Single(digest.Waiting).Id, digest.Waiting[0].CoveringFor));
        Assert.Empty(digest.Decided);
        Assert.Equal(0, await _digest.CountWaitingAsync(Aoife.Id));
    }

    [Fact]
    public async Task Should_CountFromWhenTheRepDecided_When_ATabletSendsItAfterTheNextDigest()
    {
        int missed = await AddVisitAsync(1, 7, scheduledOn: 23), kept = await AddVisitAsync(2, 8), ended = await AddVisitAsync(6, 12);
        DateTimeOffset at = _clock.GetUtcNow();
        _clock.Advance(TimeSpan.FromDays(8));

        foreach (int i in new[] { 1, 2 })
        {
            Assert.Empty(await SaveCapturedAsync(missed, CycleEndDecision.Missed, at, "Owner away"));
            Assert.Empty(await SaveCapturedAsync(kept, CycleEndDecision.KeepOverdue, at));
        }

        VisitDue due = await FindAsync(missed);
        Assert.Equal((VisitDueState.Missed, "Owner away", null, at), (due.State, due.MissedReason, due.ScheduledOn, due.SettledAtUtc));
        Assert.Equal((VisitDueState.Open, Oct(8)), ((await FindAsync(kept)).State, (await FindAsync(kept)).KeptDueBy));

        // A change from the day of the first decision counts still, though that is final on the website by now.
        Assert.Empty(await SaveCapturedAsync(missed, CycleEndDecision.KeepOverdue, at.AddHours(1)));
        Assert.Equal((VisitDueState.Open, null), ((await FindAsync(missed)).State, (await FindAsync(missed)).MissedReason));

        // The digest of that day did not have this one yet.
        Assert.Equal([CaptureChange.VisitSettled], await SaveCapturedAsync(ended, CycleEndDecision.Missed, at));
    }

    [Fact]
    public async Task Should_LeaveTheVisit_When_SomethingElseHappenedToItSinceTheTabletKnewOfIt()
    {
        int made = await AddVisitAsync(1, 7), extended = await AddVisitAsync(2, 8), decided = await AddVisitAsync(3, 9);
        DateTimeOffset at = _clock.GetUtcNow();
        _clock.Advance(TimeSpan.FromHours(1));
        await _db.VisitDues.Where(due => due.Id == made).ExecuteUpdateAsync(
            due => due.SetProperty(d => d.State, VisitDueState.Done), TestContext.Current.CancellationToken);
        await _db.VisitDues.Where(due => due.Id == extended).ExecuteUpdateAsync(
            due => due.SetProperty(d => d.EndsOn, Oct(16)), TestContext.Current.CancellationToken);
        await SettleAsync(decided, CycleEndDecision.KeepOverdue);

        foreach (int visit in new[] { made, extended, decided })
            Assert.Equal([CaptureChange.VisitSettled], await SaveCapturedAsync(visit, CycleEndDecision.Missed, at));
        Assert.Empty(await SaveCapturedAsync(decided, CycleEndDecision.KeepOverdue, at));

        Assert.Equal(
            [VisitDueState.Done, VisitDueState.Open, VisitDueState.Open],
            await _db.VisitDues.AsNoTracking().OrderBy(due => due.Id).Select(due => due.State)
                .ToArrayAsync(TestContext.Current.CancellationToken));
        await AssignAsync(Aoife, Colm.Id);
        Assert.Equal(
            [CaptureChange.VisitSettled], await SaveCapturedAsync(decided, CycleEndDecision.Missed, _clock.GetUtcNow()));
    }

    private Task<CaptureChange[]> SaveCapturedAsync(
        int visit, CycleEndDecision decision, DateTimeOffset at, string? reason = null) =>
        _digest.SaveCapturedAsync(Colm.Id, new VisitSettlement(visit, decision, reason), at);

    private static DateOnly Oct(int day) => new DateOnly(2026, 10, 1).AddDays(day - 1);

    private Task<SettledVisits> SettleAsync(int visit, CycleEndDecision decision, bool onlyWaiting = false) =>
        _digest.SettleAsync(Colm.Id, [new VisitSettlement(visit, decision)], onlyWaiting);

    private async Task CallAsync() => Assert.Equal(
        SaveCallStatus.Saved,
        (await _calls.SaveAsync(
            _shop, Colm.Id, new CallSubmission(Guid.NewGuid(), CallChannel.InPerson, "New range", [], []))).Status);

    private Task<VisitDue> FindAsync(int visit) => _db.VisitDues.AsNoTracking().SingleAsync(due => due.Id == visit);

    private async Task<int> AddVisitAsync(
        int startsOn, int endsOn, VisitDueState state = VisitDueState.Open, int? scheduledOn = null)
    {
        var due = new VisitDue
        {
            LocationId = _shop, StartsOn = Oct(startsOn), EndsOn = Oct(endsOn), State = state,
            ScheduledOn = scheduledOn is { } day ? Oct(day) : null
        };
        _db.VisitDues.Add(due);
        await _db.SaveChangesAsync();
        return due.Id;
    }

    private async Task AssignAsync(StaffMember rep, string? from) => Assert.Equal(
        AssignStatus.Assigned,
        await _coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, _shop), rep, "manager", [new ExpectedMove(from, 1)]));
}
