using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Prospecting;
using Sales.Api.Features.Visits;
using Sales.Web.Services;

namespace Sales.Api.UnitTests;

/// <summary>Colm saves "Murphy's Pharmacy" in Arklow, where Aoife has the customer Murphy Group. It is 9 October 2026.</summary>
public sealed class DuplicateStoreTests : OrderingTestBase
{
    private const string Colm = "rep-colm";
    private const string Aoife = "rep-aoife";
    private const string Office = "office";

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 9, 9, 0, 0, TimeSpan.Zero));
    private CoverageStore _coverage = null!;
    private ProspectStore _prospects = null!;
    private DuplicateStore _store = null!;
    private int _arklow;
    private int _murphy;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        var geography = new GeographyStore(_db);
        var reps = new RepStore(_db);
        _coverage = new CoverageStore(_db, geography, reps, _clock);
        _prospects = new ProspectStore(
            _db, _clock, new LeadStore(_db, _clock, Options.Create(new LeadOptions())), geography,
            new RepProductStore(_db, _clock));
        _store = new DuplicateStore(_db, _clock, _coverage, _prospects);
        _arklow = await geography.AddTownAsync("Arklow");
        _murphy = await AddLocationAsync("Murphy Group", "Murphy Chemist");
        await reps.SaveAsync(new StaffMember(Colm, "Colm", null));
        await AssignAsync(_murphy, Aoife, "Aoife", null);
    }

    [Fact]
    public async Task Should_ShowBothRecordsWithTheOrderingPattern_When_AProspectIsLikeALocation()
    {
        await OrderAsync(_murphy, new DateOnly(2026, 1, 3), new DateOnly(2026, 2, 7), new DateOnly(2026, 3, 14), new DateOnly(2026, 3, 14));
        await OrderAsync(_murphy, LocationOrderState.Cancelled, new DateOnly(2026, 9, 1));
        int id = await SaveAsync(Colm);
        await SaveAsync(Colm, "Harbour Vet");

        WaitingDuplicates waiting = await _store.ListWaitingAsync();
        WaitingDuplicate listed = Assert.Single(waiting.Items);
        Assert.Equal((1, id, "Colm", new DateOnly(2026, 10, 9)), (waiting.Count, listed.ProspectId, listed.RepName, listed.SavedOn));
        var pattern = new OrderingPattern(new DateOnly(2026, 3, 14), 35);
        Assert.Equal(new WaitingMatch("Murphy Group", "Murphy Chemist", "Aoife", pattern), Assert.Single(listed.Matches));

        DuplicateReview review = (await _store.FindAsync(id))!;
        Assert.Equal(("Murphy's Pharmacy", "Colm"), (review.Prospect.Name, review.Prospect.RepName));
        ProspectVisit visit = Assert.Single(review.Prospect.Visits);
        Assert.Equal(("Ask for Mary", Susceptibility.High), (visit.Notes, visit.Rating!.Susceptibility));
        LocationMatch match = Assert.Single(review.Locations);
        Assert.Equal((Aoife, "Aoife", pattern, true, true), (match.OwnerId, match.OwnerName, match.Orders, match.CanKeep, match.CanHandOver));
        Assert.Empty(review.Prospects);
        Assert.Null(await _store.FindAsync(999));
        Assert.Equal(DecideDuplicateStatus.NotFound, await _store.DecideAsync(999, Office, New(1)));
    }

    [Fact]
    public async Task Should_CloseTheProspect_When_TheLocationStaysWithItsRep()
    {
        int id = await SaveAsync(Colm);
        LocationMatch match = await ReadLocationMatchAsync(id);
        var keep = new DuplicateDecision(DuplicateOutcome.KeptWithRep, [match.MatchId], match.MatchId, Aoife);

        Assert.Equal(DecideDuplicateStatus.Decided, await _store.DecideAsync(id, Office, keep));
        Assert.Equal(DecideDuplicateStatus.Decided, await _store.DecideAsync(id, Office, keep));
        Assert.Equal(DecideDuplicateStatus.Changed, await _store.DecideAsync(id, Office, keep with { Outcome = DuplicateOutcome.HandedOver }));
        Assert.Equal(DecideDuplicateStatus.Changed, await _store.DecideAsync(id, Office, New(match.MatchId)));

        SettledProspect settled = await ReadSettledAsync(Colm);
        Assert.Equal(("Murphy's Pharmacy", new DateOnly(2026, 10, 9), null), (settled.Prospect.Name, settled.SettledOn, settled.MergedIntoId));
        Assert.Equal(("Already covered by Aoife", null), (TextOf(settled.Outcome!), settled.Outcome!.Location));
        Assert.Empty(await _prospects.ReadOpenAsync(Colm));

        // The rep learns who has it, but not which customer it is, and can only read the prospect from now on.
        ProspectOutcome outcome = Assert.Single(await _prospects.ListAsync(Colm)).Outcome!;
        Assert.Equal(
            new ProspectOutcome(DuplicateOutcome.KeptWithRep, new DateOnly(2026, 10, 9), "Aoife", false, null, null, null, null),
            outcome);
        Assert.Equal("Already covered by Aoife", TextOf(outcome));
        Assert.Equal(outcome, (await _prospects.FindAsync(Colm, id))!.Outcome);
        Assert.Equal(CompleteProspectStatus.Closed,
            (await _prospects.CompleteAsync(Colm, id, 0, new ProspectDetails("12 Main Street", null, null))).Status);
        Assert.Null(await _prospects.RateAsync(Colm, id, Susceptibility.Low, null));
        Assert.Equal(Aoife, await OwnerAsync(_murphy));
        Assert.Equal(0, (await _store.ListWaitingAsync()).Count);
        Assert.Equal(outcome, (await _store.FindAsync(id))!.Outcome);
        DuplicateMatch decided = await _db.DuplicateMatches.AsNoTracking().SingleAsync();
        Assert.Equal((DuplicateOutcome.KeptWithRep, Office, _clock.GetUtcNow()), (decided.Outcome, decided.DecidedById, decided.DecidedAtUtc));
    }

    [Fact]
    public async Task Should_GiveTheLocationToTheRep_When_TheLapsedAccountIsHandedOver()
    {
        _clock.Advance(TimeSpan.FromDays(1));
        await OrderAsync(_murphy, new DateOnly(2026, 3, 14));
        int id = await SaveAsync(Colm);
        LocationMatch match = await ReadLocationMatchAsync(id);
        var handOver = new DuplicateDecision(DuplicateOutcome.HandedOver, [match.MatchId], match.MatchId, null);

        // Nothing happens while the location is with somebody whom Head Office did not see.
        Assert.Equal(DecideDuplicateStatus.Changed, await _store.DecideAsync(id, Office, handOver));
        handOver = handOver with { OwnerId = Aoife };
        Assert.Equal(DecideDuplicateStatus.Decided, await _store.DecideAsync(id, Office, handOver));
        Assert.Equal(DecideDuplicateStatus.Decided, await _store.DecideAsync(id, Office, handOver));

        // Orders since then do not change what the rep reads.
        _clock.Advance(TimeSpan.FromDays(7));
        await OrderAsync(_murphy, new DateOnly(2026, 10, 16));
        ProspectOutcome outcome = Assert.Single(await _prospects.ListAsync(Colm)).Outcome!;
        Assert.Equal(_murphy, outcome.Location!.Id);
        Assert.Equal(outcome, (await ReadSettledAsync(Colm)).Outcome);
        Assert.Equal("Already a customer — now assigned to you, last ordered 14 Mar 2026", TextOf(outcome));
        Assert.Equal(Colm, await OwnerAsync(_murphy));
        Assert.Equal(1, await _db.TerritoryAssignments.CountAsync(a => a.RepId == Colm && a.AssignedById == Office));
        Assert.Equal(RepOwnership.Former, await _coverage.ReadOwnershipAsync(_murphy, Aoife));
    }

    [Fact]
    public async Task Should_NotHandOver_When_TheRepHasItOrIsNotKnownOrItIsClosed()
    {
        int unknown = await SaveAsync("rep-new");
        LocationMatch match = await ReadLocationMatchAsync(unknown);
        Assert.Equal((true, false), (match.CanKeep, match.CanHandOver));
        var handOver = new DuplicateDecision(DuplicateOutcome.HandedOver, [match.MatchId], match.MatchId, Aoife);
        Assert.Equal(DecideDuplicateStatus.Changed, await _store.DecideAsync(unknown, Office, handOver));

        int own = await SaveAsync(Aoife, "Murphy Chemist");
        DuplicateReview review = (await _store.FindAsync(own))!;
        match = Assert.Single(review.Locations);
        Assert.Equal((true, true, false), (match.IsOwnedByProspectsRep, match.CanKeep, match.CanHandOver));
        int[] seen = Seen(review);
        handOver = new DuplicateDecision(DuplicateOutcome.HandedOver, seen, match.MatchId, Aoife);
        Assert.Equal(DecideDuplicateStatus.Changed, await _store.DecideAsync(own, Office, handOver));

        _db.PermanentClosures.Add(new PermanentClosure { LocationId = _murphy, ClosedAtUtc = _clock.GetUtcNow(), ClosedById = Office });
        await _db.SaveChangesAsync();
        match = Assert.Single((await _store.FindAsync(own))!.Locations);
        Assert.Equal((false, false), (match.CanKeep, match.CanHandOver));
        var keep = handOver with { Outcome = DuplicateOutcome.KeptWithRep };
        Assert.Equal(DecideDuplicateStatus.Changed, await _store.DecideAsync(own, Office, keep));
        await _db.PermanentClosures.ExecuteDeleteAsync();
        Assert.Equal(DecideDuplicateStatus.Decided, await _store.DecideAsync(own, Office, keep));
        ProspectOutcome outcome = Assert.Single(await _prospects.ListAsync(Aoife)).Outcome!;
        Assert.Equal(("Already your customer", _murphy), (TextOf(outcome), outcome.Location!.Id));
    }

    [Fact]
    public async Task Should_KeepOneProspectWithBothRepsNotes_When_TwoAreMerged()
    {
        int first = await SaveAsync(Aoife, "Harbour Vet");
        await _prospects.CompleteAsync(Aoife, first, 0, new ProspectDetails("1 Quay", "Mary", null));
        int second = await SaveAsync(Colm, "Harbour Vets");
        await _prospects.CompleteAsync(Colm, second, 0, new ProspectDetails(null, "John", null));
        DuplicateReview review = (await _store.FindAsync(second))!;
        ProspectMatch match = Assert.Single(review.Prospects);
        Assert.Equal(first, match.Prospect.Id);
        Assert.Null((await _store.FindAsync(first))!.Outcome);

        var merge = new DuplicateDecision(DuplicateOutcome.Merged, [match.MatchId], match.MatchId, null, second);
        Assert.Equal(DecideDuplicateStatus.Changed, await _store.DecideAsync(second, Office, merge with { KeptProspectId = 999 }));
        Assert.Equal(DecideDuplicateStatus.Decided, await _store.DecideAsync(second, Office, merge));
        Assert.Equal(DecideDuplicateStatus.Decided, await _store.DecideAsync(second, Office, merge));
        Assert.Equal(DecideDuplicateStatus.Changed, await _store.DecideAsync(second, Office, merge with { KeptProspectId = first }));

        // Colm's goes on. It has the address that it missed, and keeps the contact that it had.
        ProspectRecord kept = (await _prospects.FindAsync(Colm, second))!;
        Assert.Equal((new ProspectDetails("1 Quay", "John", null), 2), (kept.Details, kept.Revision));
        ProspectVisit merged = Assert.Single(kept.Merged);
        Assert.Equal((first, "Aoife", false, "Ask for Mary"), (merged.ProspectId, merged.RepName, merged.IsOwn, merged.Notes));
        Assert.True(Assert.Single(await _prospects.ListAsync(Colm)).HasMerged);

        // Aoife reads whose it is now, but not the name or the town of a prospect that is not theirs.
        foreach (ProspectOutcome outcome in new[]
                 {
                     Assert.Single(await _prospects.ListAsync(Aoife)).Outcome!,
                     (await _prospects.FindAsync(Aoife, first))!.Outcome!
                 })
        {
            Assert.Equal("Merged into the Prospect of Colm, who has your notes too", TextOf(outcome));
            Assert.Null(outcome.MergedInto);
        }

        // Their tablets say the same.
        ProspectVisit onTablet = Assert.Single(Assert.Single(await _prospects.ReadOpenAsync(Colm)).Merged);
        Assert.Equal((first, "Aoife", false, "Ask for Mary"), (onTablet.ProspectId, onTablet.RepName, onTablet.IsOwn, onTablet.Notes));
        SettledProspect gone = await ReadSettledAsync(Aoife);
        Assert.Equal((DuplicateOutcome.Merged, null, null), (gone.Outcome!.Outcome, gone.Outcome.MergedInto, gone.MergedIntoId));

        // A third one is compared with the one that goes on, and the notes of all stay together.
        int third = await SaveAsync(Colm, "Harbour Vet");
        match = Assert.Single((await _store.FindAsync(third))!.Prospects);
        Assert.Equal((second, 2), (match.Prospect.Id, match.Prospect.Visits.Count));
        await _store.DecideAsync(third, Office, merge with { SeenMatchIds = [match.MatchId], MatchId = match.MatchId, KeptProspectId = third });
        Assert.Equal([first, second], (await _prospects.FindAsync(Colm, third))!.Merged.Select(visit => visit.ProspectId));
        ProspectOutcome own = (await _prospects.FindAsync(Colm, second))!.Outcome!;
        Assert.Equal(("Merged into your other Prospect, Harbour Vet, which has these notes too", third), (TextOf(own), own.MergedInto!.Id));
        OpenProspect goesOn = Assert.Single(await _prospects.ReadOpenAsync(Colm));
        Assert.Equal(["Aoife", "Colm"], goesOn.Merged.Select(visit => visit.RepName));
        SettledProspect earlier = await ReadSettledAsync(Colm);
        Assert.Equal((own, goesOn.SubmissionId), (earlier.Outcome, earlier.MergedIntoId));
    }

    [Fact]
    public async Task Should_GiveATabletTheLatestClosedProspects_When_ThereAreMany()
    {
        for (int i = 0; i <= ProspectStore.MaxSettled; i++)
        {
            Prospect prospect = new()
            {
                SubmissionId = Guid.NewGuid(), RepId = Colm, LeadId = null, Name = $"Shop {i}", TownId = _arklow, Notes = null,
                CreatedAtUtc = _clock.GetUtcNow()
            };
            prospect.CloseAsLocation(DuplicateOutcome.KeptWithRep, _murphy, Aoife, _clock.GetUtcNow().AddMinutes(-i));
            _db.Prospects.Add(prospect);
        }

        await _db.SaveChangesAsync();

        SettledProspects settled = await _prospects.ReadSettledAsync(Colm);

        Assert.True(settled.HasEarlier);
        Assert.Equal(
            Enumerable.Range(0, ProspectStore.MaxSettled).Select(i => $"Shop {i}"), settled.Latest.Select(row => row.Prospect.Name));
        Assert.Empty((await _prospects.ReadSettledAsync(Aoife)).Latest);
    }

    [Fact]
    public async Task Should_AskAboutWhatGoesOn_When_AProspectWithOtherMatchesIsClosed()
    {
        // The first two were not like the location. The third is like all three.
        int doyle = await SaveAsync(Aoife, "Doyle");
        int murphyDoyle = await SaveAsync(Aoife, "Murphy Doyle");
        int later = await SaveAsync(Colm, "Murphy Doyle Pharmacy");
        DuplicateReview review = (await _store.FindAsync(later))!;
        Assert.Equal([doyle, murphyDoyle], review.Prospects.Select(match => match.Prospect.Id));
        LocationMatch location = Assert.Single(review.Locations);

        // Every match has to be seen, because the decision is about all of them.
        var keep = new DuplicateDecision(DuplicateOutcome.KeptWithRep, [location.MatchId], location.MatchId, Aoife);
        Assert.Equal(DecideDuplicateStatus.Changed, await _store.DecideAsync(later, Office, keep));
        Assert.Equal(DecideDuplicateStatus.Decided, await _store.DecideAsync(later, Office, keep with { SeenMatchIds = Seen(review) }));

        // Doyle was only like the one that is gone, and is now asked about the location. The other one was already.
        Assert.Equal(_murphy, (await ReadLocationMatchAsync(doyle)).Location.Id);
        review = (await _store.FindAsync(murphyDoyle))!;
        Assert.Equal(_murphy, Assert.Single(review.Locations).Location.Id);
        ProspectMatch match = Assert.Single(review.Prospects);
        Assert.Equal(3, await _db.DuplicateMatches.CountAsync(m => m.Outcome == null));

        // Merging leaves one question about the location, whichever of the two goes on.
        await _store.DecideAsync(murphyDoyle, Office, new DuplicateDecision(
            DuplicateOutcome.Merged, Seen(review), match.MatchId, null, doyle));
        WaitingDuplicate waiting = Assert.Single((await _store.ListWaitingAsync()).Items);
        Assert.Equal((doyle, 1), (waiting.ProspectId, waiting.Matches.Count));

        // A new one that is like a closed one is asked about what that was.
        int another = await SaveAsync(Colm, "Murphy Doyle");
        review = (await _store.FindAsync(another))!;
        Assert.Equal((1, doyle), (review.Locations.Count, Assert.Single(review.Prospects).Prospect.Id));
    }

    [Fact]
    public async Task Should_LetTheRepGoOn_When_TheProspectIsNew()
    {
        int second = await AddLocationAsync("Murphy Bros", "Murphy Bros");
        int id = await SaveAsync(Colm);
        DuplicateReview review = (await _store.FindAsync(id))!;
        Assert.Equal([_murphy, second], review.Locations.Select(match => match.Location.Id));
        Assert.Null(review.Locations[1].OwnerName);

        Assert.Equal(DecideDuplicateStatus.Changed, await _store.DecideAsync(id, Office, New(Seen(review)[0])));
        Assert.Equal(DecideDuplicateStatus.Decided, await _store.DecideAsync(id, Office, New(Seen(review))));
        Assert.Equal(DecideDuplicateStatus.Decided, await _store.DecideAsync(id, Office, New(Seen(review))));

        Assert.Null(Assert.Single(await _prospects.ListAsync(Colm)).Outcome);
        Assert.Equal(CompleteProspectStatus.Saved,
            (await _prospects.CompleteAsync(Colm, id, 0, new ProspectDetails("12 Main Street", null, null))).Status);
        Assert.Equal(0, (await _store.ListWaitingAsync()).Count);

        // Being one location means not being the other.
        int another = await SaveAsync(Colm, "Murphy");
        review = (await _store.FindAsync(another))!;
        LocationMatch unowned = review.Locations.Single(match => match.Location.Id == second);
        await _store.DecideAsync(another, Office, new DuplicateDecision(
            DuplicateOutcome.KeptWithRep, Seen(review), unowned.MatchId));
        Assert.Equal("Already a customer, without a rep", TextOf((await _prospects.FindAsync(Colm, another))!.Outcome!));
        Assert.Equal(0, (await _store.ListWaitingAsync()).Count);
    }

    [Fact]
    public async Task Should_AskHeadOffice_When_TwoProspectsGetTheSameAddress()
    {
        int first = await SaveAsync(Aoife, "Harbour Vet");
        int second = await SaveAsync(Colm, "Kavanagh");
        await _prospects.CompleteAsync(Aoife, first, 0, new ProspectDetails("12 Main Street", null, null));
        Assert.Equal(0, (await _store.ListWaitingAsync()).Count);

        await _prospects.CompleteAsync(Colm, second, 0, new ProspectDetails("12 Main St., Arklow", null, null));
        DuplicateReview review = (await _store.FindAsync(second))!;
        Assert.Equal(first, Assert.Single(review.Prospects).Prospect.Id);

        // Once decided, the same two are not compared again.
        await _store.DecideAsync(second, Office, New(Seen(review)));
        await _prospects.CompleteAsync(Aoife, first, 1, new ProspectDetails("12 Main St", null, null));
        Assert.Equal(0, (await _store.ListWaitingAsync()).Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_AskHeadOffice_When_AProspectAndALocationGetTheSameAddress(bool isLocationFirst)
    {
        const string address = "12 Main Street\nArklow\nCo. Wicklow";
        int location = await AddLocationAsync("Byrne Group", "Byrne's");
        int prospect = await SaveAsync(Colm, "Harbour Vet");

        if (isLocationFirst)
            await SetAddressAsync(location, null, address);
        await _prospects.CompleteAsync(Colm, prospect, 0, new ProspectDetails("12 Main St.", null, null));
        if (!isLocationFirst)
        {
            Assert.Equal(0, (await _store.ListWaitingAsync()).Count);
            await SetAddressAsync(location, null, address);
        }

        DuplicateReview review = (await _store.FindAsync(prospect))!;
        LocationMatch match = Assert.Single(review.Locations);
        Assert.Equal((location, address, "12 Main St."), (match.Location.Id, match.Address, review.Prospect.Address));

        // Once decided, the same two are not compared again, whichever address changes.
        await _store.DecideAsync(prospect, Office, New(Seen(review)));
        await SetAddressAsync(location, address, "12 Main Street");
        await _prospects.CompleteAsync(Colm, prospect, 1, new ProspectDetails("12 Main Street", null, null));
        Assert.Equal(0, (await _store.ListWaitingAsync()).Count);

        // The same words in another town are another place.
        County wicklow = await _db.Counties.SingleAsync();
        int elsewhere = (await new GeographyStore(_db).AddAsync("Bray", wicklow.RegionId, wicklow.Id)).Place!.Id;
        await _db.Locations.Where(l => l.Id == _murphy).ExecuteUpdateAsync(l => l.SetProperty(row => row.TownId, elsewhere));
        _db.ChangeTracker.Clear();
        await SetAddressAsync(_murphy, null, "12 Main Street");
        Assert.Equal(0, (await _store.ListWaitingAsync()).Count);
    }

    [Theory]
    [InlineData("12 Main Street", "12 Main St., Arklow", true)]
    [InlineData("12 Main Street", "12 Main Street, Arklow, Co. Wicklow", true)]
    [InlineData("12 Main Street, Wicklow", "12 Main Street, County Wicklow, Ireland", true)]
    [InlineData("12 Main Street, Co. Wicklow", "14 Main Street, Co. Wicklow", false)]
    [InlineData("12 Main Street", "14 Main Street", false)]
    [InlineData("Main Street", "Main Street", false)]
    [InlineData("12 Main Street\nY14 AB12", "y14ab12", true)]
    [InlineData("12 Main Street, Y14 AB12", "12 Main Street, Y14 AB13", false)]
    [InlineData("12 Main Street, Y14 AB12", "12 Main Street", true)]
    [InlineData("Unit 4, Bridgewater Centre", "Bridgewater Centre, Unit 4", true)]
    public void Should_TellWhetherTwoAddressesAreAlike_When_TheyAreInOneTown(string address, string other, bool expected)
    {
        Assert.Equal(expected, BusinessAddresses.AreAlike(address, other, "Arklow", "Wicklow"));
        Assert.Equal(expected, BusinessAddresses.AreAlike(other, address, "Arklow", "Wicklow"));
    }

    [Theory]
    [InlineData("", "No Accepted Orders")]
    [InlineData("0", "Last order 14 Mar 2026 · too few Orders to see a pattern")]
    [InlineData("0 0 35", "Last order 14 Mar 2026 · too few Orders to see a pattern")]
    [InlineData("0 35 70", "Last order 14 Mar 2026 · previously ordered roughly every 5 weeks")]
    [InlineData("70 0 200 32", "Last order 14 Mar 2026 · previously ordered roughly every 5 weeks")]
    [InlineData("0 7 15", "Last order 14 Mar 2026 · previously ordered roughly every week")]
    [InlineData("0 3 5 8", "Last order 14 Mar 2026 · previously ordered roughly every 3 days")]
    [InlineData("0 1 2", "Last order 14 Mar 2026 · previously ordered roughly every day")]
    public void Should_DescribeHowTheLocationOrdered_When_ItHasOrders(string daysBefore, string expected)
    {
        var pattern = OrderingPattern.From(daysBefore.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(days => new DateOnly(2026, 3, 14).AddDays(-int.Parse(days))));

        Assert.Equal(expected, new OrderingPatternDto(pattern.LastOrderedOn, pattern.UsualGapDays).Text);
    }

    private static DuplicateDecision New(params int[] seen) => new(DuplicateOutcome.New, seen);

    private static int[] Seen(DuplicateReview review) =>
        [.. review.Locations.Select(match => match.MatchId), .. review.Prospects.Select(match => match.MatchId)];

    private static string TextOf(ProspectOutcome outcome) => new ProspectOutcomeDto(
        outcome.Outcome.ToString(), outcome.DecidedOn, outcome.RepName, outcome.IsOwn, null, null, outcome.LastOrderedOn,
        outcome.MergedInto is { } kept ? new ProspectDto(kept.Id, kept.Name, null!) : null).Text;

    private async Task<SettledProspect> ReadSettledAsync(string repId)
    {
        SettledProspects settled = await _prospects.ReadSettledAsync(repId);
        Assert.False(settled.HasEarlier);
        return Assert.Single(settled.Latest);
    }

    private async Task<LocationMatch> ReadLocationMatchAsync(int prospectId) =>
        Assert.Single((await _store.FindAsync(prospectId))!.Locations);

    private async Task SetAddressAsync(int location, string? from, string address) =>
        Assert.Equal(SetAddressStatus.Saved, await new CustomerStore(_db).SetAddressAsync(
            await _db.Locations.Where(l => l.Id == location).Select(l => l.CustomerId).SingleAsync(),
            location,
            address,
            from,
            _clock.GetUtcNow()));

    private async Task<int> SaveAsync(string repId, string name = "Murphy's Pharmacy") =>
        (await _prospects.CreateAsync(repId, new ProspectEntry(
            Guid.NewGuid(), null, name, _arklow, Susceptibility.High, null, "Ask for Mary"))).Prospect!.Id;

    private Task<string?> OwnerAsync(int location) =>
        _db.OwnersNow().Where(owner => owner.Location.Id == location).Select(owner => owner.RepId).SingleAsync();

    private async Task AssignAsync(int location, string repId, string name, string? from) =>
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, location), new StaffMember(repId, name, null), "manager",
            [new ExpectedMove(from, 1)]));

    private Task OrderAsync(int location, params DateOnly[] days) => OrderAsync(location, LocationOrderState.Accepted, days);

    private async Task OrderAsync(int location, LocationOrderState state, params DateOnly[] days)
    {
        _db.LocationOrders.AddRange(days.Select(day =>
        {
            DateTimeOffset at = BusinessCalendar.At(day, new TimeOnly(10, 0));
            return new LocationOrder
            {
                LocationId = location, RepId = Aoife, State = state, CapturedAtUtc = at, SubmittedAtUtc = at,
                AcceptedAtUtc = state == LocationOrderState.Accepted ? at : null
            };
        }));
        await _db.SaveChangesAsync();
    }

    private async Task<int> AddLocationAsync(string customer, string location)
    {
        var customers = new CustomerStore(_db);
        int id = (await customers.AddAsync(customer))!.Id;
        return (await customers.AddLocationAsync(id, location, _arklow)).Location!.Id;
    }
}
