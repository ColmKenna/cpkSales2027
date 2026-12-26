using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

/// <summary>Proposing range changes for a chain on a call, taking them off again, and listing them for Head Office.</summary>
public sealed class RangeReviewTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";

    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CallStore _calls = null!;
    private CallCorrectionStore _corrections = null!;
    private SavedRecordStore _records = null!;
    private int _master;
    private int _branch;
    private int _everyday;
    private int _christmas;
    private int _summer;
    private int _medicines;
    private int _old;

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
        _master = (await customers.AddLocationAsync(customer, "Head office", town)).Location!.Id;
        _branch = (await customers.AddLocationAsync(customer, "Arklow", town)).Location!.Id;
        Assert.Equal(SetLocationSetupStatus.Saved, await new LocationSetupStore(_db).SetAsync(
            customer, _branch, new LocationSetup(null, [], _master), new LocationSetup(null, [], null)));

        var catalog = new CatalogStore(_db, TimeProvider.System);
        Guid open = (await catalog.TryAddAsync("PLA-1", "Plasters", 2m)).Item!.Id;
        Guid restricted = (await catalog.TryAddAsync("MED-1", "Tablets", 2m)).Item!.Id;
        var group = new RestrictionGroup { Name = "Medicines", NormalizedName = "MEDICINES" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        await _db.CatalogItems.Where(item => item.Id == restricted)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.RestrictionGroupId, group.Id));
        _everyday = await AddRangeAsync("Everyday", open);
        _christmas = await AddRangeAsync("Christmas", open);
        _summer = await AddRangeAsync("Summer", open);
        _medicines = await AddRangeAsync("Medicines", restricted);
        _old = await AddRangeAsync("Old", open);
        await _db.ProductRanges.Where(range => range.Id == _old)
            .ExecuteUpdateAsync(range => range.SetProperty(r => r.IsArchived, true));
        await AgreeAsync(_everyday);

        var coverage = new CoverageStore(_db, geography, new RepStore(_db), TimeProvider.System);
        foreach (int location in new[] { _master, _branch })
            Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
                new PlaceKey(CoverageLevel.Location, location),
                new StaffMember(Colm, "Colm", null),
                "manager",
                [new ExpectedMove(null, 1)]));
        var products = new RepProductStore(_db, TimeProvider.System);
        _calls = new CallStore(_db, coverage, products, TimeProvider.System);
        _corrections = new CallCorrectionStore(_db, products);
        _records = new SavedRecordStore(_db, coverage, products, new OrderCutOff(Options.Create(new OrderCutOffOptions()), TimeProvider.System));
        _db.ChangeTracker.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_SendOneProposalToHeadOffice_When_TheCallIsSavedAndSentAgain()
    {
        CallSubmission call = Review(Add(_christmas), Remove(_everyday));

        SaveCallResult saved = await SaveAsync(call);

        Assert.Equal(SaveCallStatus.Saved, saved.Status);
        Assert.Equal(saved, await SaveAsync(call));
        Assert.Equal(
            SaveCallStatus.SavedDifferently, (await SaveAsync(call with { RangeChanges = [Add(_christmas)] })).Status);
        WaitingRangeProposals waiting = await new RangeProposalStore(_db).ListWaitingAsync();
        Assert.Equal(1, waiting.Count);
        WaitingRangeProposal proposal = Assert.Single(waiting.Items);
        Assert.Equal(
            ("Colm", "Murphy Group", "Head office"), (proposal.RepName, proposal.Customer.Name, proposal.Location.Name));
        Assert.Equal(new ProposedRange(_christmas, "Christmas", false), Assert.Single(proposal.Assign));
        Assert.Equal(new ProposedRange(_everyday, "Everyday", false), Assert.Single(proposal.Remove));

        // Nothing changes for the chain until Head Office decides.
        Assert.Equal(_everyday, (await _db.AgreedRanges.AsNoTracking().SingleAsync()).RangeId);
        SavedRangeReview review = (await _records.ReadCallAsync(_master, Colm, saved.CallId!.Value))!.RangeReview!;
        Assert.True(review.IsWaiting);
        Assert.Equal(
            [new(_christmas, "Christmas", RangeChangeKind.Assign), new(_everyday, "Everyday", RangeChangeKind.Remove)],
            review.Changes);
    }

    [Fact]
    public async Task Should_RefuseTheCall_When_ARangeCannotBeChangedAsProposed()
    {
        await AgreeAsync(_old);
        RangeChange[] refused =
            [Add(_everyday), Remove(_christmas), Add(_old), Add(_medicines), Remove(_medicines), Add(int.MaxValue)];
        foreach (RangeChange change in refused)
            Assert.Equal(SaveCallStatus.RangesChanged, (await SaveAsync(Review(Add(_summer), change))).Status);
        Assert.Equal(SaveCallStatus.RangesChanged, (await _calls.SaveAsync(_branch, Colm, Review(Add(_christmas)))).Status);
        Assert.False(await _db.Calls.AnyAsync());

        // An archived one can still be removed. While it waits, no other change can be proposed for it.
        Assert.Equal(SaveCallStatus.Saved, (await SaveAsync(Review(Add(_summer), Remove(_old)))).Status);
        Assert.Equal(SaveCallStatus.RangesChanged, (await SaveAsync(Review(Add(_summer)))).Status);
        Assert.Equal(SaveCallStatus.RangesChanged, (await SaveAsync(Review(Remove(_old)))).Status);
        await _db.RangeProposals.ExecuteUpdateAsync(p => p.SetProperty(x => x.DecidedAtUtc, DateTimeOffset.UtcNow));
        Assert.Empty((await new RangeProposalStore(_db).ListWaitingAsync()).Items);
        Assert.Equal(SaveCallStatus.Saved, (await SaveAsync(Review(Add(_summer)))).Status);
    }

    [Fact]
    public async Task Should_OfferWhatCanChange_When_TheRepReviewsAChain()
    {
        await SaveAsync(Review(Add(_christmas)));

        Assert.Equal(
            [
                new(_christmas, "Christmas", false, false, true, true),
                new(_everyday, "Everyday", false, true, false, false),
                new(_summer, "Summer", false, false, true, false)
            ],
            await _calls.ReadReviewedRangesAsync(_master, Colm));
        Assert.Empty((await _calls.ReadReviewedRangesAsync(_branch, Colm))!);
        Assert.Null(await _calls.ReadReviewedRangesAsync(_master, "rep-aoife"));
    }

    [Fact]
    public async Task Should_OnlyTakeChangesOff_When_TheCallIsCorrectedBeforeTheDecision()
    {
        int call = (await SaveAsync(Review(Add(_christmas), Remove(_everyday)))).CallId!.Value;
        CallCorrection keepOne = Correction(0, _christmas);

        Assert.Equal(CorrectCallStatus.AddsSomething, await CorrectAsync(call, Correction(0, _christmas, _summer)));
        Assert.Equal(CorrectCallStatus.NothingLeft, await CorrectAsync(call, Correction(0)));
        Assert.Equal(CorrectCallStatus.Corrected, await CorrectAsync(call, keepOne));
        Assert.Equal(CorrectCallStatus.Corrected, await CorrectAsync(call, keepOne));
        Assert.Equal(
            _christmas,
            Assert.Single((await _records.ReadCallAsync(_master, Colm, call))!.RangeReview!.Changes).RangeId);

        // Once decided, only the rest of the call can be corrected.
        await _db.RangeProposals.ExecuteUpdateAsync(p => p.SetProperty(x => x.DecidedAtUtc, DateTimeOffset.UtcNow));
        Assert.Equal(CorrectCallStatus.Changed, await CorrectAsync(call, Correction(1)));
        Assert.Equal(CorrectCallStatus.Corrected, await CorrectAsync(
            call, Correction(1, _christmas) with { Channel = CallChannel.Phone }));
    }

    [Fact]
    public async Task Should_WithdrawTheProposal_When_EveryChangeIsTakenOff()
    {
        int call = (await SaveAsync(Review(Add(_christmas)) with { PitchNotes = "Gifts" })).CallId!.Value;

        Assert.Equal(CorrectCallStatus.Corrected, await CorrectAsync(call, Correction(0) with { PitchNotes = "Gifts" }));

        Assert.False(await _db.RangeProposals.AnyAsync());
        Assert.False(await _db.Set<ProposedRangeChange>().AnyAsync());
        Assert.Null((await _records.ReadCallAsync(_master, Colm, call))!.RangeReview);
        Assert.Equal(SaveCallStatus.Saved, (await SaveAsync(Review(Add(_christmas)))).Status);
    }

    [Fact]
    public async Task Should_HideTheName_When_TheReaderMayNoLongerSeeTheRange()
    {
        int call = (await SaveAsync(Review(Add(_christmas)))).CallId!.Value;
        int group = await _db.RestrictionGroups.Select(g => g.Id).SingleAsync();
        await _db.CatalogItems.ExecuteUpdateAsync(item => item.SetProperty(i => i.RestrictionGroupId, group));

        Assert.Null(Assert.Single((await _records.ReadCallAsync(_master, Colm, call))!.RangeReview!.Changes).Name);
        Assert.Equal(
            "Christmas",
            Assert.Single(Assert.Single((await new RangeProposalStore(_db).ListWaitingAsync()).Items).Assign).Name);
    }

    private static RangeChange Add(int range) => new(range, RangeChangeKind.Assign);
    private static RangeChange Remove(int range) => new(range, RangeChangeKind.Remove);

    private static CallSubmission Review(params RangeChange[] changes) =>
        new(Guid.NewGuid(), CallChannel.InPerson, null, [], []) { RangeChanges = changes };

    private static CallCorrection Correction(int revision, params int[] ranges) =>
        new(revision, CallChannel.InPerson, null, []) { RangeIds = ranges };

    private Task<SaveCallResult> SaveAsync(CallSubmission call) => _calls.SaveAsync(_master, Colm, call);

    private Task<CorrectCallStatus> CorrectAsync(int call, CallCorrection correction) =>
        _corrections.CorrectAsync(_master, Colm, call, correction);

    private async Task AgreeAsync(int range)
    {
        _db.AgreedRanges.Add(new AgreedRange
        {
            MasterLocationId = _master, RangeId = range, AgreedAtUtc = DateTimeOffset.UtcNow
        });
        await _db.SaveChangesAsync();
    }

    private async Task<int> AddRangeAsync(string name, Guid product)
    {
        var range = new ProductRange
        {
            Name = name,
            NormalizedName = name.ToUpperInvariant(),
            Products = [new RangeProduct { ProductId = product }]
        };
        _db.ProductRanges.Add(range);
        await _db.SaveChangesAsync();
        return range.Id;
    }
}
