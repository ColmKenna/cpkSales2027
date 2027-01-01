using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Prospecting;
using Sales.Api.Features.Tablet;
using Sales.Api.Features.Visits;
using Sales.Platform.IntegrationTests;

namespace Sales.Api.UnitTests;

/// <summary>Colm takes orders at prospects in Arklow, which is Aoife's town. It is 10:00 in Ireland on 9 October 2026.</summary>
public sealed class ProspectConversionTests : OrderingTestBase
{
    private const string Colm = "rep-colm";
    private const string Aoife = "rep-aoife";
    private const string Office = "office";

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 9, 9, 0, 0, TimeSpan.Zero));
    private CoverageStore _coverage = null!;
    private CustomerStore _customers = null!;
    private RepLocationStore _hub = null!;
    private ProspectStore _prospects = null!;
    private ProspectLocationStore _locations = null!;
    private DuplicateStore _duplicates = null!;
    private int _arklow;
    private int _pharmacy;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        var geography = new GeographyStore(_db);
        var reps = new RepStore(_db);
        var products = new RepProductStore(_db, _clock);
        _coverage = new CoverageStore(_db, geography, reps, _clock);
        _customers = new CustomerStore(_db);
        _hub = new RepLocationStore(
            _db, _coverage, new LocationPositionStore(_db, _coverage, _clock),
            new TemporaryClosureStore(_db, _coverage, _clock), products,
            new ChainStore(_db, _coverage, products, new BusinessCalendar(_clock)), new BusinessCalendar(_clock));
        _prospects = new ProspectStore(
            _db, _clock, new LeadStore(_db, _clock, Options.Create(new LeadOptions())), geography, products);
        _locations = new ProspectLocationStore(_db, _coverage, reps);
        _duplicates = new DuplicateStore(_db, _clock, _coverage, _prospects);
        _arklow = await geography.AddTownAsync("Arklow");
        await _coverage.AssignAsync(new PlaceKey(CoverageLevel.Town, _arklow), new StaffMember(Aoife, "Aoife", null), "manager", []);
        var type = new LocationType { Name = "Pharmacy", NormalizedName = "PHARMACY" };
        _db.LocationTypes.Add(type);
        await _db.SaveChangesAsync();
        _pharmacy = type.Id;
    }

    [Fact]
    public async Task Should_GiveTheProspectALocationOfTheRep_When_TheyStartACallOrOrder()
    {
        int id = await SaveAsync(position: new PositionReading(new GeoPosition(52.79, -6.16), 12));

        int location = await OpenAsync(id);
        Assert.Equal(location, await OpenAsync(id));

        // It is the rep's although Aoife has the town, and Head Office sees no customer yet.
        Assert.Equal(Colm, await OwnerAsync(location));
        RepLocation hub = (await _hub.FindAsync(location, Colm))!;
        Assert.Equal((true, id, true), (hub.IsProspect, hub.ProspectId, hub.IsAssigned));
        Assert.Equal(52.79, Assert.Single(hub.Positions).Latitude);
        Assert.True(Assert.Single((await _hub.SearchAsync(Colm, "harbour", null))!.Items).IsProspect);
        Assert.Empty((await _customers.ListAsync(null)).Items);
        int customer = await _db.Locations.Where(l => l.Id == location).Select(l => l.CustomerId).SingleAsync();
        Assert.Null(await _customers.FindAsync(customer, null));
        Assert.Null(await new ContactStore(_db).FindLocationAsync(customer, location));
        Assert.Equal(
            AddLocationStatus.CustomerNotFound, (await _customers.AddLocationAsync(customer, "Second", _arklow)).Status);
        Assert.All(
            (await new LocationGapStore(_db, _coverage).ListAsync(LocationGap.NoProfile, null))!.Counts, count => Assert.Equal(0, count.Value));

        // The same name is free for a customer, and the prospect's own location is no duplicate of the next one like it.
        Assert.NotNull(await _customers.AddAsync("Harbour Vet"));
        int alike = await SaveAsync(Aoife);
        DuplicateReview review = (await _duplicates.FindAsync(alike))!;
        Assert.Empty(review.Locations);
        Assert.Equal(id, Assert.Single(review.Prospects).Prospect.Id);

        Assert.Equal(OpenProspectLocationStatus.NotFound, (await _locations.OpenAsync(Member(Aoife), id)).Status);
        await _coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, location), Member(Aoife), "manager", [new ExpectedMove(Colm, 1)]);
        Assert.Equal(OpenProspectLocationStatus.NotAssigned, (await _locations.OpenAsync(Member(Colm), id)).Status);
    }

    [Fact]
    public async Task Should_MakeTheProspectACustomer_When_ItsFirstOrderIsAccepted()
    {
        int id = await SaveAsync();
        await _prospects.CompleteAsync(Colm, id, 0, new ProspectDetails("12 Main Street", "Mary Walsh", _pharmacy));
        int location = await OpenAsync(id);
        await OrderAsync(location, LocationOrderState.Draft);
        await OrderAsync(location, LocationOrderState.Cancelled);
        await AcceptDueAsync();
        Assert.Null((await _prospects.FindAsync(Colm, id))!.CustomerSince);

        int order = await OrderAsync(location, LocationOrderState.Pending);
        HeadOfficeOrderDetails before = await ReadOrderAsync(order);
        Assert.Equal(new OrderProspect("Mary Walsh", "Pharmacy", null, false), before.Prospect);
        Assert.Equal("12 Main Street", before.Address);
        Assert.True(Assert.Single((await Orders().ListAsync(LocationOrderState.Pending, null))!.Items).IsProspect);
        await AcceptDueAsync();
        await AcceptDueAsync();

        var today = new DateOnly(2026, 10, 11);
        Assert.Equal(today, (await _prospects.FindAsync(Colm, id))!.CustomerSince);
        Assert.Equal(today, Assert.Single(await _prospects.ListAsync(Colm)).CustomerSince);
        HeadOfficeOrderDetails after = await ReadOrderAsync(order);
        Assert.Equal((LocationOrderState.Accepted, today, true), (after.State, after.Prospect!.CustomerSince, after.Prospect.IsFirstOrder));
        CustomerSummary customer = Assert.Single((await _customers.ListAsync(null)).Items);
        Assert.Equal("Harbour Vet", customer.Name);
        LocationDetails details = (await new ContactStore(_db).FindLocationAsync(customer.Id, location))!;
        Assert.Equal("12 Main Street", details.Address);
        ContactWithType contact = Assert.Single(details.Contacts);
        Assert.Equal(("Mary Walsh", contact.Id), (contact.Name, details.MainContactId));
        Assert.Equal(_pharmacy, await _db.Locations.Where(l => l.Id == location).Select(l => l.TypeId).SingleAsync());
        Assert.False((await _hub.FindAsync(location, Colm))!.IsProspect);

        // Later orders change nothing, and what the customer has is Head Office's from now on.
        await OrderAsync(location, LocationOrderState.Pending);
        await AcceptDueAsync();
        Assert.True((await ReadOrderAsync(order)).Prospect!.IsFirstOrder);
        Assert.Null(await _prospects.RateAsync(Colm, id, Susceptibility.Low, null));
        Assert.Equal(CompleteProspectStatus.Closed,
            (await _prospects.CompleteAsync(Colm, id, 1, new ProspectDetails("13 Main Street", "Mary Walsh", _pharmacy))).Status);
    }

    [Fact]
    public async Task Should_StayAProspect_When_TheOrderIsNotAccepted()
    {
        int id = await SaveAsync();
        int location = await OpenAsync(id);
        int order = await OrderAsync(location, LocationOrderState.Pending, isSupplied: false);

        await AcceptDueAsync();

        HeadOfficeOrderDetails lost = await ReadOrderAsync(order);
        Assert.Equal(LocationOrderState.Cancelled, lost.State);
        Assert.Equal(NotSuppliedReason.Retired, Assert.Single(lost.NotSupplied).Reason);
        Assert.Null(lost.Prospect!.CustomerSince);
        Assert.True((await _hub.FindAsync(location, Colm))!.IsProspect);
        Assert.Empty((await _customers.ListAsync(null)).Items);
    }

    [Fact]
    public async Task Should_AddWhatWasMissing_When_TheRepCompletesACustomer()
    {
        await _customers.AddAsync("Harbour Vet");
        await _customers.AddAsync("Harbour Vet (Arklow)");
        int id = await SaveAsync();
        int location = await ConvertAsync(id);

        // Another customer had the name.
        Assert.Equal("Harbour Vet (Arklow 2)", await _db.Locations.Where(l => l.Id == location).Select(l => l.Customer.Name).SingleAsync());
        CompleteProspectResult saved = await _prospects.CompleteAsync(Colm, id, 0, new ProspectDetails("12 Main Street", null, _pharmacy));
        Assert.Equal([ProspectDetail.ContactDetails], saved.Progress!.ToComplete);
        Assert.Equal("12 Main Street", (await _hub.FindAsync(location, Colm))!.Address);
        int customer = await _db.Locations.Where(l => l.Id == location).Select(l => l.CustomerId).SingleAsync();
        Assert.Equal(SetAddressStatus.Saved, await _customers.SetAddressAsync(
            customer, location, null, "12 Main Street", _clock.GetUtcNow()));
        saved = await _prospects.CompleteAsync(Colm, id, 1, new ProspectDetails("12 Main Street", "Mary Walsh", _pharmacy));
        Assert.Equal(CompleteProspectStatus.Saved, saved.Status);
        Assert.Null((await _hub.FindAsync(location, Colm))!.Address);
        HeadOfficeOrderDetails first = await ReadOrderAsync(
            await _db.LocationOrders.Where(o => o.LocationId == location).Select(o => o.Id).SingleAsync());
        Assert.Equal((null, true), (first.Address, first.Prospect!.IsFirstOrder));
        var now = await _db.Locations.AsNoTracking().Where(l => l.Id == location).Select(l => new { l.TypeId, l.MainContact!.Name }).SingleAsync();
        Assert.Equal((_pharmacy, "Mary Walsh"), (now.TypeId, now.Name));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_MoveTheRecords_When_TheProspectIsALocation(bool isHandedOver)
    {
        int customer = (await _customers.AddAsync("Harbour Vet"))!.Id;
        int known = (await _customers.AddLocationAsync(customer, "Harbour Vet", _arklow)).Location!.Id;
        int id = await SaveAsync();
        int location = await OpenAsync(id);
        int order = await OrderAsync(location, LocationOrderState.Pending);
        int call = await CallAsync(location);
        DuplicateReview review = (await _duplicates.FindAsync(id))!;
        Assert.Equal((1, true), (review.Prospect.OpenOrders, review.Prospect.HasRecords));
        LocationMatch match = Assert.Single(review.Locations);

        Assert.Equal(DecideDuplicateStatus.Decided, await _duplicates.DecideAsync(id, Office, new DuplicateDecision(
            isHandedOver ? DuplicateOutcome.HandedOver : DuplicateOutcome.KeptWithRep, [match.MatchId], match.MatchId, Aoife)));

        // The order goes on at the customer, and nothing is left at the prospect.
        await AcceptDueAsync();
        HeadOfficeOrderDetails moved = await ReadOrderAsync(order);
        Assert.Equal((LocationOrderState.Accepted, known, (OrderProspect?)null), (moved.State, moved.Location.Id, moved.Prospect));
        Assert.Equal(known, await _db.Calls.Where(c => c.Id == call).Select(c => c.LocationId).SingleAsync());
        Assert.True(await _db.IsClosedForGoodAsync(location, default));
        Assert.Single((await _customers.ListAsync(null)).Items);
        Assert.Null((await _prospects.FindAsync(Colm, id))!.CustomerSince);
        Assert.Equal(isHandedOver ? [known] : [], (await _hub.SearchAsync(Colm, null, null))!.Items.Select(item => item.Id));
        Assert.Equal(OpenProspectLocationStatus.Closed, (await _locations.OpenAsync(Member(Colm), id)).Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_GoOnWithTheRecordsOfBoth_When_ProspectsAreMerged(bool keptHasLocation)
    {
        int kept = await SaveAsync(Aoife, "Harbour Vets");
        int gone = await SaveAsync();
        await new RepStore(_db).SaveAsync(Member(Aoife));
        int? own = keptHasLocation ? await OpenAsync(kept, Aoife) : null;
        int location = await OpenAsync(gone);
        int order = await OrderAsync(location, LocationOrderState.Pending);
        ProspectMatch match = Assert.Single((await _duplicates.FindAsync(gone))!.Prospects);

        Assert.Equal(DecideDuplicateStatus.Decided, await _duplicates.DecideAsync(gone, Office, new DuplicateDecision(
            DuplicateOutcome.Merged, [match.MatchId], match.MatchId, null, kept)));
        await AcceptDueAsync();

        int goesOnAt = own ?? location;
        Assert.Equal(goesOnAt, (await ReadOrderAsync(order)).Location.Id);
        Assert.Equal(Aoife, await OwnerAsync(goesOnAt));
        ProspectRecord record = (await _prospects.FindAsync(Aoife, kept))!;
        Assert.Equal((goesOnAt, new DateOnly(2026, 10, 10)), (record.LocationId, record.CustomerSince));
        Assert.Equal("Harbour Vets", Assert.Single((await _customers.ListAsync(null)).Items).Name);
        Assert.Equal(keptHasLocation, await _db.IsClosedForGoodAsync(location, default));
    }

    [Fact]
    public async Task Should_AskAboutTheNewCustomerInstead_When_AProspectWithOpenQuestionsConverts()
    {
        int customer = (await _customers.AddAsync("Harbour Vet"))!.Id;
        await _customers.AddLocationAsync(customer, "Harbour Vet", _arklow);
        int id = await SaveAsync();
        int alike = await SaveAsync(Aoife, "Harbour Vets");
        int location = await ConvertAsync(id);

        // The other prospect can now be that customer.
        DuplicateReview other = (await _duplicates.FindAsync(alike))!;
        Assert.Contains(other.Locations, match => match.Location.Id == location);
        Assert.Empty(other.Prospects);

        // This one is a customer of its own, which can't be joined with another.
        DuplicateReview review = (await _duplicates.FindAsync(id))!;
        Assert.Equal(new DateOnly(2026, 10, 10), review.CustomerSince);
        LocationMatch match = Assert.Single(review.Locations);
        Assert.Equal((false, false), (match.CanKeep, match.CanHandOver));
        Assert.Equal(DecideDuplicateStatus.Changed, await _duplicates.DecideAsync(id, Office, new DuplicateDecision(
            DuplicateOutcome.KeptWithRep, [match.MatchId], match.MatchId, Aoife)));
        Assert.Equal(DecideDuplicateStatus.Decided, await _duplicates.DecideAsync(
            id, Office, new DuplicateDecision(DuplicateOutcome.New, [match.MatchId])));

        // The next prospect like it is compared with the customer, once.
        DuplicateReview next = (await _duplicates.FindAsync(await SaveAsync(Colm, "Harbour Vet")))!;
        Assert.Single(next.Locations, found => found.Location.Id == location);
        Assert.Equal(alike, Assert.Single(next.Prospects).Prospect.Id);
    }

    [Fact]
    public async Task Should_OnlyAddWhatIsMissing_When_ATabletSendsDetailsOfACustomer()
    {
        int id = await SaveAsync();
        await _prospects.CompleteAsync(Colm, id, 0, new ProspectDetails("12 Main Street", null, null));
        Guid snapshot = await TakeSnapshotAsync();
        int location = await ConvertAsync(id);
        ProspectUpdate update = await UpdateAsync(
            id, snapshot, new ProspectDetails("12 Main Street", null, null), new ProspectDetails("14 Main Street", "Mary Walsh", _pharmacy));

        Assert.Equal([CaptureChange.ProspectConverted], (await _prospects.UpdateOfflineAsync(Colm, update)).Saved!.Changes);

        _db.ChangeTracker.Clear();
        Location saved = await _db.Locations.Include(l => l.MainContact).SingleAsync(l => l.Id == location);
        Assert.Equal(("12 Main Street", "Mary Walsh", _pharmacy), (saved.Address, saved.MainContact!.Name, saved.TypeId));
        Assert.Equal(
            new ProspectDetails("12 Main Street", "Mary Walsh", _pharmacy), (await _prospects.FindAsync(Colm, id))!.Details);
        Assert.Empty(await _prospects.ReadOpenAsync(Colm));
        SettledProspect customer = Assert.Single((await _prospects.ReadSettledAsync(Colm)).Latest);
        Assert.Equal((update.ProspectSubmissionId, true, null), (customer.Prospect.SubmissionId, customer.Prospect.HasLocation, customer.Outcome));
        Assert.Equal(new DateOnly(2026, 10, 10), customer.SettledOn);
        Assert.Equal(new ProspectDetails("12 Main Street", "Mary Walsh", _pharmacy), customer.Prospect.Details);
    }

    [Fact]
    public async Task Should_ChangeNothing_When_HeadOfficeClosedTheProspectBeforeATabletSendsItsDetails()
    {
        int id = await SaveAsync();
        Guid snapshot = await TakeSnapshotAsync();
        int customer = (await _customers.AddAsync("Harbour Vets"))!.Id;
        int location = (await _customers.AddLocationAsync(customer, "Harbour Vets", _arklow)).Location!.Id;
        Prospect prospect = await _db.Prospects.SingleAsync(row => row.Id == id);
        prospect.CloseAsLocation(DuplicateOutcome.KeptWithRep, location, null, _clock.GetUtcNow());
        await _db.SaveChangesAsync();
        ProspectUpdate update = await UpdateAsync(
            id, snapshot, new ProspectDetails(null, null, null), new ProspectDetails("12 Main Street", null, null));

        UpdateProspectResult result = await _prospects.UpdateOfflineAsync(
            Colm, update with { Susceptibility = Susceptibility.Low });

        Assert.Equal(id, result.Saved!.Id);
        Assert.Equal([CaptureChange.ProspectClosed], result.Saved.Changes);
        ProspectRecord record = (await _prospects.FindAsync(Colm, id))!;
        Assert.Equal((null, 1), (record.Details.Address, record.Ratings.Count));
        Assert.Empty(await _prospects.ReadOpenAsync(Colm));
    }

    [Fact]
    public async Task Should_MakeTheLocationOnce_When_ATabletSendsWhatWasRecordedAtAProspect()
    {
        int id = await SaveAsync();
        Guid sent = await SubmissionOfAsync(id);

        ProspectPlace place = (await _locations.FindPlaceAsync(Member(Colm), sent))!;

        Assert.Equal((false, (int?)place.LocationId), (place.IsClosed, place.OwnLocationId));
        Assert.Equal(place, await _locations.FindPlaceAsync(Member(Colm), sent));
        Assert.Equal(place.LocationId, await OpenAsync(id));
        Assert.Equal(Colm, await OwnerAsync(place.LocationId));
        Assert.Null(await _locations.FindPlaceAsync(Member(Aoife), sent));
        Assert.Null(await _locations.FindPlaceAsync(Member(Colm), Guid.NewGuid()));

        // What the rep recorded is saved there too when a manager has given it to somebody else since.
        await _coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, place.LocationId), Member(Aoife), "manager", [new ExpectedMove(Colm, 1)]);
        Assert.Equal(place, await _locations.FindPlaceAsync(Member(Colm), sent));
        Assert.Equal(Aoife, await OwnerAsync(place.LocationId));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_SaveACallAtTheLocation_When_HeadOfficeDecidedBeforeATabletSendsIt(bool isSentAgain)
    {
        int customer = (await _customers.AddAsync("Harbour Vet"))!.Id;
        int known = (await _customers.AddLocationAsync(customer, "Harbour Vet", _arklow)).Location!.Id;
        int id = await SaveAsync();
        Guid sent = await SubmissionOfAsync(id);
        CallSubmission call = NewCall(sent, await TakeSnapshotAsync());
        SaveCallResult first = isSentAgain ? await SaveCallAsync(sent, call) : default;
        LocationMatch match = Assert.Single((await _duplicates.FindAsync(id))!.Locations);
        Assert.Equal(DecideDuplicateStatus.Decided, await _duplicates.DecideAsync(id, Office, new DuplicateDecision(
            DuplicateOutcome.KeptWithRep, [match.MatchId], match.MatchId, Aoife)));

        SaveCallResult result = await SaveCallAsync(sent, call);

        Assert.Equal(SaveCallStatus.Saved, result.Status);
        if (isSentAgain)
            Assert.Equal(first, result);
        Call saved = await _db.Calls.AsNoTracking().SingleAsync();
        Assert.Equal((known, Colm, call.Captured!.At), (saved.LocationId, saved.RepId, saved.CapturedAtUtc));
        ProspectPlace place = (await _locations.FindPlaceAsync(Member(Colm), sent))!;
        Assert.Equal((new ProspectPlace(known, true), (int?)null), (place, place.OwnLocationId));
        Assert.Equal(
            [CaptureChange.ProspectClosed], place.AddTo(await Calls().ReadChangesAsync(result.CallId!.Value, Colm)));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Should_SaveACallWithTheProspectThatGoesOn_When_TheyWereMergedBeforeATabletSendsIt(
        bool keptHasLocation, bool isSentAgain)
    {
        int kept = await SaveAsync(Aoife, "Harbour Vets");
        int gone = await SaveAsync();
        await new RepStore(_db).SaveAsync(Member(Aoife));
        int? own = keptHasLocation ? await OpenAsync(kept, Aoife) : null;
        Guid sent = await SubmissionOfAsync(gone);
        CallSubmission call = NewCall(sent, await TakeSnapshotAsync());
        SaveCallResult first = isSentAgain ? await SaveCallAsync(sent, call) : default;
        ProspectMatch match = Assert.Single((await _duplicates.FindAsync(gone))!.Prospects);
        Assert.Equal(DecideDuplicateStatus.Decided, await _duplicates.DecideAsync(gone, Office, new DuplicateDecision(
            DuplicateOutcome.Merged, [match.MatchId], match.MatchId, null, kept)));

        SaveCallResult result = await SaveCallAsync(sent, call);

        Assert.Equal(SaveCallStatus.Saved, result.Status);
        if (isSentAgain)
            Assert.Equal(first, result);
        int location = await _db.Calls.Select(saved => saved.LocationId).SingleAsync();
        Assert.Equal(location, own ?? location);
        Assert.Equal(location, (await _prospects.FindAsync(Aoife, kept))!.LocationId);
        Assert.Equal(Aoife, await OwnerAsync(location));
        Assert.False(await _db.IsClosedForGoodAsync(location, default));
    }

    private static CallSubmission NewCall(Guid prospect, Guid snapshot) =>
        new(Guid.NewGuid(), CallChannel.Phone, "Asked about suncare", [], [])
        {
            Captured = new OfflineCapture(snapshot, new DateTimeOffset(2026, 10, 9, 9, 0, 0, TimeSpan.Zero)),
            ProspectId = prospect
        };

    /// <summary>Saves a call as the endpoint does.</summary>
    private async Task<SaveCallResult> SaveCallAsync(Guid prospect, CallSubmission call) => await Calls().SaveAsync(
        (await _locations.FindPlaceAsync(Member(Colm), prospect))!.LocationId, Colm, call);

    private CallStore Calls() => new(_db, _coverage, new RepProductStore(_db, _clock), _clock);

    private Task<Guid> SubmissionOfAsync(int prospect) =>
        _db.Prospects.Where(row => row.Id == prospect).Select(row => row.SubmissionId).SingleAsync();

    private async Task<Guid> TakeSnapshotAsync()
    {
        await new RepStore(_db).SaveAsync(Member(Colm));
        var snapshot = new RepSnapshot { Id = Guid.NewGuid(), RepId = Colm, TakenAtUtc = _clock.GetUtcNow(), LocationIds = [] };
        _db.RepSnapshots.Add(snapshot);
        await _db.SaveChangesAsync();
        return snapshot.Id;
    }

    private async Task<ProspectUpdate> UpdateAsync(int prospect, Guid snapshot, ProspectDetails seen, ProspectDetails chosen) => new(
        await SubmissionOfAsync(prospect), seen, chosen, null, null, new OfflineCapture(snapshot, _clock.GetUtcNow()));

    private static StaffMember Member(string repId) => new(repId, repId == Colm ? "Colm" : "Aoife", null);

    private async Task<int> SaveAsync(string repId = Colm, string name = "Harbour Vet", PositionReading? position = null) =>
        (await _prospects.CreateAsync(repId, new ProspectEntry(
            Guid.NewGuid(), null, name, _arklow, Susceptibility.High, null, null) { Position = position })).Prospect!.Id;

    private async Task<int> OpenAsync(int prospect, string repId = Colm) =>
        (await _locations.OpenAsync(Member(repId), prospect)).LocationId!.Value;

    private async Task<int> ConvertAsync(int prospect)
    {
        int location = await OpenAsync(prospect);
        await OrderAsync(location, LocationOrderState.Pending);
        await AcceptDueAsync();
        return location;
    }

    private Task<string?> OwnerAsync(int location) =>
        _db.OwnersNow().Where(owner => owner.Location.Id == location).Select(owner => owner.RepId).SingleAsync();

    private async Task<int> CallAsync(int location)
    {
        var call = new Call
        {
            SubmissionId = Guid.NewGuid(), LocationId = location, RepId = Colm, Channel = CallChannel.InPerson,
            CapturedAtUtc = _clock.GetUtcNow()
        };
        _db.Calls.Add(call);
        await _db.SaveChangesAsync();
        return call.Id;
    }

    /// <summary>Adds an order without lines, which nothing takes off at the cut-off, or with a product that is retired.</summary>
    private async Task<int> OrderAsync(int location, LocationOrderState state, bool isSupplied = true)
    {
        DateTimeOffset now = _clock.GetUtcNow();
        var order = new LocationOrder
        {
            LocationId = location, RepId = Colm, State = state, CapturedAtUtc = now,
            SubmittedAtUtc = state == LocationOrderState.Draft ? null : now
        };
        if (!isSupplied)
        {
            Guid product = (await new CatalogStore(_db, _clock).TryAddAsync("GONE", "Gone", 1m)).Item!.Id;
            await _db.CatalogItems.Where(item => item.Id == product)
                .ExecuteUpdateAsync(item => item.SetProperty(i => i.MarkedAs, ProductAvailability.Unavailable));
            order.Lines.Add(new LocationOrderLine { ProductId = product, Quantity = 1, UnitPrice = 1m });
        }

        _db.LocationOrders.Add(order);
        await _db.SaveChangesAsync();
        return order.Id;
    }

    /// <summary>Lets the next cut-off pass.</summary>
    private async Task AcceptDueAsync()
    {
        _clock.SetUtcNow(new DateTimeOffset(2026, 10, 10, 0, 0, 0, TimeSpan.Zero) > _clock.GetUtcNow()
            ? new DateTimeOffset(2026, 10, 10, 0, 0, 0, TimeSpan.Zero)
            : _clock.GetUtcNow().AddDays(1));
        await new OrderAcceptanceStore(_db, TestCutOff.At(17, _clock), _clock).AcceptDueAsync();
        _db.ChangeTracker.Clear();
    }

    private HeadOfficeOrderStore Orders() => new(_db, TestCutOff.At(17, _clock), new BusinessCalendar(_clock));

    private async Task<HeadOfficeOrderDetails> ReadOrderAsync(int order) => (await Orders().FindAsync(order))!;
}
