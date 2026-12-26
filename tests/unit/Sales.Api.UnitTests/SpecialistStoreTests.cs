using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class SpecialistStoreTests : IAsyncLifetime
{
    private static readonly StaffMember _colm = new("rep-colm", "Colm", null);
    private static readonly StaffMember _brian = new("rep-brian", "Brian", null);
    private static readonly ScopeGroupEntry _nothing = new(null, null, null, null, []);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 25, 9, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private GeographyStore _geography = null!;
    private CoverageStore _coverage = null!;
    private RepProductStore _products = null!;
    private RepLocationStore _locations = null!;
    private SpecialistStore _store = null!;
    private PlaceKey _leinster;
    private PlaceKey _wicklow;
    private PlaceKey _kildare;
    private int _large;
    private int _chain;
    private int _sunCo;
    private int _murphyRathdrum;
    private int _murphyNaas;
    private int _byrneRathdrum;

    // Colm owns Leinster. Murphy has a large shop in Rathdrum and one in Naas, and Byrne a large one in Rathdrum.
    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _geography = new GeographyStore(_db);
        var reps = new RepStore(_db);
        var customers = new CustomerStore(_db);
        _coverage = new CoverageStore(_db, _geography, reps, _clock);
        _products = new RepProductStore(_db, _clock);
        _locations = new RepLocationStore(
            _db,
            _coverage,
            new LocationPositionStore(_db, _coverage, _clock),
            new TemporaryClosureStore(_db, _coverage, _clock),
            _products,
            new ChainStore(_db, _coverage, _products, new BusinessCalendar(_clock)),
            new BusinessCalendar(_clock));
        _store = new SpecialistStore(_db, reps, _products, _clock);
        _leinster = new PlaceKey(CoverageLevel.Region, (await _geography.AddAsync("Leinster", null, null)).Place!.Id);
        _wicklow = await AddCountyAsync("Wicklow");
        _kildare = await AddCountyAsync("Kildare");
        int rathdrum = (await _geography.AddAsync("Rathdrum", _leinster.Id, _wicklow.Id)).Place!.Id;
        int naas = (await _geography.AddAsync("Naas", _leinster.Id, _kildare.Id)).Place!.Id;
        int murphy = (await customers.AddAsync("Murphy Group"))!.Id;
        int byrne = (await customers.AddAsync("Byrne"))!.Id;
        _murphyRathdrum = (await customers.AddLocationAsync(murphy, "Pharmacy", rathdrum)).Location!.Id;
        _murphyNaas = (await customers.AddLocationAsync(murphy, "Pharmacy", naas)).Location!.Id;
        _byrneRathdrum = (await customers.AddLocationAsync(byrne, "Corner shop", rathdrum)).Location!.Id;

        var large = new LocationProfile { Name = "Large pharmacy", NormalizedName = "LARGE PHARMACY" };
        var chain = new LocationProfile { Name = "Chain", NormalizedName = "CHAIN" };
        var sunCo = new Brand { Name = "SunCo", NormalizedName = "SUNCO" };
        _db.AddRange(large, chain, sunCo);
        await _db.SaveChangesAsync();
        (_large, _chain, _sunCo) = (large.Id, chain.Id, sunCo.Id);
        _db.LocationProfileLinks.AddRange(
            Link(_murphyRathdrum, _large), Link(_murphyRathdrum, _chain), Link(_byrneRathdrum, _large));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            _leinster, _colm, "manager", [new ExpectedMove(null, 3)]));

        async Task<PlaceKey> AddCountyAsync(string name) =>
            new(CoverageLevel.County, (await _geography.AddAsync(name, _leinster.Id, null)).Place!.Id);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_ReachWhatMatchesAllOfAGroupOrAnotherGroup_When_ScopesAreCompound()
    {
        await AssertReachesAsync([_nothing with { BrandId = _sunCo }], _murphyRathdrum, _murphyNaas, _byrneRathdrum);
        await AssertReachesAsync([_nothing with { Customer = " murphy group " }], _murphyRathdrum, _murphyNaas);
        await AssertReachesAsync([_nothing with { Area = _leinster }], _murphyRathdrum, _murphyNaas, _byrneRathdrum);
        await AssertReachesAsync([_nothing with { Area = _kildare }], _murphyNaas);
        await AssertReachesAsync([_nothing with { Town = "naas" }], _murphyNaas);
        await AssertReachesAsync([_nothing with { ProfileIds = [_large] }], _murphyRathdrum, _byrneRathdrum);
        await AssertReachesAsync([_nothing with { ProfileIds = [_large, _chain] }], _murphyRathdrum);
        await AssertReachesAsync([_nothing with { ProfileIds = [_large], Area = _kildare }]);
        await AssertReachesAsync(
            [new ScopeGroupEntry("Murphy Group", _wicklow, "Rathdrum", _sunCo, [_large])], _murphyRathdrum);
        await AssertReachesAsync(
            [_nothing with { Customer = "Byrne" }, _nothing with { Town = "Naas" }, _nothing with { Customer = "byrne" }],
            _byrneRathdrum, _murphyNaas);
    }

    [Fact]
    public async Task Should_FollowTheLocations_When_TheirProfilesOrTownsChange()
    {
        await AttachAsync(_nothing with { ProfileIds = [_chain], Area = _wicklow });
        Assert.Equal([_murphyRathdrum], await AssignedAsync());

        _db.LocationProfileLinks.Add(Link(_byrneRathdrum, _chain));
        await _db.SaveChangesAsync();
        Assert.Equal(new[] { _byrneRathdrum, _murphyRathdrum }.Order(), await AssignedAsync());

        await _db.Towns.Where(town => town.Name == "Rathdrum")
            .ExecuteUpdateAsync(town => town.SetProperty(t => t.CountyId, _kildare.Id));
        Assert.Empty(await AssignedAsync());
    }

    [Fact]
    public async Task Should_LetTheSpecialistWorkThereWithoutOwningIt_When_Attached()
    {
        Assert.Null(await _locations.FindAsync(_murphyRathdrum, _brian.Id));
        int id = await AttachAsync(_nothing with { BrandId = _sunCo, Area = _wicklow });
        await AddProductAsync("Suncream", _sunCo);

        RepLocation hub = (await _locations.FindAsync(_murphyRathdrum, _brian.Id))!;
        Assert.True(hub.IsAssigned);
        Assert.Equal(["SunCo"], hub.Specialist!.Brands.Select(brand => brand.Name));
        Assert.Equal(("Colm", false), (hub.Specialist.PrimaryRep, hub.Specialist.IsPrimaryRep));
        Assert.True((await _locations.SearchAsync(_brian.Id, "murphy", null))!.Items.Single().IsSpecialist);
        Assert.Equal(RepOwnership.Never, await _coverage.ReadOwnershipAsync(_murphyRathdrum, _brian.Id));
        Assert.Equal(0, await _coverage.OwnedBy(_brian.Id).CountAsync());
        Assert.Equal(3, await _coverage.OwnedBy(_colm.Id).CountAsync());
        Assert.Null((await _locations.FindAsync(_murphyRathdrum, _colm.Id))!.Specialist);
        Assert.False(await _coverage.IsAssignedAsync(_murphyNaas, _brian.Id));

        _clock.Advance(TimeSpan.FromDays(1));
        DateTimeOffset ended = _clock.GetUtcNow();
        Assert.Equal(ended, (await _store.EndAsync(id, "manager"))!.EndedAt);
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(ended, (await _store.EndAsync(id, "other"))!.EndedAt);
        Assert.Null(await _locations.FindAsync(_murphyRathdrum, _brian.Id));
        Assert.Empty(await _store.ListAsync());
        Assert.Empty(await _store.ListAtAsync(_murphyRathdrum));
        SpecialistDetails details = (await _store.FindAsync(id))!;
        Assert.Equal((0, ended), (details.Matching, details.Assignment.EndedAt));
        Assert.Null(await _store.EndAsync(999, "manager"));
        Assert.Null(await _store.FindAsync(999));
    }

    [Fact]
    public async Task Should_AddOnlyTheBrandsOfMatchingGroups_When_TheOrderPadIsRead()
    {
        var other = new Brand { Name = "OldCo", NormalizedName = "OLDCO" };
        _db.Brands.Add(other);
        await _db.SaveChangesAsync();
        Guid suncream = await AddProductAsync("Suncream", _sunCo);
        Guid spray = await AddProductAsync("Spray", other.Id);
        _db.AlternativeBrands.Add(new AlternativeBrand { ProductId = spray, BrandId = _sunCo });
        await _db.SaveChangesAsync();
        await AddProductAsync("Bandage", null);

        // The brand applies in Kildare only. The other group adds no products, and Rathdrum is matched by it alone.
        await AttachAsync(
            _nothing with { BrandId = _sunCo, Area = _kildare }, _nothing with { ProfileIds = [_large] });

        Assert.Equal([new RepBrand(_sunCo, "SunCo")], await _products.ReadSpecialistBrandsAsync(_brian.Id, _murphyNaas));
        Assert.Empty(await _products.ReadSpecialistBrandsAsync(_brian.Id, _murphyRathdrum));
        Assert.Empty(await _products.ReadSpecialistBrandsAsync(_colm.Id, _murphyNaas));
        Assert.Equal([], Assert.Single(await _store.ListAtAsync(_murphyRathdrum)).Brands);
        Assert.Equal(["SunCo"], Assert.Single(await _store.ListAtAsync(_murphyNaas)).Brands);
        Assert.Equal(
            [spray, suncream],
            (await _products.SearchAsync(_brian.Id, null, brandId: _sunCo)).Items.Select(item => item.Id));
    }

    [Fact]
    public async Task Should_HideRestrictedProductsAndTheirBrand_When_TheSpecialistHasNoPermission()
    {
        var group = new RestrictionGroup { Name = "Pharmacy only", NormalizedName = "PHARMACY ONLY" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        Guid codeine = await AddProductAsync("Codeine", _sunCo, group.Id);
        await AttachAsync(_nothing with { BrandId = _sunCo });

        Assert.Equal(0, await CountProductsAsync());
        Assert.Empty(await _products.ReadSpecialistBrandsAsync(_brian.Id, _murphyNaas));
        Assert.Empty((await _products.SearchAsync(_brian.Id, null, brandId: _sunCo)).Items);

        await new RestrictionPermissionStore(_db).GrantAsync(_brian.Id, group.Id);
        Assert.Equal(1, await CountProductsAsync());
        Assert.Equal(["SunCo"], (await _products.ReadSpecialistBrandsAsync(_brian.Id, _murphyNaas)).Select(b => b.Name));
        Assert.Equal(codeine, Assert.Single(
            (await _products.SearchAsync(_brian.Id, null, brandId: _sunCo)).Items).Id);

        async Task<int> CountProductsAsync() => (await _store.PreviewAsync(
            _brian.Id, (await _store.ResolveAsync([_nothing with { BrandId = _sunCo }])).Groups)).Products;
    }

    [Fact]
    public async Task Should_KeepOneAssignment_When_TheSameScopeIsSentAgain()
    {
        ScopeGroupEntry one = _nothing with { ProfileIds = [_chain, _large] }, other = _nothing with { Town = "Naas" };
        int id = await AttachAsync(one, other);

        Assert.Equal(id, await AttachAsync(other, one with { ProfileIds = [_large, _chain] }));
        Assert.NotEqual(id, await AttachAsync(one));
        await _store.EndAsync(id, "manager");
        Assert.NotEqual(id, await AttachAsync(one, other));
    }

    [Fact]
    public async Task Should_SayWhatIsWrong_When_AGroupCannotBeUsed()
    {
        Assert.Equal((0, "Customer", "Choose at least one condition."), await FindProblemAsync(_nothing));
        Assert.Equal(
            (0, "Customer", "No customer has this name. Did you mean: Murphy Group?"),
            await FindProblemAsync(_nothing with { Customer = "murphy" }));
        Assert.Equal(
            (0, "Customer", "No customer has this name. Enter the whole name."),
            await FindProblemAsync(_nothing with { Customer = "%" }));
        Assert.Equal(
            (0, "Town", "No town in Wicklow has this name. Enter the whole name."),
            await FindProblemAsync(_nothing with { Area = _wicklow, Town = "Naas" }));
        Assert.Equal("BrandId", (await FindProblemAsync(_nothing with { BrandId = 999 })).Field);
        Assert.Equal("ProfileIds", (await FindProblemAsync(_nothing with { ProfileIds = [_large, 999] })).Field);
        Assert.Equal(
            "Area", (await FindProblemAsync(_nothing with { Area = new PlaceKey(CoverageLevel.Town, 1) })).Field);

        await _geography.AddAsync("Rathdrum", _leinster.Id, _kildare.Id);
        Assert.Equal(
            (0, "Town", "Several towns have this name. Choose the County too: Wicklow, Leinster; Kildare, Leinster."),
            await FindProblemAsync(_nothing with { Town = "Rathdrum" }));
        Assert.Empty((await _store.ResolveAsync([_nothing with { Town = "Rathdrum", Area = _wicklow }])).Problems);

        async Task<(int, string Field, string)> FindProblemAsync(ScopeGroupEntry entry)
        {
            ScopeProblem problem = Assert.Single((await _store.ResolveAsync([entry])).Problems);
            return (problem.Group, problem.Field, problem.Message);
        }
    }

    [Fact]
    public async Task Should_KeepTheBrandAndTheTown_When_AScopeNamesThem()
    {
        int bray = (await _geography.AddAsync("Bray", _leinster.Id, _wicklow.Id)).Place!.Id;
        Assert.True((await _geography.FindTownAsync(bray))!.CanDelete);
        await AttachAsync(_nothing with { BrandId = _sunCo, Town = "Bray" });

        Assert.False((await _geography.FindTownAsync(bray))!.CanDelete);
        var lists = new ProductListStore(_db);
        Assert.Equal(
            DeleteListEntryStatus.InUse, (await lists.DeleteAsync(ProductListKind.Brands, _sunCo)).Status);

        // An archived brand keeps its specialists, but gets no new ones.
        await lists.SetArchivedAsync(ProductListKind.Brands, _sunCo, true);
        Assert.Equal("SunCo", Assert.Single(await _store.ListAsync()).Groups[0].Brand!.Name);
        Assert.Single((await _store.ResolveAsync([_nothing with { BrandId = _sunCo }])).Problems);
    }

    private static LocationProfileLink Link(int location, int profile) =>
        new() { LocationId = location, ProfileId = profile };

    /// <summary>Checks the preview against what the saved assignment reaches, because each has its own query.</summary>
    private async Task AssertReachesAsync(ScopeGroupEntry[] entries, params int[] expected)
    {
        (IReadOnlyList<ScopeGroup> groups, IReadOnlyList<ScopeProblem> problems) = await _store.ResolveAsync(entries);
        Assert.Empty(problems);
        Assert.Equal(expected.Length, (await _store.PreviewAsync(_brian.Id, groups)).Locations);

        int id = await _store.AssignAsync(_brian, groups, "manager");
        Assert.Equal(expected.Order(), await AssignedAsync());
        SpecialistDetails details = (await _store.FindAsync(id))!;
        Assert.Equal(expected.Length, details.Matching);
        Assert.Equal(expected.Order(), details.Locations.Select(item => item.Location.Id).Order());
        Assert.Equal(
            groups.Select(group => group.Key).Order(), details.Assignment.Groups.Select(group => group.Key).Order());
        await _store.EndAsync(id, "manager");
    }

    private async Task<int> AttachAsync(params ScopeGroupEntry[] entries)
    {
        (IReadOnlyList<ScopeGroup> groups, IReadOnlyList<ScopeProblem> problems) = await _store.ResolveAsync(entries);
        Assert.Empty(problems);
        return await _store.AssignAsync(_brian, groups, "manager");
    }

    private async Task<int[]> AssignedAsync()
    {
        int[] ids = await _coverage.AssignedTo(_brian.Id).Select(l => l.Id).ToArrayAsync();
        return [.. ids.Order()];
    }

    private async Task<Guid> AddProductAsync(string name, int? brandId, int? restrictionGroupId = null)
    {
        Guid id = (await new CatalogStore(_db, _clock).TryAddAsync(name.ToUpperInvariant(), name, 1m)).Item!.Id;
        await _db.CatalogItems.Where(item => item.Id == id).ExecuteUpdateAsync(item => item
            .SetProperty(i => i.PrimaryBrandId, brandId)
            .SetProperty(i => i.RestrictionGroupId, restrictionGroupId));
        return id;
    }
}
