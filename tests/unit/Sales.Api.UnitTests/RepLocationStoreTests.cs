using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class RepLocationStoreTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";
    private const string Aoife = "rep-aoife";
    private static readonly DateTimeOffset Morning = new(2026, 7, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(Morning);
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private RepLocationStore _store = null!;
    private CoverageStore _coverage = null!;
    private PlaceKey _leinster;
    private PlaceKey _wicklow;
    private PlaceKey _rathdrum;
    private PlaceKey _arklow;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        var geography = new GeographyStore(_db);
        _coverage = new CoverageStore(_db, geography, new RepStore(_db), _clock);
        _store = new RepLocationStore(
            _db,
            _coverage,
            new LocationPositionStore(_db, _coverage, _clock),
            new TemporaryClosureStore(_db, _coverage, _clock),
            new RepProductStore(_db, _clock),
            new ChainStore(_db, _coverage, new RepProductStore(_db, _clock), new BusinessCalendar(_clock)),
            new BusinessCalendar(_clock));
        _leinster = new PlaceKey(CoverageLevel.Region, (await geography.AddAsync("Leinster", null, null)).Place!.Id);
        _wicklow = new PlaceKey(
            CoverageLevel.County, (await geography.AddAsync("Wicklow", _leinster.Id, null)).Place!.Id);
        _rathdrum = await AddTownAsync("Rathdrum");
        _arklow = await AddTownAsync("Arklow");
        await new RepStore(_db).SaveAsync(new StaffMember(Colm, "Colm", null));
        await new RepStore(_db).SaveAsync(new StaffMember(Aoife, "Aoife", null));

        async Task<PlaceKey> AddTownAsync(string name) =>
            new(CoverageLevel.Town, (await geography.AddAsync(name, _leinster.Id, _wicklow.Id)).Place!.Id);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_FindOnlyWhatTheRepOwns_When_AssignmentsOverlap()
    {
        int customer = await AddCustomerAsync("Murphy Group");
        await AddLocationAsync(customer, "Arklow shop", _arklow);
        await AddLocationAsync(customer, "Rathdrum shop", _rathdrum);
        PlaceKey own = await AddLocationAsync(customer, "Own shop", _rathdrum);
        Assert.Empty(await SearchAsync(Colm, null));

        await AssignAsync(_leinster, Colm);
        Assert.Equal(["Arklow shop", "Own shop", "Rathdrum shop"], await SearchAsync(Colm, null));
        await AssignAsync(_wicklow, Aoife);
        Assert.Empty(await SearchAsync(Colm, null));
        await AssignAsync(_rathdrum, Colm);
        await AssignAsync(own, Aoife);

        Assert.Equal(["Rathdrum shop"], await SearchAsync(Colm, null));
        Assert.Equal(["Arklow shop", "Own shop"], await SearchAsync(Aoife, null));
    }

    [Fact]
    public async Task Should_ReturnEachLocationOnce_When_TheSameRepHoldsOverlappingLevels()
    {
        int customer = await AddCustomerAsync("Murphy Group");
        await AddLocationAsync(customer, "Arklow shop", _arklow);
        await AddLocationAsync(customer, "Rathdrum shop", _rathdrum);
        PlaceKey own = await AddLocationAsync(customer, "Own shop", _rathdrum);
        PlaceKey overridden = await AddLocationAsync(customer, "Overridden shop", _rathdrum);

        await AssignAsync(_leinster, Colm);
        await AssignAsync(_wicklow, Colm);
        await AssignAsync(_rathdrum, Colm);
        await AssignAsync(own, Colm);
        await AssignAsync(overridden, Aoife);

        Assert.Equal(["Arklow shop", "Own shop", "Rathdrum shop"], await SearchAsync(Colm, null));
        Assert.Equal(["Overridden shop"], await SearchAsync(Aoife, null));
    }

    [Theory]
    [InlineData("murphy")]
    [InlineData("  MURPHY'S  ")]
    [InlineData("murphy’s")]
    [InlineData("rathdrum pharm")]
    [InlineData("health murphy")]
    public async Task Should_FindTheLocation_When_EveryWordIsInItsNameTownOrCustomer(string search)
    {
        await AddLocationAsync(await AddCustomerAsync("Health Group"), "Murphy's Pharmacy", _rathdrum);
        await AddLocationAsync(await AddCustomerAsync("Byrne"), "Byrne Pharmacy", _arklow);
        await AssignAsync(_wicklow, Colm);

        Assert.Equal(["Murphy's Pharmacy"], await SearchAsync(Colm, search));
    }

    [Theory]
    [InlineData("murphy arklow")]
    [InlineData("%")]
    [InlineData("_")]
    public async Task Should_FindNothing_When_AWordIsMissing(string search)
    {
        int customer = await AddCustomerAsync("Health Group");
        await AddLocationAsync(customer, "Murphy's Pharmacy", _rathdrum);
        await AssignAsync(_wicklow, Colm);

        Assert.Empty(await SearchAsync(Colm, search));
    }

    [Fact]
    public async Task Should_ListEachLocationOnce_When_ThereAreSeveralPages()
    {
        const int count = CursorPagination.DefaultPageLimit + 1;
        for (int i = 0; i < count; i++)
        {
            // The same name everywhere, so that the town and the id decide the order.
            int customer = await AddCustomerAsync($"Customer {i}");
            await AddLocationAsync(customer, "Pharmacy", i % 2 == 0 ? _rathdrum : _arklow);
        }

        await AssignAsync(_wicklow, Colm);

        RepLocationMatches first = (await _store.SearchAsync(Colm, "pharmacy", null))!;
        RepLocationMatches second = (await _store.SearchAsync(Colm, "pharmacy", first.Next))!;

        Assert.Null(second.Next);
        RepLocationMatch[] all = [.. first.Items, .. second.Items];
        Assert.Equal(count, all.DistinctBy(match => match.Id).Count());
        Assert.Equal(all.OrderBy(match => match.Town).ThenBy(match => match.Id), all);
        Assert.Null(await _store.SearchAsync(Colm, null, int.MaxValue));
    }

    [Fact]
    public async Task Should_ReturnNull_When_ContinuingAfterALocationTheRepDoesNotOwn()
    {
        int customer = await AddCustomerAsync("Murphy Group");
        PlaceKey owned = await AddLocationAsync(customer, "Arklow shop", _arklow);
        PlaceKey foreign = await AddLocationAsync(customer, "Byrne shop", _rathdrum);
        PlaceKey unassigned = await AddLocationAsync(customer, "Unassigned shop", _rathdrum);
        await AssignAsync(owned, Colm);
        await AssignAsync(foreign, Aoife);

        Assert.NotNull(await _store.SearchAsync(Colm, null, owned.Id));
        Assert.Null(await _store.SearchAsync(Colm, null, foreign.Id));
        Assert.Null(await _store.SearchAsync(Colm, null, unassigned.Id));

        await AssignAsync(owned, Aoife);
        Assert.Null(await _store.SearchAsync(Colm, null, owned.Id));
    }

    [Fact]
    public async Task Should_ShowWhoItIsAndWhatHappened_When_TheRepOwnsTheLocation()
    {
        int customer = await AddCustomerAsync("Murphy Group");
        PlaceKey shop = await AddLocationAsync(customer, "Murphy's Rathdrum", _rathdrum);
        await AssignAsync(_wicklow, Colm);
        Assert.Null((await _store.FindAsync(shop.Id, Colm))!.MainContact);
        var contacts = new ContactStore(_db);
        int mary = (await contacts.AddAsync(customer, shop.Id, "Mary Walsh")).Contact!.Id;
        Call visit = await AddCallAsync(shop, Aoife, Morning);
        LocationOrder accepted = await AddOrderAsync(shop, Aoife, Morning, LocationOrderState.Accepted, visit.Id);
        await AddOrderAsync(shop, Aoife, Morning, LocationOrderState.Draft, visit.Id);
        await AddOrderAsync(shop, Aoife, Morning.AddHours(1), LocationOrderState.Draft);
        LocationOrder own = await AddOrderAsync(shop, Colm, Morning.AddHours(2), LocationOrderState.Draft);

        RepLocation hub = (await _store.FindAsync(shop.Id, Colm))!;

        Assert.True(hub.IsAssigned);
        Assert.Equal(
            ("Murphy's Rathdrum", "Murphy Group", new RepMainContact("Mary Walsh", true)),
            (hub.Location.Name, hub.Customer, hub.MainContact));
        Assert.Equal(("Rathdrum", "Wicklow", "Leinster"),
            (hub.Location.Town.Name, hub.Location.Town.County, hub.Location.Town.Region));

        // Latest first, in Irish summer time, without the drafts that Aoife is still writing.
        Assert.Equal(
            [("12:00", null, null), ("10:00", "Aoife", CallChannel.InPerson)],
            hub.Recent.Select(activity => ($"{activity.At:HH:mm}", activity.RepName, activity.Channel)));
        Assert.Equal([new RecordedOrder(own.Id, LocationOrderState.Draft)], hub.Recent[0].Orders);
        Assert.Equal([new RecordedOrder(accepted.Id, LocationOrderState.Accepted)], hub.Recent[1].Orders);

        await contacts.SetActiveAsync(customer, shop.Id, mary, false);
        Assert.Equal(new RepMainContact("Mary Walsh", false), (await _store.FindAsync(shop.Id, Colm))!.MainContact);
    }

    [Fact]
    public async Task Should_ShowOnlyTheLatest_When_MuchWasRecorded()
    {
        PlaceKey shop = await AddLocationAsync(await AddCustomerAsync("Murphy Group"), "Shop", _rathdrum);
        await AssignAsync(shop, Colm);
        for (int i = 0; i < RepLocationStore.RecentLimit; i++)
        {
            await AddCallAsync(shop, Colm, Morning.AddDays(2 * i));
            await AddOrderAsync(shop, Colm, Morning.AddDays((2 * i) + 1), LocationOrderState.Accepted);
        }

        RepLocation hub = (await _store.FindAsync(shop.Id, Colm))!;

        Assert.Equal(
            Enumerable.Range(0, RepLocationStore.RecentLimit).Select(i => Morning.AddDays(19 - i)),
            hub.Recent.Select(activity => activity.At));
    }

    [Fact]
    public async Task Should_KeepOnlyTheRepsOwnRecord_When_TheLocationIsReassigned()
    {
        PlaceKey shop = await AddLocationAsync(await AddCustomerAsync("Murphy Group"), "Shop", _rathdrum);
        await AssignAsync(_wicklow, Colm);
        LocationOrder own = await AddOrderAsync(shop, Colm, Morning, LocationOrderState.Pending);
        await AddCallAsync(shop, Aoife, Morning.AddHours(1));

        await AssignAsync(_rathdrum, Aoife);

        RepLocation hub = (await _store.FindAsync(shop.Id, Colm))!;
        Assert.False(hub.IsAssigned);
        Assert.Equal(own.Id, Assert.Single(Assert.Single(hub.Recent).Orders).Id);
        Assert.Empty(await SearchAsync(Colm, null));
    }

    [Fact]
    public async Task Should_NotOpenTheLocation_When_TheRepNeverHadIt()
    {
        PlaceKey shop = await AddLocationAsync(await AddCustomerAsync("Murphy Group"), "Shop", _rathdrum);
        await AssignAsync(_rathdrum, Aoife);

        // The town was Aoife's before Colm got the county, so the shop was never his.
        await AssignAsync(_wicklow, Colm);

        Assert.Null(await _store.FindAsync(shop.Id, Colm));
        Assert.Null(await _store.FindAsync(int.MaxValue, Colm));

        await AddCallAsync(shop, Colm, Morning);
        Assert.False((await _store.FindAsync(shop.Id, Colm))!.IsAssigned);
    }

    [Fact]
    public async Task Should_RememberTheFormerOwner_When_TheirAssignmentWasReplaced()
    {
        PlaceKey shop = await AddLocationAsync(await AddCustomerAsync("Murphy Group"), "Shop", _rathdrum);
        await AssignAsync(shop, Colm);
        await AssignAsync(shop, Aoife);

        Assert.Equal(RepOwnership.Former, await _coverage.ReadOwnershipAsync(shop.Id, Colm));
        Assert.Equal(RepOwnership.Current, await _coverage.ReadOwnershipAsync(shop.Id, Aoife));
        Assert.Equal(RepOwnership.Never, await _coverage.ReadOwnershipAsync(shop.Id, "someone else"));
    }

    [Fact]
    public async Task Should_ShowEachContactsAccount_When_TheRepOpensTheLocation()
    {
        int customer = await AddCustomerAsync("Murphy Group");
        PlaceKey shop = await AddLocationAsync(customer, "Shop", _rathdrum);
        await AssignAsync(shop, Colm);
        DateTimeOffset now = _clock.GetUtcNow();
        // Half past eleven in the evening in UTC is the next day in Ireland in July.
        DateTimeOffset lateOn3July = new(2026, 7, 3, 23, 30, 0, TimeSpan.Zero);
        await AddContactAsync(customer, shop, "A none");
        await AddContactAsync(customer, shop, "B pending", AccessState.Pending);
        await AddContactAsync(customer, shop, "C approved, not sent", AccessState.Invited, a => a.EmailSent = false);
        await AddContactAsync(customer, shop, "D set up by a manager, not sent", AccessState.Invited, a =>
        {
            a.EmailSent = false;
            a.RequestedBy = "manager";
        });
        await AddContactAsync(customer, shop, "E declined", AccessState.Declined, a => a.DecisionReason = "Wrong address");
        await AddContactAsync(customer, shop, "F invited", AccessState.Invited, a => a.ExpiresAtUtc = lateOn3July);
        await AddContactAsync(customer, shop, "G expired", AccessState.Invited, a => a.ExpiresAtUtc = now);
        await AddContactAsync(customer, shop, "H renewal", AccessState.Invited, a =>
        {
            a.ExpiresAtUtc = now;
            a.RenewalRequested = true;
        });
        await AddContactAsync(customer, shop, "I active", AccessState.Active);
        int left = await AddContactAsync(customer, shop, "J inactive", AccessState.Active);
        int gone = await AddContactAsync(customer, shop, "K inactive without account");
        await new ContactStore(_db).SetActiveAsync(customer, shop.Id, left, isActive: false);
        await new ContactStore(_db).SetActiveAsync(customer, shop.Id, gone, isActive: false);

        IReadOnlyList<ContactAccount> contacts = (await _store.FindAsync(shop.Id, Colm))!.Contacts;

        Assert.Equal(
            [
                ("A none", ContactAccountStatus.None, null, null, true, false),
                ("B pending", ContactAccountStatus.AwaitingApproval, null, null, false, false),
                ("C approved, not sent", ContactAccountStatus.AwaitingApproval, null, null, false, false),
                ("D set up by a manager, not sent", ContactAccountStatus.NotSent, null, null, false, false),
                ("E declined", ContactAccountStatus.Declined, "Wrong address", null, true, false),
                ("F invited", ContactAccountStatus.Invited, null, new DateOnly(2026, 7, 4), false, false),
                ("G expired", ContactAccountStatus.Expired, null, new DateOnly(2026, 7, 2), false, false),
                ("H renewal", ContactAccountStatus.RenewalRequested, null, null, false, true),
                ("I active", ContactAccountStatus.Active, null, null, false, false),
                ("J inactive", ContactAccountStatus.Suspended, null, null, false, false)
            ],
            contacts.Select(c => (c.Name, c.Status, c.DeclineReason, c.ExpiresOn, c.CanSetUp, c.CanRenew)));
    }

    [Fact]
    public async Task Should_OfferNoAccount_When_TheLocationIsClosedForGood()
    {
        int customer = await AddCustomerAsync("Murphy Group");
        PlaceKey shop = await AddLocationAsync(customer, "Shop", _rathdrum);
        await AssignAsync(shop, Colm);
        await AddContactAsync(customer, shop, "Mary");
        await AddContactAsync(customer, shop, "Nora", AccessState.Declined, a => a.DecisionReason = "No");
        await AddContactAsync(customer, shop, "Orla", AccessState.Invited, a => a.RenewalRequested = true);
        _db.PermanentClosures.Add(new PermanentClosure
        {
            LocationId = shop.Id, ClosedAtUtc = _clock.GetUtcNow(), ClosedById = "head-office"
        });
        await _db.SaveChangesAsync();

        IReadOnlyList<ContactAccount> contacts = (await _store.FindAsync(shop.Id, Colm))!.Contacts;

        Assert.Equal(3, contacts.Count);
        Assert.All(contacts, contact => Assert.False(contact.CanSetUp || contact.CanRenew));
    }

    [Fact]
    public async Task Should_ShowNoContacts_When_TheLocationIsNoLongerTheReps()
    {
        int customer = await AddCustomerAsync("Murphy Group");
        PlaceKey shop = await AddLocationAsync(customer, "Shop", _rathdrum);
        await AddContactAsync(customer, shop, "Mary", AccessState.Invited, a => a.RenewalRequested = true);
        await AssignAsync(shop, Colm);
        await AssignAsync(shop, Aoife);

        Assert.Empty((await _store.FindAsync(shop.Id, Colm))!.Contacts);
        Assert.True(Assert.Single((await _store.FindAsync(shop.Id, Aoife))!.Contacts).CanRenew);
    }

    private async Task<string[]> SearchAsync(string repId, string? search) =>
        [.. (await _store.SearchAsync(repId, search, null))!.Items.Select(match => match.Name)];

    private async Task<int> AddCustomerAsync(string name) => (await new CustomerStore(_db).AddAsync(name))!.Id;

    private async Task<PlaceKey> AddLocationAsync(int customer, string name, PlaceKey town) => new(
        CoverageLevel.Location,
        (await new CustomerStore(_db).AddLocationAsync(customer, name, town.Id)).Location!.Id);

    // Each assignment is a day after the one before.
    private async Task AssignAsync(PlaceKey place, string repId)
    {
        _clock.Advance(TimeSpan.FromDays(1));
        AssignmentImpact impact = (await _coverage.PreviewAsync(place, repId))!;
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            place,
            new StaffMember(repId, repId == Colm ? "Colm" : "Aoife", null),
            "manager",
            [.. impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count))]));
    }

    private async Task<int> AddContactAsync(
        int customer, PlaceKey location, string name, AccessState? state = null, Action<CustomerAccess>? change = null)
    {
        int id = (await new ContactStore(_db).AddAsync(customer, location.Id, name)).Contact!.Id;
        if (state is { } given)
        {
            var account = new CustomerAccess
            {
                ContactId = id, LocationId = location.Id, Email = "buyer@example.org", RequestedBy = Colm, State = given,
                EmailSent = true
            };
            change?.Invoke(account);
            _db.CustomerAccesses.Add(account);
            await _db.SaveChangesAsync();
        }

        return id;
    }

    private async Task<Call> AddCallAsync(PlaceKey location, string repId, DateTimeOffset at)
    {
        var call = new Call
        {
            SubmissionId = Guid.NewGuid(),
            LocationId = location.Id, RepId = repId, Channel = CallChannel.InPerson, CapturedAtUtc = at
        };
        _db.Calls.Add(call);
        await _db.SaveChangesAsync();
        return call;
    }

    private async Task<LocationOrder> AddOrderAsync(
        PlaceKey location, string repId, DateTimeOffset at, LocationOrderState state, int? callId = null)
    {
        var order = new LocationOrder
        {
            LocationId = location.Id, RepId = repId, CallId = callId, State = state, CapturedAtUtc = at
        };
        _db.LocationOrders.Add(order);
        await _db.SaveChangesAsync();
        return order;
    }
}
