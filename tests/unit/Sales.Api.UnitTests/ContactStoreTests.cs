using Sales.Api.Data;
using Sales.Api.Features.Directory;

namespace Sales.Api.UnitTests;

public sealed class ContactStoreTests : IAsyncLifetime
{
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private ContactStore _store = null!;
    private int _townId;
    private int _murphyId;
    private int _rathdrumId;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _store = new ContactStore(_db);
        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        _townId = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        _murphyId = await AddCustomerAsync("Murphy Group");
        _rathdrumId = await AddLocationAsync(_murphyId, "Murphy's Rathdrum");
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_MakeOnlyTheFirstContactMain_When_AddingContacts()
    {
        Assert.Null((await FindAsync(_rathdrumId)).MainContactId);

        ContactSummary mary = await AddContactAsync(_rathdrumId, "Mary Walsh");
        ContactSummary john = await AddContactAsync(_rathdrumId, "John Byrne");

        LocationDetails location = await FindAsync(_rathdrumId);
        Assert.Equal(new CustomerSummary(_murphyId, "Murphy Group"), location.Customer);
        Assert.Equal(new TownSummary(_townId, "Rathdrum", "Wicklow", "Leinster"), location.Location.Town);
        AssertContacts([john, mary], location.Contacts);
        Assert.Equal(mary.Id, location.MainContactId);
        Assert.Empty(location.OtherContacts);
    }

    [Fact]
    public async Task Should_ShowContactAtEveryLocation_When_LinkedToThree()
    {
        int arklowId = await AddLocationAsync(_murphyId, "Murphy's Arklow");
        int wicklowId = await AddLocationAsync(_murphyId, "Murphy's Wicklow");
        ContactSummary mary = await AddContactAsync(_rathdrumId, "Mary Walsh");
        ContactSummary john = await AddContactAsync(arklowId, "John Byrne");
        Assert.Equal([mary], (await FindAsync(arklowId)).OtherContacts);

        Assert.Equal(Linked(mary), await _store.LinkAsync(_murphyId, arklowId, mary.Id));
        Assert.Equal(Linked(mary), await _store.LinkAsync(_murphyId, wicklowId, mary.Id));

        foreach (int locationId in new[] { _rathdrumId, arklowId, wicklowId })
            Assert.Contains(mary.Id, (await FindAsync(locationId)).Contacts.Select(contact => contact.Id));
        Assert.Equal(john.Id, (await FindAsync(arklowId)).MainContactId);
        Assert.Equal(mary.Id, (await FindAsync(wicklowId)).MainContactId);
        Assert.Equal([john], (await FindAsync(wicklowId)).OtherContacts);
    }

    [Fact]
    public async Task Should_ChangeNothing_When_LinkingTheSameContactAgain()
    {
        ContactSummary mary = await AddContactAsync(_rathdrumId, "Mary Walsh");
        await using OrderingDbContext db = _database.CreateContext();

        Assert.Equal(Linked(mary), await new ContactStore(db).LinkAsync(_murphyId, _rathdrumId, mary.Id));

        Assert.False(db.ChangeTracker.HasChanges());
        AssertContacts([mary], (await FindAsync(_rathdrumId)).Contacts);
    }

    [Fact]
    public async Task Should_RefuseContactNameOnlyWithinOneCustomer_When_CaseDiffers()
    {
        int arklowId = await AddLocationAsync(_murphyId, "Murphy's Arklow");
        int byrneId = await AddCustomerAsync("Byrne Group");
        int byrneShopId = await AddLocationAsync(byrneId, "Byrne's");
        await AddContactAsync(_rathdrumId, "Mary Walsh");

        AddContactResult duplicate = await _store.AddAsync(_murphyId, arklowId, "MARY WALSH");
        AddContactResult otherCustomer = await _store.AddAsync(byrneId, byrneShopId, "Mary Walsh");

        Assert.Equal(new AddContactResult(AddContactStatus.DuplicateName), duplicate);
        Assert.Equal(AddContactStatus.Added, otherCustomer.Status);
        LocationDetails arklow = await FindAsync(arklowId);
        Assert.Empty(arklow.Contacts);
        Assert.Null(arklow.MainContactId);
    }

    [Fact]
    public async Task Should_KeepNoPendingChange_When_AnotherRequestAddsTheNameFirst()
    {
        await using OrderingDbContext db = _database.CreateContext(new BeforeSaveInterceptor(async () =>
        {
            await using OrderingDbContext other = _database.CreateContext();
            await new ContactStore(other).AddAsync(_murphyId, _rathdrumId, "Mary Walsh");
        }));

        AddContactResult result = await new ContactStore(db).AddAsync(_murphyId, _rathdrumId, "Mary Walsh");

        Assert.Equal(AddContactStatus.DuplicateName, result.Status);
        Assert.False(db.ChangeTracker.HasChanges());
        LocationDetails location = await FindAsync(_rathdrumId);
        Assert.Equal(Assert.Single(location.Contacts).Id, location.MainContactId);
    }

    [Fact]
    public async Task Should_ReplaceMainContactAndKeepBothLinked_When_TheReplacedPersonIsStillMain()
    {
        ContactSummary mary = await AddContactAsync(_rathdrumId, "Mary Walsh");
        ContactSummary john = await AddContactAsync(_rathdrumId, "John Byrne");
        int arklowId = await AddLocationAsync(_murphyId, "Murphy's Arklow");
        await _store.LinkAsync(_murphyId, arklowId, mary.Id);

        ReplaceMainContactResult replaced = await ReplaceMainAsync(_rathdrumId, john.Id, mary.Id);
        ReplaceMainContactResult again = await ReplaceMainAsync(_rathdrumId, john.Id, mary.Id);

        Assert.Equal(new ReplaceMainContactResult(ReplaceMainContactStatus.Replaced, john), replaced);
        Assert.Equal(replaced, again);
        LocationDetails rathdrum = await FindAsync(_rathdrumId);
        Assert.Equal(john.Id, rathdrum.MainContactId);
        AssertContacts([john, mary], rathdrum.Contacts);
        Assert.Equal(mary.Id, (await FindAsync(arklowId)).MainContactId);
    }

    [Fact]
    public async Task Should_KeepMainContact_When_AnotherRequestReplacedThePersonFirst()
    {
        ContactSummary mary = await AddContactAsync(_rathdrumId, "Mary Walsh");
        ContactSummary john = await AddContactAsync(_rathdrumId, "John Byrne");
        ContactSummary aoife = await AddContactAsync(_rathdrumId, "Aoife Nolan");
        await ReplaceMainAsync(_rathdrumId, aoife.Id, mary.Id);

        ReplaceMainContactResult late = await ReplaceMainAsync(_rathdrumId, john.Id, mary.Id);

        Assert.Equal(new ReplaceMainContactResult(ReplaceMainContactStatus.MainContactChanged), late);
        Assert.Equal(aoife.Id, (await FindAsync(_rathdrumId)).MainContactId);
    }

    [Fact]
    public async Task Should_ChangeNothing_When_LocationOrContactBelongsToAnotherCustomer()
    {
        ContactSummary mary = await AddContactAsync(_rathdrumId, "Mary Walsh");
        int arklowId = await AddLocationAsync(_murphyId, "Murphy's Arklow");
        ContactSummary unlinked = await AddContactAsync(arklowId, "John Byrne");
        int byrneId = await AddCustomerAsync("Byrne Group");
        int byrneShopId = await AddLocationAsync(byrneId, "Byrne's");
        ContactSummary stranger = (await _store.AddAsync(byrneId, byrneShopId, "Brian Byrne")).Contact!;

        Assert.Null(await _store.FindLocationAsync(byrneId, _rathdrumId));
        Assert.Equal(
            AddContactStatus.LocationNotFound, (await _store.AddAsync(byrneId, _rathdrumId, "Someone")).Status);
        foreach (int customerId in new[] { _murphyId, byrneId })
        {
            Assert.Equal(
                LinkContactStatus.NotFound,
                (await _store.LinkAsync(customerId, _rathdrumId, stranger.Id)).Status);
            Assert.Equal(
                SetContactActiveStatus.NotFound,
                (await _store.SetActiveAsync(customerId, _rathdrumId, stranger.Id, false)).Status);
        }

        Assert.Equal(
            SetContactActiveStatus.NotFound,
            (await _store.SetActiveAsync(_murphyId, _rathdrumId, unlinked.Id, false)).Status);
        foreach (int contactId in new[] { stranger.Id, unlinked.Id })
            Assert.Equal(
                ReplaceMainContactStatus.NotFound, (await ReplaceMainAsync(_rathdrumId, contactId, mary.Id)).Status);
        Assert.Equal(
            ReplaceMainContactStatus.NotFound,
            (await _store.ReplaceMainAsync(byrneId, _rathdrumId, mary.Id, mary.Id)).Status);

        LocationDetails rathdrum = await FindAsync(_rathdrumId);
        AssertContacts([mary], rathdrum.Contacts);
        Assert.Equal(mary.Id, rathdrum.MainContactId);
        Assert.Equal([unlinked], rathdrum.OtherContacts);
    }

    [Fact]
    public async Task Should_ListInactiveContactsApart_When_TwoAreActiveAndThreeAreNot()
    {
        ContactSummary mary = await AddContactAsync(_rathdrumId, "Mary Walsh");
        ContactSummary john = await AddContactAsync(_rathdrumId, "John Byrne");
        ContactSummary cara = await AddContactAsync(_rathdrumId, "Cara Doyle");
        ContactSummary brian = await AddContactAsync(_rathdrumId, "Brian Kelly");
        ContactSummary aoife = await AddContactAsync(_rathdrumId, "Aoife Nolan");
        foreach (ContactSummary contact in new[] { cara, brian, aoife })
        {
            ContactActiveChange change = (await SetActiveAsync(contact, false)).Change!;
            Assert.Equal(contact, change.Contact);
            Assert.Empty(change.NeedReplacement);
        }

        LocationDetails location = await FindAsync(_rathdrumId);
        AssertContacts([john, mary], location.Contacts);
        AssertContacts([aoife, brian, cara], location.InactiveContacts);
        Assert.Empty(location.OtherContacts);

        await SetActiveAsync(cara, true);
        location = await FindAsync(_rathdrumId);
        AssertContacts([cara, john, mary], location.Contacts);
        AssertContacts([aoife, brian], location.InactiveContacts);
    }

    [Fact]
    public async Task Should_ApplyAtEveryLocationAndOfferNowhere_When_ContactIsInactive()
    {
        int arklowId = await AddLocationAsync(_murphyId, "Murphy's Arklow");
        int wicklowId = await AddLocationAsync(_murphyId, "Murphy's Wicklow");
        ContactSummary mary = await AddContactAsync(_rathdrumId, "Mary Walsh");
        ContactSummary john = await AddContactAsync(_rathdrumId, "John Byrne");
        await _store.LinkAsync(_murphyId, arklowId, mary.Id);
        await _store.LinkAsync(_murphyId, arklowId, john.Id);

        await SetActiveAsync(john, false);

        AssertContacts([john], (await FindAsync(arklowId)).InactiveContacts);
        Assert.Equal([mary], (await FindAsync(wicklowId)).OtherContacts);
        Assert.Equal(
            new LinkContactResult(LinkContactStatus.ContactInactive),
            await _store.LinkAsync(_murphyId, wicklowId, john.Id));
        Assert.Equal(
            new ReplaceMainContactResult(ReplaceMainContactStatus.ContactInactive),
            await ReplaceMainAsync(_rathdrumId, john.Id, mary.Id));
        Assert.Null((await FindAsync(wicklowId)).MainContactId);
        Assert.Equal(mary.Id, (await FindAsync(_rathdrumId)).MainContactId);
    }

    [Fact]
    public async Task Should_ListWhereAReplacementIsNeeded_When_MainContactIsMarkedInactive()
    {
        int wicklowId = await AddLocationAsync(_murphyId, "Murphy's Wicklow");
        int arklowId = await AddLocationAsync(_murphyId, "Murphy's Arklow");
        ContactSummary mary = await AddContactAsync(_rathdrumId, "Mary Walsh");
        ContactSummary john = await AddContactAsync(wicklowId, "John Byrne");
        await _store.LinkAsync(_murphyId, _rathdrumId, john.Id);
        await _store.LinkAsync(_murphyId, wicklowId, mary.Id);
        await _store.LinkAsync(_murphyId, arklowId, mary.Id);

        SetContactActiveResult result = await SetActiveAsync(mary, false);

        Assert.Equal(SetContactActiveStatus.Saved, result.Status);
        Assert.Equal(mary, result.Change!.Contact);
        Assert.Null(result.Change.NewMainContact);
        Assert.Equal([arklowId, _rathdrumId], result.Change.NeedReplacement.Select(place => place.Id));
        LocationDetails rathdrum = await FindAsync(_rathdrumId);
        Assert.Equal(mary.Id, rathdrum.MainContactId);
        AssertContacts([mary], rathdrum.InactiveContacts);
        AssertContacts([john], rathdrum.Contacts);

        Assert.Equal(
            ReplaceMainContactStatus.Replaced, (await ReplaceMainAsync(_rathdrumId, john.Id, mary.Id)).Status);
        Assert.Equal(john.Id, (await FindAsync(_rathdrumId)).MainContactId);
        Assert.Empty((await SetActiveAsync(mary, true)).Change!.NeedReplacement);
        LocationDetails arklow = await FindAsync(arklowId);
        Assert.Equal(mary.Id, arklow.MainContactId);
        AssertContacts([mary], arklow.Contacts);
    }

    [Fact]
    public async Task Should_ReplaceAndRetireTogether_When_ANewMainContactIsNamed()
    {
        int arklowId = await AddLocationAsync(_murphyId, "Murphy's Arklow");
        ContactSummary mary = await AddContactAsync(_rathdrumId, "Mary Walsh");
        ContactSummary john = await AddContactAsync(_rathdrumId, "John Byrne");
        await _store.LinkAsync(_murphyId, arklowId, mary.Id);

        SetContactActiveResult result = await SetActiveAsync(mary, false, john);

        Assert.Equal(john, result.Change!.NewMainContact);
        Assert.Equal([arklowId], result.Change.NeedReplacement.Select(place => place.Id));
        LocationDetails rathdrum = await FindAsync(_rathdrumId);
        Assert.Equal(john.Id, rathdrum.MainContactId);
        AssertContacts([mary], rathdrum.InactiveContacts);
    }

    [Fact]
    public async Task Should_KeepThemActive_When_TheNewMainContactCannotReplaceThem()
    {
        int arklowId = await AddLocationAsync(_murphyId, "Murphy's Arklow");
        ContactSummary mary = await AddContactAsync(_rathdrumId, "Mary Walsh");
        ContactSummary john = await AddContactAsync(_rathdrumId, "John Byrne");
        ContactSummary aoife = await AddContactAsync(_rathdrumId, "Aoife Nolan");
        ContactSummary unlinked = await AddContactAsync(arklowId, "Brian Kelly");
        await SetActiveAsync(john, false);

        Assert.Equal(
            new SetContactActiveResult(SetContactActiveStatus.NotReplaced), await SetActiveAsync(mary, false, john));
        Assert.Equal(
            new SetContactActiveResult(SetContactActiveStatus.NotFound), await SetActiveAsync(mary, false, unlinked));
        Assert.Equal(mary.Id, (await FindAsync(_rathdrumId)).MainContactId);

        // Someone else has made Aoife the main contact and then marked them inactive.
        await ReplaceMainAsync(_rathdrumId, aoife.Id, mary.Id);
        await SetActiveAsync(aoife, false);
        Assert.Equal(
            new SetContactActiveResult(SetContactActiveStatus.NotReplaced), await SetActiveAsync(mary, false, aoife));
        Assert.Equal(
            ReplaceMainContactStatus.ContactInactive,
            (await ReplaceMainAsync(_rathdrumId, aoife.Id, mary.Id)).Status);
        AssertContacts([mary], (await FindAsync(_rathdrumId)).Contacts);
    }

    [Fact]
    public async Task Should_ShowTheTypeAtEveryLocation_When_AContactGetsOne()
    {
        int owner = await AddTypeAsync("Owner"), buyer = await AddTypeAsync("Buyer");
        int arklowId = await AddLocationAsync(_murphyId, "Murphy's Arklow");
        ContactSummary mary = (await _store.AddAsync(_murphyId, _rathdrumId, "Mary Walsh", owner)).Contact!;
        await _store.LinkAsync(_murphyId, arklowId, mary.Id);
        Assert.Equal(new TypeChoice(owner, "Owner", false), await FindTypeAsync(arklowId));

        SetContactTypeResult changed = await _store.SetTypeAsync(_murphyId, arklowId, mary.Id, buyer);

        Assert.Equal(new TypeChoice(buyer, "Buyer", false), changed.Contact!.Type);
        Assert.Equal(changed.Contact.Type, await FindTypeAsync(_rathdrumId));
        Assert.Equal(["Buyer", "Owner"], (await FindAsync(_rathdrumId)).ContactTypes.Select(type => type.Name));
        await _store.SetTypeAsync(_murphyId, _rathdrumId, mary.Id, null);
        Assert.Null(await FindTypeAsync(arklowId));

        async Task<TypeChoice?> FindTypeAsync(int locationId) =>
            Assert.Single((await FindAsync(locationId)).Contacts).Type;
    }

    [Fact]
    public async Task Should_KeepAnArchivedTypeButOfferItToNobody_When_AContactHasIt()
    {
        int owner = await AddTypeAsync("Owner");
        ContactSummary mary = (await _store.AddAsync(_murphyId, _rathdrumId, "Mary Walsh", owner)).Contact!;
        ContactSummary john = await AddContactAsync(_rathdrumId, "John Byrne");
        await new DirectoryTypeStore(_db).SetArchivedAsync(DirectoryTypeKind.Contacts, owner, true);

        Assert.Equal(SetContactTypeStatus.Saved, await SetTypeAsync(mary, owner));
        Assert.Equal(SetContactTypeStatus.TypeNotAvailable, await SetTypeAsync(john, owner));
        Assert.Equal(
            AddContactStatus.TypeNotAvailable,
            (await _store.AddAsync(_murphyId, _rathdrumId, "Aoife Nolan", owner)).Status);

        LocationDetails location = await FindAsync(_rathdrumId);
        Assert.Empty(location.ContactTypes);
        Assert.Equal(
            [null, new TypeChoice(owner, "Owner", true)], location.Contacts.Select(contact => contact.Type));

        // Once given up, it can't be chosen again.
        await SetTypeAsync(mary, null);
        Assert.Equal(SetContactTypeStatus.TypeNotAvailable, await SetTypeAsync(mary, owner));
        Assert.Equal(
            SetContactTypeStatus.NotFound,
            (await _store.SetTypeAsync(_murphyId + 1, _rathdrumId, mary.Id, null)).Status);

        async Task<SetContactTypeStatus> SetTypeAsync(ContactSummary contact, int? type) =>
            (await _store.SetTypeAsync(_murphyId, _rathdrumId, contact.Id, type)).Status;
    }

    [Fact]
    public async Task Should_AddNobody_When_TheTypeIsDeletedJustBeforeSaving()
    {
        int owner = await AddTypeAsync("Owner");
        await using OrderingDbContext db = _database.CreateContext(new BeforeSaveInterceptor(async () =>
        {
            await using OrderingDbContext other = _database.CreateContext();
            await new DirectoryTypeStore(other).DeleteAsync(DirectoryTypeKind.Contacts, owner);
        }));

        AddContactResult result = await new ContactStore(db).AddAsync(_murphyId, _rathdrumId, "Mary Walsh", owner);

        Assert.Equal(AddContactStatus.TypeNotAvailable, result.Status);
        Assert.Empty((await FindAsync(_rathdrumId)).Contacts);
    }

    private static void AssertContacts(ContactSummary[] expected, IEnumerable<ContactWithType> contacts) =>
        Assert.Equal(expected, contacts.Select(contact => new ContactSummary(contact.Id, contact.Name)));

    private async Task<int> AddTypeAsync(string name) =>
        (await new DirectoryTypeStore(_db).AddAsync(DirectoryTypeKind.Contacts, name))!.Id;

    private static LinkContactResult Linked(ContactSummary contact) => new(LinkContactStatus.Linked, contact);

    /// <summary>Marks a contact of the Rathdrum location active or inactive.</summary>
    private Task<SetContactActiveResult> SetActiveAsync(
        ContactSummary contact, bool isActive, ContactSummary? newMain = null) =>
        _store.SetActiveAsync(_murphyId, _rathdrumId, contact.Id, isActive, newMain?.Id);

    private async Task<LocationDetails> FindAsync(int locationId)
    {
        await using OrderingDbContext db = _database.CreateContext();
        LocationDetails? location = await new ContactStore(db).FindLocationAsync(_murphyId, locationId);
        Assert.NotNull(location);
        return location;
    }

    private Task<ReplaceMainContactResult> ReplaceMainAsync(int locationId, int contactId, int replacesContactId) =>
        _store.ReplaceMainAsync(_murphyId, locationId, contactId, replacesContactId);

    private async Task<ContactSummary> AddContactAsync(int locationId, string name)
    {
        AddContactResult result = await _store.AddAsync(_murphyId, locationId, name);
        Assert.Equal(AddContactStatus.Added, result.Status);
        return result.Contact!;
    }

    private async Task<int> AddCustomerAsync(string name) => (await new CustomerStore(_db).AddAsync(name))!.Id;

    private async Task<int> AddLocationAsync(int customerId, string name) =>
        (await new CustomerStore(_db).AddLocationAsync(customerId, name, _townId)).Location!.Id;
}
