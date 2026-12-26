using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using Sales.Platform.IntegrationTests;
using Sales.Web.Services;

namespace Sales.Api.UnitTests;

public sealed class MultiBranchOrderStoreTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";
    private const string Aoife = "rep-aoife";

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CoverageStore _coverage = null!;
    private MultiBranchOrderStore _store = null!;
    private int _customer;
    private int _town;
    private int _master;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        _town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        _customer = (await new CustomerStore(_db).AddAsync("Murphy Group"))!.Id;
        _coverage = new CoverageStore(_db, geography, new RepStore(_db), _clock);
        _store = CreateStore(_db);
        await new RepStore(_db).SaveAsync(new StaffMember(Colm, "Colm", null));
        await new RepStore(_db).SaveAsync(new StaffMember(Aoife, "Aoife", null));
        _master = await AddLocationAsync("Head office", null);
        await AssignAsync(_master, Colm);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_KeepBranchesAndQuantities_When_TheRepOrdersForBranchesOfOthers()
    {
        int arklow = await AddLocationAsync("Arklow", _master), bray = await AddLocationAsync("Bray", _master);
        int carlow = await AddLocationAsync("Carlow", _master);
        await AssignAsync(bray, Aoife);
        Guid balm = await AddProductAsync("Balm");

        OpenMultiBranchOrder before = await ReadAsync();
        Assert.False(before.IsStarted);
        Assert.Equal([arklow, bray, carlow], before.Branches.Select(branch => branch.Id));
        Assert.Empty(before.ChosenIds);

        Assert.Equal(MultiBranchStatus.Closed, await SetAsync(balm, 24m));
        Assert.Equal(MultiBranchStatus.Done, await ChooseAsync(arklow, bray, carlow));
        Assert.Equal(MultiBranchStatus.Done, await SetAsync(balm, 24m, (bray, 12m), (carlow, 0m)));
        AssertLine(24m, (bray, 12m), (carlow, 0m));

        // The adjusted branches keep their own quantity when the one for all changes, also while the two are equal.
        Assert.Equal(MultiBranchStatus.Done, await SetAsync(balm, 12m, (bray, 12m)));
        AssertLine(12m, (bray, 12m));

        // Taking a branch off forgets its quantity, so that it starts like the others when it comes back.
        await ChooseAsync(arklow, carlow);
        await ChooseAsync(arklow, bray, carlow);
        AssertLine(12m);

        // Nobody else sees it, not even another rep of the chain.
        await AssignAsync(_master, Aoife);
        Assert.Equal(MultiBranchStatus.NotFound, (await _store.ReadAsync(_master, Colm)).Status);
        Assert.False((await _store.ReadAsync(_master, Aoife)).Order!.IsStarted);
        await AssignAsync(_master, Colm);
        Assert.True((await ReadAsync()).IsStarted);

        Assert.Equal(MultiBranchStatus.Done, await _store.RemoveLineAsync(_master, Colm, balm));
        Assert.Empty((await ReadAsync()).Lines);
        await SetAsync(balm, 1m, (bray, 2m));
        await _store.DeleteAsync(_master, Colm);
        Assert.False((await ReadAsync()).IsStarted);
        Assert.False(await _db.Set<MultiBranchOrderAdjustment>().AnyAsync());

        void AssertLine(decimal quantity, params (int, decimal)[] adjustments)
        {
            MultiBranchLine line = Assert.Single(ReadAsync().GetAwaiter().GetResult().Lines);
            Assert.Equal(quantity, line.Quantity);
            Assert.Equal(adjustments, line.Adjustments.Select(a => (a.BranchId, a.Quantity)).Order());
        }
    }

    [Fact]
    public async Task Should_LeaveBranchesOut_When_TheyCloseForGoodOrLeaveTheChain()
    {
        int arklow = await AddLocationAsync("Arklow", _master), bray = await AddLocationAsync("Bray", _master);
        int carlow = await AddLocationAsync("Carlow", _master), other = await AddLocationAsync("Not a branch", null);
        Guid balm = await AddProductAsync("Balm");
        await ChooseAsync(arklow, bray, carlow);
        await SetAsync(balm, 5m, (bray, 2m));
        var closures = new PermanentClosureStore(_db, _clock);
        await closures.SetAsync(_customer, bray, true, "office");
        await _db.Locations.Where(l => l.Id == carlow)
            .ExecuteUpdateAsync(l => l.SetProperty(x => x.MasterLocationId, (int?)null));

        OpenMultiBranchOrder order = await ReadAsync();
        Assert.Equal([arklow], order.ChosenIds);
        Assert.Equal((2, 1), (order.Dropped, order.ClosedBranches));
        Assert.Empty(Assert.Single(order.Lines).Adjustments);

        Assert.Equal(MultiBranchStatus.BranchesChanged, await SetAsync(balm, 5m, (bray, 2m)));
        Assert.Equal(MultiBranchStatus.BranchesChanged, await ChooseAsync(arklow, bray));
        Assert.Equal(MultiBranchStatus.BranchesChanged, await ChooseAsync(arklow, other));
        Assert.Equal(MultiBranchStatus.Done, await ChooseAsync(arklow));
        Assert.Equal(0, (await ReadAsync()).Dropped);

        await closures.SetAsync(_customer, _master, true, "office");
        Assert.Equal(MultiBranchStatus.Closed, (await _store.ReadAsync(_master, Colm)).Status);
        Assert.Equal(MultiBranchStatus.Closed, await SetAsync(balm, 6m));

        // A location without branches has no such order.
        await AssignAsync(other, Colm);
        Assert.Equal(MultiBranchStatus.NotFound, (await _store.ReadAsync(other, Colm)).Status);
    }

    [Fact]
    public async Task Should_RefuseQuantitiesAndProducts_When_TheyCannotBeOrdered()
    {
        int arklow = await AddLocationAsync("Arklow", _master), bray = await AddLocationAsync("Bray", _master);
        Guid balm = await AddProductAsync("Balm"), oil = await AddProductAsync("Oil");
        await ChooseAsync(arklow, bray);

        Assert.Equal(MultiBranchStatus.QuantityNotAllowed, await SetAsync(balm, 0m));
        Assert.Equal(MultiBranchStatus.QuantityNotAllowed, await SetAsync(balm, 5m, (arklow, 0m), (bray, 0m)));
        Assert.Equal(MultiBranchStatus.QuantityNotAllowed, await SetAsync(balm, 1.5m));
        Assert.Equal(MultiBranchStatus.QuantityNotAllowed, await SetAsync(balm, 5m, (bray, -1m)));
        Assert.Equal(MultiBranchStatus.Done, await SetAsync(balm, 0m, (bray, 3m)));
        Assert.Equal(MultiBranchStatus.Done, await SetAsync(oil, 3m));

        await _db.CatalogItems.Where(item => item.Id == oil).ExecuteUpdateAsync(item => item
            .SetProperty(i => i.Unit, UnitOfMeasure.Litre)
            .SetProperty(i => i.MinimumQuantity, 1m).SetProperty(i => i.QuantityStep, 0.5m));
        Assert.Equal([false, true], (await ReadAsync()).Lines.Select(line => line.NeedsNewQuantity));
        Assert.Equal(MultiBranchStatus.QuantityNotAllowed, await SetAsync(oil, 3m));
        Assert.Equal(MultiBranchStatus.Done, await _store.SetLineAsync(
            _master, Colm, oil, 2.5m, UnitOfMeasure.Litre, [new BranchQuantity(bray, 0m)]));
        Assert.All((await ReadAsync()).Lines, line => Assert.False(line.NeedsNewQuantity));

        var group = new RestrictionGroup { Name = "Medicines", NormalizedName = "MEDICINES" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        await _db.CatalogItems.Where(item => item.Id == balm)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.RestrictionGroupId, group.Id));
        Assert.Equal(MultiBranchStatus.ProductUnavailable, await SetAsync(balm, 5m));
        Assert.Null(Assert.Single((await ReadAsync()).Lines, line => line.ProductId == balm).Product);
        Assert.Equal(MultiBranchStatus.Done, await _store.RemoveLineAsync(_master, Colm, balm));
    }

    [Fact]
    public async Task Should_KeepBothChanges_When_AnotherRequestSavesFirst()
    {
        int arklow = await AddLocationAsync("Arklow", _master);
        Guid balm = await AddProductAsync("Balm"), oil = await AddProductAsync("Oil");
        bool isFirst = true;
        await using OrderingDbContext slow = _database.CreateContext(new BeforeSaveInterceptor(async () =>
        {
            if (!isFirst)
                return;
            isFirst = false;
            await using OrderingDbContext fast = _database.CreateContext();
            Assert.Equal(MultiBranchStatus.Done, await CreateStore(fast).SetBranchesAsync(_master, Colm, [arklow]));
            Assert.Equal(MultiBranchStatus.Done, await CreateStore(fast).SetLineAsync(
                _master, Colm, oil, 2m, UnitOfMeasure.Each, []));
        }));

        Assert.Equal(MultiBranchStatus.Done, await CreateStore(slow).SetBranchesAsync(_master, Colm, [arklow]));
        Assert.Equal(MultiBranchStatus.Done, await SetAsync(balm, 1m));

        Assert.Equal(["Balm", "Oil"], (await ReadAsync()).Lines.Select(line => line.Product!.Name));
        Assert.Equal(1, await _db.MultiBranchOrders.CountAsync());
    }

    [Fact]
    public async Task Should_MakeOneDraftForEachBranch_When_TheSplitIsSaved()
    {
        int arklow = await AddLocationAsync("Arklow", _master), bray = await AddLocationAsync("Bray", _master);
        int carlow = await AddLocationAsync("Carlow", _master);
        await AssignAsync(bray, Aoife);
        Guid balm = await AddProductAsync("Balm"), oil = await AddProductAsync("Oil");
        await ChooseAsync(arklow, bray, carlow);
        await SetAsync(balm, 24m, (bray, 12m), (carlow, 0m));
        await SetAsync(oil, 0m, (arklow, 3m));
        ReviewedSplit reviewed = await ReviewAsync();

        // The second copy finds what the first one made, also when the rep has started another order since.
        Assert.Equal((MultiBranchStatus.Done, 2), await _store.SplitAsync(_master, Colm, reviewed));
        Assert.Equal((MultiBranchStatus.Done, 2), await _store.SplitAsync(_master, Colm, reviewed));
        await ChooseAsync(arklow);
        Assert.Equal((MultiBranchStatus.Done, 2), await _store.SplitAsync(_master, Colm, reviewed));
        Assert.True((await ReadAsync()).IsStarted);

        LocationOrder[] drafts = await _db.LocationOrders.AsNoTracking().Include(o => o.Lines)
            .OrderBy(o => o.LocationId).ToArrayAsync();
        Assert.Equal([arklow, bray], drafts.Select(draft => draft.LocationId));
        Assert.All(drafts, draft => Assert.Equal(
            (LocationOrderState.Draft, _master, Colm, _clock.GetUtcNow()),
            (draft.State, draft.OrderedById!.Value, draft.RepId, draft.CapturedAtUtc)));
        Assert.Equal(
            new[] { (balm, 24m), (oil, 3m) }.Order(),
            drafts[0].Lines.Select(line => (line.ProductId, line.Quantity)).Order());
        Assert.Equal([(balm, 12m)], drafts[1].Lines.Select(line => (line.ProductId, line.Quantity)));
    }

    [Fact]
    public async Task Should_MakeNoDrafts_When_TheOrderIsNotAsReviewedOrNotReady()
    {
        int arklow = await AddLocationAsync("Arklow", _master), bray = await AddLocationAsync("Bray", _master);
        Guid balm = await AddProductAsync("Balm");
        await ChooseAsync(arklow, bray);
        Assert.Equal(MultiBranchStatus.NotReady, await SplitAsync(await ReviewAsync()));
        await SetAsync(balm, 0m, (bray, 5m));
        ReviewedSplit reviewed = await ReviewAsync();

        Assert.Equal(MultiBranchStatus.Changed, await SplitAsync(reviewed with { Revision = reviewed.Revision - 1 }));
        Assert.Equal(MultiBranchStatus.Closed, await SplitAsync(reviewed with { Id = reviewed.Id + 1 }));
        await _db.CatalogItems.ExecuteUpdateAsync(item => item.SetProperty(i => i.QuantityStep, 2m)
            .SetProperty(i => i.MinimumQuantity, 2m).SetProperty(i => i.Unit, UnitOfMeasure.Litre));
        Assert.Equal(MultiBranchStatus.NotReady, await SplitAsync(reviewed));
        await _db.CatalogItems.ExecuteUpdateAsync(item => item.SetProperty(i => i.QuantityStep, 1m)
            .SetProperty(i => i.MinimumQuantity, 1m).SetProperty(i => i.Unit, UnitOfMeasure.Each));

        // The only branch that gets something closes, which the rep has to see before anything is saved.
        await new PermanentClosureStore(_db, _clock).SetAsync(_customer, bray, true, "office");
        Assert.Equal(MultiBranchStatus.Changed, await SplitAsync(reviewed));
        Assert.Equal(MultiBranchStatus.NotReady, await SplitAsync(await ReviewAsync()));

        Assert.False(await _db.LocationOrders.AnyAsync());
        Assert.True((await ReadAsync()).IsStarted);
        await AssignAsync(_master, Aoife);
        Assert.Equal(MultiBranchStatus.NotFound, await SplitAsync(reviewed));

        async Task<MultiBranchStatus> SplitAsync(ReviewedSplit split) =>
            (await _store.SplitAsync(_master, Colm, split)).Status;
    }

    [Fact]
    public async Task Should_LetTheRepOfTheMasterFinishTheDraft_When_TheBranchIsSomeoneElses()
    {
        int bray = await AddLocationAsync("Bray", _master);
        await AssignAsync(bray, Aoife);
        Guid balm = await AddProductAsync("Balm");
        await ChooseAsync(bray);
        await SetAsync(balm, 5m);
        await _store.SplitAsync(_master, Colm, await ReviewAsync());
        int id = (await _db.LocationOrders.SingleAsync()).Id;
        _db.ChangeTracker.Clear();
        var orders = new DraftOrderStore(
            _db, _coverage, new RepProductStore(_db, _clock), TestCutOff.At(17, _clock), _clock);
        var more = new OrderEntry(balm, 6m, UnitOfMeasure.Each);

        await AssertDraftAsync(canEdit: true, canOpenMaster: true);
        Assert.Equal(DraftOrderStatus.Done, (await orders.SetLineAsync(bray, Colm, id, more)).Status);

        // That is only for this order. Another one there, and the branch's own rep, follow the usual rules.
        Assert.Equal(DraftOrderStatus.Closed, (await orders.ReadAsync(bray, Colm, null)).Status);
        Assert.Equal(DraftOrderStatus.Closed, (await orders.StartAsync(bray, Colm, Guid.NewGuid(), more)).Status);
        Assert.Equal(DraftOrderStatus.NotFound, (await orders.ReadAsync(bray, Aoife, id)).Status);

        // It ends when the branch leaves the chain, closes, or the rep loses the Master Location.
        await SetMasterAsync(null);
        await AssertDraftAsync(canEdit: false, canOpenMaster: true);
        Assert.Equal(DraftOrderStatus.Closed, (await orders.SetLineAsync(bray, Colm, id, more)).Status);
        await SetMasterAsync(_master);
        var closures = new PermanentClosureStore(_db, _clock);
        await closures.SetAsync(_customer, bray, true, "office");
        await AssertDraftAsync(canEdit: false, canOpenMaster: true);
        await closures.SetAsync(_customer, bray, false, "office");
        await AssignAsync(_master, Aoife);
        await AssertDraftAsync(canEdit: false, canOpenMaster: false);
        await AssignAsync(_master, Colm);

        Assert.Equal(DraftOrderStatus.Done, (await orders.SubmitAsync(
            bray, Colm, id, [new ReviewedLine(balm, 6m, 2m)])).Status);
        DraftOrder pending = (await orders.ReadAsync(bray, Colm, id)).Order!;
        Assert.Equal((LocationOrderState.Pending, true), (pending.State, pending.CanEdit));

        Task SetMasterAsync(int? master) => _db.Locations.Where(l => l.Id == bray)
            .ExecuteUpdateAsync(l => l.SetProperty(x => x.MasterLocationId, master));

        async Task AssertDraftAsync(bool canEdit, bool canOpenMaster)
        {
            DraftOrder draft = (await orders.ReadAsync(bray, Colm, id)).Order!;
            Assert.Equal(canEdit, draft.CanEdit);
            Assert.Equal(new OrderingMaster(_master, "Head office", "Rathdrum", canOpenMaster), draft.OrderedBy);
        }
    }

    [Theory]
    [InlineData(24, "Each", "24 × 3 branches")]
    [InlineData(24, "Each", "24 × 2 branches, 1 adjusted", null, 12.0)]
    [InlineData(24, "Each", "24 × 3 branches", null, 24.0)]
    [InlineData(24, "Each", "24 × 1 branch, 2 adjusted", null, 12.0, 0.0)]
    [InlineData(24, "Each", "3 branches, all adjusted", 1.0, 2.0, 3.0)]
    [InlineData(0, "Each", "Only for 1 branch", null, 6.0)]
    [InlineData(2.5, "Kilogram", "2.5 kg × 2 branches, 1 adjusted", null, 3.0)]
    public void Should_SummarizeOneProduct_When_BranchesGetDifferentQuantities(
        double forAll, string unit, string expected, params double?[] own)
    {
        MultiBranchLineDto line = Line((decimal)forAll, unit, own);
        Assert.Equal(expected, Describe(line).Summarize(line));
    }

    [Fact]
    public void Should_AddUpEachUnitByItself_When_ProductsAreSoldDifferently()
    {
        MultiBranchOrderDto order = Describe(
            Line(2.5m, "Kilogram", null, 0.0), Line(1m, "Each", null, 12.0, 0.0), Line(100m, "Each", 0.0, null, 0.0));

        Assert.Equal("3 products, 113 units and 5 kg", order.TotalText);
        Assert.Equal("2 lines, 1 unit and 2.5 kg", order.DescribeSplit(1));
        Assert.Equal("2 lines, 112 units", order.DescribeSplit(2));
        Assert.Equal("1 line, 2.5 kg", order.DescribeSplit(3));
        Assert.Equal("No order", Describe(Line(1m, "Each", 0.0)).DescribeSplit(1));
    }

    // Own has the quantity of branches 1, 2 and 3, or null for one that gets what every branch gets.
    private static MultiBranchLineDto Line(decimal forAll, string unit, params double?[] own) => new(
        Guid.NewGuid(), null, forAll, unit,
        [
            .. own.Select((quantity, i) => (Branch: i + 1, Quantity: quantity)).Where(o => o.Quantity is not null)
                .Select(o => new BranchQuantityDto(o.Branch, (decimal)o.Quantity!.Value))
        ],
        false);

    private static MultiBranchOrderDto Describe(params MultiBranchLineDto[] lines) =>
        new(1, 1, null!, default, true, [], 0, [1, 2, 3], 0, lines);

    private MultiBranchOrderStore CreateStore(OrderingDbContext db)
    {
        var calendar = new BusinessCalendar(_clock);
        var products = new RepProductStore(db, _clock);
        var coverage = new CoverageStore(db, new GeographyStore(db), new RepStore(db), _clock);
        return new MultiBranchOrderStore(
            db, coverage, new ChainStore(db, coverage, products, calendar), products, calendar, _clock);
    }

    private async Task<OpenMultiBranchOrder> ReadAsync()
    {
        (MultiBranchStatus status, OpenMultiBranchOrder? order) = await _store.ReadAsync(_master, Colm);
        Assert.Equal(MultiBranchStatus.Done, status);
        return order!;
    }

    private async Task<ReviewedSplit> ReviewAsync()
    {
        OpenMultiBranchOrder order = await ReadAsync();
        return new ReviewedSplit(order.Id!.Value, order.Revision, order.ChosenIds);
    }

    private Task<MultiBranchStatus> ChooseAsync(params int[] branches) =>
        _store.SetBranchesAsync(_master, Colm, branches);

    private Task<MultiBranchStatus> SetAsync(
        Guid product, decimal quantity, params (int Branch, decimal Quantity)[] adjustments) =>
        _store.SetLineAsync(_master, Colm, product, quantity, UnitOfMeasure.Each,
            [.. adjustments.Select(a => new BranchQuantity(a.Branch, a.Quantity))]);

    private async Task<Guid> AddProductAsync(string name) =>
        (await new CatalogStore(_db, _clock).TryAddAsync(name.ToUpperInvariant(), name, 2m)).Item!.Id;

    private async Task<int> AddLocationAsync(string name, int? master)
    {
        int location = (await new CustomerStore(_db).AddLocationAsync(_customer, name, _town)).Location!.Id;
        if (master is not null)
            Assert.Equal(SetLocationSetupStatus.Saved, await new LocationSetupStore(_db).SetAsync(
                _customer, location, new LocationSetup(null, [], master), new LocationSetup(null, [], null)));
        return location;
    }

    private async Task AssignAsync(int location, string rep)
    {
        var place = new PlaceKey(CoverageLevel.Location, location);
        AssignmentImpact impact = (await _coverage.PreviewAsync(place, rep))!;
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            place, new StaffMember(rep, rep, null), "manager",
            [.. impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count))]));
    }
}
