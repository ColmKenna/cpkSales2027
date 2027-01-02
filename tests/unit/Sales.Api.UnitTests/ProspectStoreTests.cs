using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Prospecting;
using Sales.Api.Features.Tablet;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

/// <summary>It is half past midnight on Friday 9 October in Ireland, and still Thursday in UTC.</summary>
public sealed class ProspectStoreTests : OrderingTestBase
{
    private const string Colm = "rep-colm";

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 8, 23, 30, 0, TimeSpan.Zero));
    private GeographyStore _geography = null!;
    private LeadStore _leads = null!;
    private ProspectStore _store = null!;
    private int _region;
    private int _wicklow;
    private int _arklow;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _geography = new GeographyStore(_db);
        _leads = Leads(_db);
        _store = Prospects(_db);
        _region = (await _geography.AddAsync("Leinster", null, null)).Place!.Id;
        _wicklow = (await _geography.AddAsync("Wicklow", _region, null)).Place!.Id;
        _arklow = await AddTownAsync("Arklow", _wicklow);
    }

    [Fact]
    public async Task Should_ConvertTheLead_When_ItsProspectIsSaved()
    {
        LeadSummary lead = await CaptureAsync();
        ProspectEntry entry = Entry(lead.Id);

        CreateProspectResult created = await _store.CreateAsync(Colm, entry);

        Assert.Equal(CreateProspectStatus.Created, created.Status);
        Assert.Equal(new TownSummary(_arklow, "Arklow", "Wicklow", "Leinster"), created.Prospect!.Town);
        LeadSummary converted = Assert.Single((await _leads.ListAsync(Colm)).Leads);
        Assert.Equal(
            lead with { State = LeadState.Converted, ConvertedOn = new DateOnly(2026, 10, 9), Prospect = created.Prospect },
            converted);
        Prospect saved = await _db.Prospects.AsNoTracking().SingleAsync();
        Assert.Equal((Colm, "Main Street Pharmacy", "Ask for Mary"), (saved.RepId, saved.Name, saved.Notes));

        // It stays converted, however long ago that was, and can't be worked any more.
        _clock.Advance(TimeSpan.FromDays(100));
        Assert.Equal(new LeadChange(converted, false), await _leads.FollowUpAsync(Colm, lead.Id));
        Assert.Equal(new LeadChange(converted, false), await _leads.CloseAsync(Colm, lead.Id, "Unit never opened"));
        Assert.Equal(LeadState.Converted, (await _store.StartAsync(Colm, lead.Id))!.Lead.State);
    }

    [Fact]
    public async Task Should_SaveOneProspect_When_TheSameOneIsSentAgain()
    {
        ProspectEntry entry = Entry((await CaptureAsync()).Id);
        CreateProspectResult created = await _store.CreateAsync(Colm, entry);

        Assert.Equal(created, await _store.CreateAsync(Colm, entry));
        var refused = new CreateProspectResult(CreateProspectStatus.Refused);
        Assert.Equal(refused, await _store.CreateAsync(Colm, entry with { Name = "Another" }));
        Assert.Equal(refused, await _store.CreateAsync(Colm, entry with { SubmissionId = Guid.NewGuid() }));
        Assert.Equal(refused, await _store.CreateAsync(Colm, entry with { LeadId = (await CaptureAsync()).Id }));
        Assert.Equal(1, await _db.Prospects.CountAsync());
    }

    [Fact]
    public async Task Should_SaveADraftThatSaysWhatIsMissing_When_TheRepHasNoLead()
    {
        var catalog = new CatalogStore(_db, _clock);
        Guid balm = (await catalog.TryAddAsync("BAL-1", "Balm", 2m)).Item!.Id;
        Guid codeine = (await catalog.TryAddAsync("COD-1", "Codeine", 5m)).Item!.Id;
        var group = new RestrictionGroup { Name = "Pharmacy", NormalizedName = "PHARMACY" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        await new ProductStore(_db, _clock).SetRestrictionGroupAsync(codeine, group.Id);
        var rival = new CompetitorNoteEntry("A cheaper balm", CompetitorNoteLink.Products, [balm], null);
        var stand = new CompetitorNoteEntry("A stand of sun cream", CompetitorNoteLink.None, [], null);
        var ranges = new ProductRangeStore(_db);
        int gifts = (await ranges.CreateAsync("Gifts", new HashSet<Guid> { balm })).Range!.Id;
        int medicines = (await ranges.CreateAsync("Medicines", new HashSet<Guid> { codeine })).Range!.Id;
        var sets = new CompetitorNoteEntry("Gift sets", CompetitorNoteLink.Range, [], null, gifts);
        ProspectEntry entry = Entry() with { Sells = [rival, stand, sets] };

        foreach (CompetitorNoteEntry unusable in new[]
        {
            rival with { ProductIds = [balm, codeine] }, rival with { ProductIds = [Guid.NewGuid()] },
            new CompetitorNoteEntry("Vitamins", CompetitorNoteLink.Category, [], 999),
            sets with { RangeId = medicines }, sets with { RangeId = 999 }
        })
            Assert.Equal(
                CreateProspectStatus.ProductUnavailable,
                (await _store.CreateAsync(Colm, entry with { Sells = [unusable] })).Status);
        CreateProspectResult created = await _store.CreateAsync(Colm, entry);
        Assert.Equal(CreateProspectStatus.Created, created.Status);
        Assert.Equal(created, await _store.CreateAsync(Colm, entry));
        await _store.CreateAsync(Colm, Entry() with { Name = "Harbour Vet", Susceptibility = Susceptibility.Low, Position = null });

        foreach (ProspectEntry changed in new[]
        {
            entry with { Susceptibility = Susceptibility.Low }, entry with { SusceptibilityNotes = null },
            entry with { Position = null }, entry with { Sells = [stand, rival, sets] }, entry with { Sells = [rival, stand] },
            entry with { Sells = [rival, stand, sets with { RangeId = medicines }] },
            entry with { Notes = null }
        })
            Assert.Equal(CreateProspectStatus.Refused, (await _store.CreateAsync(Colm, changed)).Status);

        IReadOnlyList<RepProspect> mine = await _store.ListAsync(Colm);
        Assert.Equal(["Harbour Vet", "Main Street Pharmacy"], mine.Select(prospect => prospect.Name));
        Assert.Equal([Susceptibility.Low, Susceptibility.High], mine.Select(prospect => prospect.Susceptibility));
        Assert.Equal(new DateOnly(2026, 10, 9), mine[1].SavedOn);
        Assert.Equal(
            [ProspectDetail.Address, ProspectDetail.ContactDetails, ProspectDetail.LocationType], mine[1].ToComplete);
        Assert.Empty(await _store.ListAsync("rep-aoife"));
        Prospect saved = await _db.Prospects.AsNoTracking().SingleAsync(p => p.Id == mine[1].Id);
        Assert.Equal((null, entry.Position), (saved.LeadId, saved.Position));
        Assert.Equal(
            [null, null, new SavedNoteRange("Gifts", false)],
            (await _store.FindAsync(Colm, saved.Id))!.Sells.Select(note => note.Range));
    }

    [Fact]
    public async Task Should_ClearWhatIsMissing_When_TheRepAddsItLater()
    {
        var types = new DirectoryTypeStore(_db);
        int pharmacy = (await types.AddAsync(DirectoryTypeKind.Locations, "Pharmacy"))!.Id;
        int vet = (await types.AddAsync(DirectoryTypeKind.Locations, "Vet"))!.Id;
        int kiosk = (await types.AddAsync(DirectoryTypeKind.Locations, "Kiosk"))!.Id;
        await types.SetArchivedAsync(DirectoryTypeKind.Locations, kiosk, true);
        int id = (await _store.CreateAsync(Colm, Entry())).Prospect!.Id;
        var address = new ProspectDetails("12 Main Street\nY14 AB12", null, null);
        var all = new ProspectDetails("12 Main Street\nY14 AB12", "Mary Walsh", pharmacy);

        Assert.Equal([ProspectDetail.ContactDetails, ProspectDetail.LocationType], await CompleteAsync(0, address));
        Assert.Empty((await CompleteAsync(1, all))!);
        Assert.Empty(Assert.Single(await _store.ListAsync(Colm)).ToComplete);

        // A copy of a request that was saved is not a conflict, but an older page can't undo a later change.
        Assert.Empty((await CompleteAsync(1, all))!);
        Assert.Equal(CompleteProspectStatus.DetailsChanged, (await _store.CompleteAsync(Colm, id, 1, address)).Status);
        Assert.Equal(CompleteProspectStatus.NotFound, (await _store.CompleteAsync("rep-aoife", id, 2, address)).Status);
        foreach (int unusable in new[] { kiosk, 999 })
            Assert.Equal(
                CompleteProspectStatus.TypeNotAvailable,
                (await _store.CompleteAsync(Colm, id, 2, all with { LocationTypeId = unusable })).Status);

        // The type stays when Head Office archives it, and they can't delete it.
        Assert.Equal(1, (await types.SetArchivedAsync(DirectoryTypeKind.Locations, pharmacy, true))!.UseCount);
        Assert.Equal(DeleteTypeStatus.InUse, (await types.DeleteAsync(DirectoryTypeKind.Locations, pharmacy)).Status);
        Assert.Empty((await CompleteAsync(2, all with { MainContact = "John Byrne" }))!);
        ProspectRecord record = (await _store.FindAsync(Colm, id))!;
        Assert.Equal((3, all with { MainContact = "John Byrne" }), (record.Revision, record.Details));
        Assert.Equal([new TypeChoice(pharmacy, "Pharmacy", true), new TypeChoice(vet, "Vet", false)], record.LocationTypes);
        Assert.Null(await _store.FindAsync("rep-aoife", id));

        // A detail that the rep takes away is missing again.
        Assert.Equal([ProspectDetail.Address], await CompleteAsync(3, record.Details with { Address = null }));

        async Task<IReadOnlyList<ProspectDetail>?> CompleteAsync(int revision, ProspectDetails details) =>
            (await _store.CompleteAsync(Colm, id, revision, details)).Progress?.ToComplete;
    }

    [Fact]
    public async Task Should_KeepTheSusceptibilityHistory_When_TheRepChangesItOrCompletesTheProspect()
    {
        ProspectEntry entry = Entry();
        int id = (await _store.CreateAsync(Colm, entry)).Prospect!.Id;
        var first = new ProspectRating(Susceptibility.High, "Unhappy with their wholesaler", new DateOnly(2026, 10, 9));
        _clock.Advance(TimeSpan.FromDays(7));

        Assert.Equal(first, await _store.RateAsync(Colm, id, Susceptibility.High, first.Notes));
        var second = new ProspectRating(Susceptibility.Low, null, new DateOnly(2026, 10, 16));
        Assert.Equal(second, await _store.RateAsync(Colm, id, Susceptibility.Low, null));
        Assert.Equal(second, await _store.RateAsync(Colm, id, Susceptibility.Low, null));
        Assert.Null(await _store.RateAsync("rep-aoife", id, Susceptibility.Medium, null));
        await _store.CompleteAsync(Colm, id, 0, new ProspectDetails("12 Main Street", "Mary Walsh", null));

        ProspectRecord record = (await _store.FindAsync(Colm, id))!;
        Assert.Equal([second, first], record.Ratings);
        Assert.Equal((entry.Notes, entry.Position), (record.Notes, record.Position));
        Assert.Equal(Susceptibility.Low, Assert.Single(await _store.ListAsync(Colm)).Susceptibility);

        // The form that saved it can still be sent again.
        Assert.Equal(id, (await _store.CreateAsync(Colm, entry)).Prospect!.Id);
    }

    [Fact]
    public async Task Should_SaveTheLikelyDuplicates_When_TheTownHasThem()
    {
        int wexford = await AddTownAsync("Wexford", _wicklow);
        int byCustomer = await AddLocationAsync("Murphy's Pharmacy Ltd", "Main Street", _arklow);
        int byLocation = await AddLocationAsync("Leinster Health", "Murphy Chemist", _arklow);
        await AddLocationAsync("Harbour Vet", "Harbour Vet", _arklow);
        await AddLocationAsync("Murphy Pharmacies", "Murphy", wexford);

        CreateProspectResult first = await _store.CreateAsync(Colm, Entry() with { Name = "Murphys, Main Street" });
        Assert.Equal(
            [(first.Prospect!.Id, byCustomer, null), (first.Prospect.Id, byLocation, null)],
            (await MatchesAsync()).Select(match => (match.ProspectId, match.LocationId, match.EarlierProspectId)));

        // Another rep's prospect counts too, and saving is never refused. Sending it again finds nothing new.
        ProspectEntry same = Entry() with { Name = "Murphy's Pharmacy" };
        CreateProspectResult second = await _store.CreateAsync("rep-aoife", same);
        Assert.Equal(CreateProspectStatus.Created, second.Status);
        await _store.CreateAsync("rep-aoife", same);
        List<DuplicateMatch> matches = await MatchesAsync();
        Assert.Equal(5, matches.Count);
        Assert.Equal((second.Prospect!.Id, null, first.Prospect.Id),
            (matches[^1].ProspectId, matches[^1].LocationId, matches[^1].EarlierProspectId));

        await _store.CreateAsync(Colm, Entry() with { Name = "Doyle's Pharmacy, Main Street" });
        Assert.Equal(5, await _db.DuplicateMatches.CountAsync());
    }

    [Theory]
    [InlineData("Murphy's Pharmacy", "MURPHY CHEMISTS LTD", true)]
    [InlineData("O’Brien’s", "O Brien Pharmacy", true)]
    [InlineData("Ó Briain", "O'Briain & Co.", true)]
    [InlineData("McCabes Arklow", "Mc Cabe's Pharmacy, Upper Main Street", true)]
    [InlineData("Gallagher Pharmacy", "Gallaher Pharmacy", true)]
    [InlineData("Hickeys", "Hickey Doyle Pharmacy", true)]
    [InlineData("The Pharmacy, Arklow", "Arklow Chemist", true)]
    [InlineData("Main Street Pharmacy", "Main St. Pharmacy", true)]
    [InlineData("Main Street Pharmacy", "Main Street Chemist", true)]
    [InlineData("Main Street Pharmacy", "Main Street", false)]
    [InlineData("Murphy's, Main Street", "Doyle's, Main Street", false)]
    [InlineData("Moran Pharmacy", "Doran Pharmacy", false)]
    [InlineData("Daly", "Day", false)]
    [InlineData("Murphy Kelly", "Murphy Doyle", false)]
    [InlineData("Arklow", "Arklow", false)]
    public void Should_TellWhetherTwoNamesAreAlike_When_TheyAreInOneTown(string name, string other, bool expected)
    {
        Assert.Equal(expected, BusinessNames.AreAlike(name, other, "Arklow"));
        Assert.Equal(expected, BusinessNames.AreAlike(other, name, "Arklow"));
    }

    [Fact]
    public async Task Should_RefuseAndSaveNothing_When_TheLeadOrTownCantBeUsed()
    {
        LeadSummary scheduled = await CaptureAsync(actionableFrom: new DateOnly(2026, 10, 10));
        LeadSummary dead = await CaptureAsync();
        await _leads.CloseAsync(Colm, dead.Id, "Unit never opened");
        LeadSummary active = await CaptureAsync();
        int archived = await AddTownAsync("Aughrim", _wicklow);
        await _geography.SetTownArchivedAsync(archived, true);

        Assert.Equal(CreateProspectStatus.Refused, await CreateAsync(Entry(scheduled.Id)));
        Assert.Equal(CreateProspectStatus.Refused, await CreateAsync(Entry(dead.Id)));
        Assert.Equal(CreateProspectStatus.TownNotFound, await CreateAsync(Entry(active.Id) with { TownId = archived }));
        Assert.Equal(CreateProspectStatus.TownNotFound, await CreateAsync(Entry(active.Id) with { TownId = 0 }));
        Assert.Equal(CreateProspectStatus.LeadNotFound, await CreateAsync(Entry(active.Id), "rep-aoife"));
        Assert.Null(await _store.StartAsync("rep-aoife", active.Id));

        Assert.False(await _db.Prospects.AnyAsync());
        Assert.Equal([active, dead with { State = LeadState.Dead, ClosedOn = new DateOnly(2026, 10, 9), ClosedReason = "Unit never opened" }, scheduled],
            (await _leads.ListAsync(Colm)).Leads);

        // A stale lead can be visited, and a scheduled one once its day comes.
        _clock.Advance(TimeSpan.FromDays(60));
        Assert.Equal(CreateProspectStatus.Created, await CreateAsync(Entry(active.Id)));
        Assert.Equal(CreateProspectStatus.Created, await CreateAsync(Entry(scheduled.Id)));

        async Task<CreateProspectStatus> CreateAsync(ProspectEntry entry, string repId = Colm) =>
            (await _store.CreateAsync(repId, entry)).Status;
    }

    [Fact]
    public async Task Should_KeepWhatItSells_When_TheRepLostAccessToAProductBeforeSync()
    {
        Guid codeine = (await new CatalogStore(_db, _clock).TryAddAsync("COD-1", "Codeine", 5m)).Item!.Id;
        var snapshot = new RepSnapshot
        {
            Id = Guid.NewGuid(), RepId = Colm, TakenAtUtc = _clock.GetUtcNow(), LocationIds = []
        };
        _db.Reps.Add(new Rep { Id = Colm, Name = "Colm" });
        _db.RepSnapshots.Add(snapshot);
        var group = new RestrictionGroup { Name = "Pharmacy", NormalizedName = "PHARMACY" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        await new ProductStore(_db, _clock).SetRestrictionGroupAsync(codeine, group.Id);
        _clock.Advance(TimeSpan.FromHours(8));
        ProspectEntry entry = Selling(codeine) with
        {
            Captured = new OfflineCapture(snapshot.Id, snapshot.TakenAtUtc.AddHours(1))
        };

        Assert.Equal(CreateProspectStatus.ProductUnavailable, await CreateAsync(Selling(codeine)));
        Assert.Equal(CreateProspectStatus.ProductUnavailable, await CreateAsync(
            Selling(Guid.NewGuid()) with { Captured = entry.Captured }));
        Assert.Equal(CreateProspectStatus.NotInSnapshot, await CreateAsync(entry, "rep-aoife"));
        Assert.Equal(CreateProspectStatus.Created, await CreateAsync(entry));

        Prospect saved = await _db.Prospects.AsNoTracking()
            .Include(p => p.SellingNotes).ThenInclude(note => note.Products)
            .SingleAsync();
        Assert.Equal(entry.Captured!.At, saved.CreatedAtUtc);
        Assert.Equal(codeine, Assert.Single(Assert.Single(saved.SellingNotes).Products).ProductId);

        ProspectEntry Selling(Guid product) => Entry() with
        {
            Sells = [new CompetitorNoteEntry("A cheaper one", CompetitorNoteLink.Products, [product], null)]
        };

        async Task<CreateProspectStatus> CreateAsync(ProspectEntry prospect, string repId = Colm) =>
            (await _store.CreateAsync(repId, prospect)).Status;
    }

    [Fact]
    public async Task Should_ConvertOnlyTheRepsOwnLead_When_TheyVisitedItOffline()
    {
        var snapshot = new RepSnapshot
        {
            Id = Guid.NewGuid(), RepId = Colm, TakenAtUtc = _clock.GetUtcNow(), LocationIds = []
        };
        _db.Reps.Add(new Rep { Id = Colm, Name = "Colm" });
        _db.RepSnapshots.Add(snapshot);
        await _db.SaveChangesAsync();
        var elsewhere = new LeadEntry(Guid.NewGuid(), "New chemist, Arklow", "Mentioned by a customer", null);
        LeadSummary others = (await _leads.CaptureAsync("rep-aoife", elsewhere))!;
        // The rep went there before the day that they planned to.
        LeadEntry planned = elsewhere with { SubmissionId = Guid.NewGuid(), ActionableFrom = new DateOnly(2026, 10, 20) };
        int own = (await _leads.CaptureAsync(Colm, planned))!.Id;
        _clock.Advance(TimeSpan.FromHours(8));

        Assert.Null((await VisitAsync(elsewhere)).LeadId);
        Assert.Equal([others], (await _leads.ListAsync("rep-aoife")).Leads);
        Assert.Equal(own, (await VisitAsync(planned)).LeadId);
        Assert.Equal(LeadState.Converted, Assert.Single((await _leads.ListAsync(Colm)).Leads).State);

        async Task<Prospect> VisitAsync(LeadEntry lead)
        {
            ProspectEntry entry = Entry() with
            {
                Captured = new OfflineCapture(snapshot.Id, snapshot.TakenAtUtc.AddHours(1)), LeadSubmissionId = lead.SubmissionId
            };
            Assert.Equal(CreateProspectStatus.Created, (await _store.CreateAsync(Colm, entry)).Status);
            return await _db.Prospects.AsNoTracking().SingleAsync(prospect => prospect.SubmissionId == entry.SubmissionId);
        }
    }

    [Fact]
    public async Task Should_LeaveTheLeadOpen_When_SavingTheProspectFails()
    {
        LeadSummary lead = await CaptureAsync();
        await using OrderingDbContext db = _database.CreateContext(
            new BeforeSaveInterceptor(() => throw new InvalidOperationException("The database is gone.")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Prospects(db).CreateAsync(Colm, Entry(lead.Id)));

        Assert.Equal([lead], (await _leads.ListAsync(Colm)).Leads);
    }

    [Theory]
    [InlineData("New chemist, Main Street Arklow", "Arklow")]
    [InlineData("New chemist in ARKLOW. ", "Arklow")]
    [InlineData("New vet, Newtown", "Newtown, Newtown")]
    [InlineData("New chemist, Arklow, beside the bank", "")]
    [InlineData("The old Barklow", "")]
    [InlineData("New chemist, Aughrim", "")]
    public async Task Should_OfferTheTownThatTheLeadEndsWith_When_ItIsVisited(string description, string expected)
    {
        await AddTownAsync("Newtown", _wicklow);
        await AddTownAsync("Newtown", (await _geography.AddAsync("Kildare", _region, null)).Place!.Id);
        await _geography.SetTownArchivedAsync(await AddTownAsync("Aughrim", _wicklow), true);

        ProspectStart start = (await _store.StartAsync(Colm, (await CaptureAsync(description)).Id))!;

        Assert.Equal(expected, string.Join(", ", start.Towns.Items.Select(town => town.Name)));
    }

    [Fact]
    public async Task Should_KeepTheTown_When_AProspectIsInIt()
    {
        await _store.CreateAsync(Colm, Entry((await CaptureAsync()).Id));

        Assert.False((await _geography.FindTownAsync(_arklow))!.CanDelete);
        Assert.Equal(DeleteTownStatus.InUse, (await _geography.DeleteTownAsync(_arklow)).Status);
    }

    [Fact]
    public async Task Should_ChangeOnlyWhatTheRepChangedAndNobodyElseDid_When_ATabletSendsDetailsLater()
    {
        (Guid prospect, Guid snapshot) = await AddOnTabletAsync();
        (int pharmacy, int vet) = (await AddTypeAsync("Pharmacy"), await AddTypeAsync("Vet"));
        int id = (await _db.Prospects.AsNoTracking().SingleAsync()).Id;
        ProspectDetails seen = new(null, null, null), chosen = new("12 Main Street", "Mary Walsh", pharmacy);
        ProspectUpdate update = new(
            prospect, seen, chosen with { LocationTypeId = null }, null, null, new OfflineCapture(snapshot, _clock.GetUtcNow()));

        UpdateProspectResult first = await _store.UpdateOfflineAsync(Colm, update);
        UpdateProspectResult again = await _store.UpdateOfflineAsync(Colm, update);

        Assert.Equal((id, 0), (first.Saved!.Id, first.Saved.Changes.Count));
        Assert.Equal((id, 0), (again.Saved!.Id, again.Saved.Changes.Count));
        Assert.Equal(new ProspectDetails("12 Main Street", "Mary Walsh", null), await DetailsAsync(id));

        // On the website the rep chose a type and another contact since.
        await _store.CompleteAsync(Colm, id, 1, chosen with { MainContact = "Tom Byrne", LocationTypeId = vet });
        UpdateProspectResult later = await _store.UpdateOfflineAsync(Colm, update with
        {
            Seen = new ProspectDetails("12 Main Street", "Mary Walsh", null),
            Chosen = new ProspectDetails("14 Main Street", null, pharmacy)
        });

        Assert.Equal([CaptureChange.DetailsKept], later.Saved!.Changes);
        Assert.Equal(new ProspectDetails("14 Main Street", "Tom Byrne", vet), await DetailsAsync(id));
    }

    [Fact]
    public async Task Should_LookForDuplicatesOfTheAddress_When_ATabletSendsIt()
    {
        (Guid prospect, Guid snapshot) = await AddOnTabletAsync();
        int other = (await _store.CreateAsync("rep-aoife", Entry() with { Name = "Byrne Vets" })).Prospect!.Id;
        await _store.CompleteAsync("rep-aoife", other, 0, new ProspectDetails("12 Main Street", null, null));

        await _store.UpdateOfflineAsync(Colm, new ProspectUpdate(
            prospect, new ProspectDetails(null, null, null), new ProspectDetails("12 Main St.", null, null), null, null,
            new OfflineCapture(snapshot, _clock.GetUtcNow())));

        Assert.Equal(other, Assert.Single(await MatchesAsync()).EarlierProspectId);
    }

    [Fact]
    public async Task Should_KeepTheLastSusceptibilityCurrent_When_AnEarlierOneArrivesAfterIt()
    {
        (Guid prospect, Guid snapshot) = await AddOnTabletAsync();
        int id = (await _db.Prospects.AsNoTracking().SingleAsync()).Id;
        _clock.Advance(TimeSpan.FromDays(1));
        DateTimeOffset onTablet = _clock.GetUtcNow();
        _clock.Advance(TimeSpan.FromDays(1));
        ProspectDetails none = new(null, null, null);
        ProspectUpdate update = new(
            prospect, none, none, Susceptibility.Medium, "New owner", new OfflineCapture(snapshot, onTablet));

        Assert.Empty((await _store.UpdateOfflineAsync(Colm, update)).Saved!.Changes);
        Assert.Equal(Susceptibility.Medium, Assert.Single(await _store.ListAsync(Colm)).Susceptibility);
        await _store.RateAsync(Colm, id, Susceptibility.Low, null);
        ProspectUpdate earlier = update with
        {
            Susceptibility = Susceptibility.High, SusceptibilityNotes = null,
            Captured = new OfflineCapture(snapshot, onTablet.AddHours(1))
        };

        Assert.Equal([CaptureChange.RatedLater], (await _store.UpdateOfflineAsync(Colm, earlier)).Saved!.Changes);
        Assert.Equal([CaptureChange.RatedLater], (await _store.UpdateOfflineAsync(Colm, earlier)).Saved!.Changes);

        Assert.Equal(Susceptibility.Low, Assert.Single(await _store.ListAsync(Colm)).Susceptibility);
        ProspectRecord record = (await _store.FindAsync(Colm, id))!;
        Assert.Equal(
            [Susceptibility.Low, Susceptibility.High, Susceptibility.Medium, Susceptibility.High],
            record.Ratings.Select(rating => rating.Susceptibility));
        Assert.Equal(new ProspectRating(Susceptibility.Medium, "New owner", new DateOnly(2026, 10, 10)), record.Ratings[2]);
        Assert.Equal(record.Ratings, Assert.Single(await _store.ReadOpenAsync(Colm)).Ratings);
    }

    [Fact]
    public async Task Should_TakeALocationTypeUnlessItIsGone_When_HeadOfficeChangedThemSinceTheSync()
    {
        (Guid prospect, Guid snapshot) = await AddOnTabletAsync();
        int pharmacy = await AddTypeAsync("Pharmacy");
        ProspectDetails none = new(null, null, null);
        ProspectUpdate update = new(
            prospect, none, none with { LocationTypeId = pharmacy }, null, null, new OfflineCapture(snapshot, _clock.GetUtcNow()));
        Assert.Equal(
            UpdateProspectStatus.TypeNotFound,
            (await _store.UpdateOfflineAsync(Colm, update with { Chosen = new ProspectDetails("12 Main Street", null, 999) })).Status);
        Assert.Equal(none, Assert.Single(await _store.ReadOpenAsync(Colm)).Details);

        await _db.LocationTypes.ExecuteUpdateAsync(type => type.SetProperty(t => t.IsArchived, true));
        Assert.Empty(await _store.ReadLocationTypesAsync(Colm));
        Assert.Empty((await _store.UpdateOfflineAsync(Colm, update)).Saved!.Changes);

        Assert.Equal(pharmacy, Assert.Single(await _store.ReadOpenAsync(Colm)).Details.LocationTypeId);
        Assert.Equal(new TypeChoice(pharmacy, "Pharmacy", true), Assert.Single(await _store.ReadLocationTypesAsync(Colm)));
    }

    [Fact]
    public async Task Should_ChangeNothing_When_TheProspectOrTheSnapshotOfAnUpdateIsNotTheReps()
    {
        (Guid prospect, Guid snapshot) = await AddOnTabletAsync();
        ProspectUpdate update = new(
            prospect, new ProspectDetails(null, null, null), new ProspectDetails("12 Main Street", null, null), null, null,
            new OfflineCapture(snapshot, _clock.GetUtcNow()));

        Assert.Equal(UpdateProspectStatus.NotInSnapshot, (await _store.UpdateOfflineAsync("rep-aoife", update)).Status);
        Assert.Equal(
            UpdateProspectStatus.NotFound,
            (await _store.UpdateOfflineAsync(Colm, update with { ProspectSubmissionId = Guid.NewGuid() })).Status);
        Assert.Null(Assert.Single(await _store.ReadOpenAsync(Colm)).Details.Address);
    }

    /// <summary>A prospect of Colm's, and a snapshot that a tablet of theirs took at the same moment.</summary>
    private async Task<(Guid Prospect, Guid Snapshot)> AddOnTabletAsync()
    {
        ProspectEntry entry = Entry();
        await _store.CreateAsync(Colm, entry);
        var snapshot = new RepSnapshot { Id = Guid.NewGuid(), RepId = Colm, TakenAtUtc = _clock.GetUtcNow(), LocationIds = [] };
        _db.Reps.Add(new Rep { Id = Colm, Name = "Colm" });
        _db.RepSnapshots.Add(snapshot);
        await _db.SaveChangesAsync();
        return (entry.SubmissionId, snapshot.Id);
    }

    private async Task<int> AddTypeAsync(string name)
    {
        var type = new LocationType { Name = name, NormalizedName = name.ToUpperInvariant() };
        _db.LocationTypes.Add(type);
        await _db.SaveChangesAsync();
        return type.Id;
    }

    private async Task<ProspectDetails> DetailsAsync(int id) => (await _store.FindAsync(Colm, id))!.Details;

    private async Task<int> AddTownAsync(string name, int county) =>
        (await _geography.AddAsync(name, _region, county)).Place!.Id;

    private async Task<LeadSummary> CaptureAsync(
        string description = "New chemist, Main Street Arklow", DateOnly? actionableFrom = null) =>
        (await _leads.CaptureAsync(
            Colm, new LeadEntry(Guid.NewGuid(), description, "Mentioned by Murphy's Rathdrum", actionableFrom)))!;

    private ProspectEntry Entry(int? leadId = null) =>
        new(Guid.NewGuid(), leadId, "Main Street Pharmacy", _arklow, Susceptibility.High, "Unhappy with their wholesaler", "Ask for Mary")
        {
            Position = new PositionReading(new GeoPosition(52.7941, -6.1649), 12.5)
        };

    private async Task<int> AddLocationAsync(string customer, string location, int town)
    {
        var customers = new CustomerStore(_db);
        int id = (await customers.AddAsync(customer))!.Id;
        return (await customers.AddLocationAsync(id, location, town)).Location!.Id;
    }

    private Task<List<DuplicateMatch>> MatchesAsync() =>
        _db.DuplicateMatches.AsNoTracking().OrderBy(match => match.Id).ToListAsync();

    private LeadStore Leads(OrderingDbContext db) => new(db, _clock, Options.Create(new LeadOptions()));

    private ProspectStore Prospects(OrderingDbContext db) => 
        new(db, _clock, Leads(db), new GeographyStore(db), new RepProductStore(db, _clock));
}
