using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class ChainStoreTests : OrderingTestBase
{
    private const string Colm = "rep-colm";
    private const string Aoife = "rep-aoife";
    private static readonly DateTimeOffset Now = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(Now);
    private CoverageStore _coverage = null!;
    private RepLocationStore _locations = null!;
    private int _town;
    private int _customer;
    private int _master;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        var geography = new GeographyStore(_db);
        _town = await geography.AddTownAsync("Rathdrum");
        _customer = (await new CustomerStore(_db).AddAsync("Murphy Group"))!.Id;
        _coverage = new CoverageStore(_db, geography, new RepStore(_db), _clock);
        var products = new RepProductStore(_db, _clock);
        var calendar = new BusinessCalendar(_clock);
        _locations = new RepLocationStore(
            _db,
            _coverage,
            new LocationPositionStore(_db, _coverage, _clock),
            new TemporaryClosureStore(_db, _coverage, _clock),
            products,
            new ChainStore(_db, _coverage, products, calendar),
            calendar);
        await new RepStore(_db).SaveAsync(new StaffMember(Colm, "Colm", null));
        await new RepStore(_db).SaveAsync(new StaffMember(Aoife, "Aoife", null));
        _master = await AddLocationAsync("Head office", null);
        await AssignAsync(_master, Colm);
    }

    [Fact]
    public async Task Should_ListEveryOpenBranchWithItsRep_When_BranchesBelongToDifferentReps()
    {
        int own = await AddLocationAsync("Arklow", _master);
        int other = await AddLocationAsync("Bray", _master);
        await AddLocationAsync("Carlow", _master);
        int closed = await AddLocationAsync("Dalkey", _master), reopened = await AddLocationAsync("Ennis", _master);
        await AddLocationAsync("Not a branch", null);
        await AssignAsync(own, Colm);
        await AssignAsync(other, Aoife);
        await AssignAsync(reopened, Colm);
        var closures = new PermanentClosureStore(_db, _clock);
        await closures.SetAsync(_customer, closed, true, "office");
        await closures.SetAsync(_customer, reopened, true, "office");
        await closures.SetAsync(_customer, reopened, false, "office");

        Chain chain = await ReadChainAsync();

        Assert.Equal(
            [
                ("Arklow", "Colm", true, true), ("Bray", "Aoife", false, false), ("Carlow", null, false, false),
                ("Ennis", "Colm", true, true)
            ],
            chain.Branches.Select(branch => (branch.Name, branch.RepName, branch.IsReaders, branch.CanOpen)));
        Assert.Equal(1, chain.ClosedBranches);

        // Seeing a branch in the list does not open it, and a branch is no Master Location.
        Assert.Null(await _locations.FindAsync(other, Colm));
        Assert.Null((await _locations.FindAsync(own, Colm))!.Chain);
    }

    [Fact]
    public async Task Should_FlagOnlyClosuresThatHaveNotEnded_When_BranchesCloseForAWhile()
    {
        DateOnly today = new(2026, 10, 1);
        await CloseAsync("Arklow", today.AddDays(-9), today.AddDays(-1));
        await CloseAsync("Bray", today.AddDays(-9), today);
        await CloseAsync("Carlow", today.AddDays(3), today.AddDays(5));

        Chain chain = await ReadChainAsync();

        Assert.Equal(today, chain.Today);
        Assert.Equal(
            [null, new ClosedDays(today.AddDays(-9), today), new ClosedDays(today.AddDays(3), today.AddDays(5))],
            chain.Branches.Select(branch => branch.Closure));

        async Task CloseAsync(string name, DateOnly from, DateOnly to)
        {
            _db.TemporaryClosures.Add(new TemporaryClosure
            {
                LocationId = await AddLocationAsync(name, _master),
                StartsOn = from,
                EndsOn = to,
                ChangedById = "office",
                ChangedAtUtc = Now
            });
            await _db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task Should_KeepTheChainFromAFormerOwner_When_TheMasterLocationIsReassigned()
    {
        await AddLocationAsync("Arklow", _master);
        Assert.NotNull((await _locations.FindAsync(_master, Colm))!.Chain);

        await AssignAsync(_master, Aoife);

        Assert.Null((await _locations.FindAsync(_master, Colm))!.Chain);
        Assert.NotNull((await _locations.FindAsync(_master, Aoife))!.Chain);
    }

    [Fact]
    public async Task Should_ListAgreedRangesOldestFirst_When_SomeAreRestrictedArchivedOrEmpty()
    {
        await AddLocationAsync("Arklow", _master);
        var catalog = new CatalogStore(_db, _clock);
        Guid open = (await catalog.TryAddAsync("PLA-1", "Plasters", 2m)).Item!.Id;
        var group = new RestrictionGroup { Name = "Medicines", NormalizedName = "MEDICINES" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        Guid restricted = (await catalog.TryAddAsync("MED-1", "Tablets", 2m)).Item!.Id;
        await _db.CatalogItems.Where(item => item.Id == restricted)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.RestrictionGroupId, group.Id));
        ProductRange christmas = Range("Christmas 2026", false, open);
        ProductRange everyday = Range("Everyday", true, open, restricted);
        ProductRange medicines = Range("Medicines", false, restricted);
        ProductRange empty = Range("New ideas", false);
        await _db.SaveChangesAsync();
        Agree(christmas, 9);
        Agree(everyday, 1);
        Agree(medicines, 2);
        Agree(empty, 10);
        await _db.SaveChangesAsync();

        Assert.Equal(
            [("Everyday", true, 1), ("Christmas 2026", false, 1), ("New ideas", false, 0)],
            (await ReadChainAsync()).AgreedRanges.Select(range => (range.Name, range.IsArchived, range.ProductCount)));

        await new RestrictionPermissionStore(_db).GrantAsync(Colm, group.Id);
        Assert.Equal(
            [("Everyday", 2), ("Medicines", 1), ("Christmas 2026", 1), ("New ideas", 0)],
            (await ReadChainAsync()).AgreedRanges.Select(range => (range.Name, range.ProductCount)));

        void Agree(ProductRange range, int month) => _db.AgreedRanges.Add(new AgreedRange
        {
            MasterLocationId = _master,
            RangeId = range.Id,
            AgreedAtUtc = new DateTimeOffset(2026, month, 1, 9, 0, 0, TimeSpan.Zero)
        });
    }

    [Fact]
    public async Task Should_ListOnlyProposalsThatWait_When_HeadOfficeDecidedOthers()
    {
        await AddLocationAsync("Arklow", _master);
        ProductRange everyday = Range("Everyday", false), summer = Range("Summer", false), gifts = Range("Gifts", false);
        await _db.SaveChangesAsync();
        Propose(Aoife, 3, null, (summer, RangeChangeKind.Assign));
        Propose(
            Colm, 1, null,
            (summer, RangeChangeKind.Assign), (everyday, RangeChangeKind.Remove), (gifts, RangeChangeKind.Assign));
        Propose(Colm, 2, Now, (gifts, RangeChangeKind.Assign));
        await _db.SaveChangesAsync();

        Assert.Collection(
            (await ReadChainAsync()).Proposals,
            first =>
            {
                Assert.Null(first.RepName);
                Assert.Equal(["Gifts", "Summer"], first.Assign);
                Assert.Equal(["Everyday"], first.Remove);
            },
            second =>
            {
                Assert.Equal("Aoife", second.RepName);
                Assert.Equal(["Summer"], second.Assign);
                Assert.Empty(second.Remove);
            });

        void Propose(
            string repId, int day, DateTimeOffset? decidedAt, params (ProductRange Range, RangeChangeKind Kind)[] changes) =>
            _db.RangeProposals.Add(new RangeProposal
            {
                CallId = 0,
                Call = new Call
                {
                    SubmissionId = Guid.NewGuid(),
                    LocationId = _master,
                    RepId = repId,
                    Channel = CallChannel.InPerson,
                    CapturedAtUtc = new DateTimeOffset(2026, 9, day, 9, 0, 0, TimeSpan.Zero)
                },
                DecidedAtUtc = decidedAt,
                Changes =
                [
                    .. changes.Select(change => new ProposedRangeChange { RangeId = change.Range.Id, Kind = change.Kind })
                ]
            });
    }

    [Fact]
    public async Task Should_KeepTheChainsApart_When_SeveralAreReadAtOnce()
    {
        int other = await AddLocationAsync("Other head office", null);
        int[] masters = [_master, other];
        ProductRange everyday = Range("Everyday", false), summer = Range("Summer", false);
        await _db.SaveChangesAsync();
        var products = new RepProductStore(_db, _clock);
        var chains = new ChainStore(_db, _coverage, products, new BusinessCalendar(_clock));
        foreach ((int master, ProductRange agreed, ProductRange proposed) in
                 new[] { (_master, everyday, summer), (other, summer, everyday) })
        {
            int branch = await AddLocationAsync($"Branch of {master}", master);
            _db.AgreedRanges.Add(new AgreedRange { MasterLocationId = master, RangeId = agreed.Id, AgreedAtUtc = Now });
            _db.RangeProposals.Add(new RangeProposal
            {
                CallId = 0,
                Call = new Call
                {
                    SubmissionId = Guid.NewGuid(), LocationId = master, RepId = Colm, Channel = CallChannel.Phone, CapturedAtUtc = Now
                },
                Changes = [new ProposedRangeChange { RangeId = proposed.Id, Kind = RangeChangeKind.Assign }]
            });
            foreach (LocationOrderState state in new[] { LocationOrderState.Draft, LocationOrderState.Accepted })
                _db.LocationOrders.Add(new LocationOrder
                {
                    SubmissionId = Guid.NewGuid(), LocationId = branch, RepId = Colm, OrderedById = master, State = state,
                    CapturedAtUtc = Now
                });
        }
        await _db.SaveChangesAsync();

        var agreedOf = await chains.ReadAgreedByMasterAsync(masters, Colm, TestContext.Current.CancellationToken);
        var proposalsOf = await chains.ReadProposalsByMasterAsync(masters, Colm, TestContext.Current.CancellationToken);
        var ordersOf = await chains.ReadOrdersByMasterAsync(masters, Colm, TestContext.Current.CancellationToken);

        Assert.Equal(["Everyday", "Summer"], masters.Select(master => Assert.Single(agreedOf[master]).Name));
        Assert.Equal(["Summer", "Everyday"], masters.Select(master => Assert.Single(Assert.Single(proposalsOf[master]).Assign)));
        Assert.Equal(
            masters.Select(master => ($"Branch of {master}", LocationOrderState.Draft)),
            masters.Select(master => Assert.Single(ordersOf[master])).Select(row => (row.Branch, row.Order.State)));
    }

    private async Task<Chain> ReadChainAsync() => (await _locations.FindAsync(_master, Colm))!.Chain!;

    private ProductRange Range(string name, bool isArchived, params Guid[] products)
    {
        var range = new ProductRange
        {
            Name = name,
            NormalizedName = name.ToUpperInvariant(),
            IsArchived = isArchived,
            Products = [.. products.Select(product => new RangeProduct { ProductId = product })]
        };
        _db.ProductRanges.Add(range);
        return range;
    }

    private async Task<int> AddLocationAsync(string name, int? masterId)
    {
        int id = (await new CustomerStore(_db).AddLocationAsync(_customer, name, _town)).Location!.Id;
        if (masterId is not null)
            Assert.Equal(SetLocationSetupStatus.Saved, await new LocationSetupStore(_db).SetAsync(
                _customer, id, new LocationSetup(null, [], masterId), new LocationSetup(null, [], null)));
        return id;
    }

    private async Task AssignAsync(int location, string repId)
    {
        _clock.Advance(TimeSpan.FromMinutes(1));
        var place = new PlaceKey(CoverageLevel.Location, location);
        await _coverage.AssignFromPreviewAsync(place, new StaffMember(repId, repId == Colm ? "Colm" : "Aoife", null));
    }
}
