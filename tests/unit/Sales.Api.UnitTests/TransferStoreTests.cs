using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.UnitTests;

public sealed class TransferStoreTests : IAsyncLifetime
{
    private static readonly StaffMember _colm = new("rep-colm", "Colm", null);
    private static readonly StaffMember _aoife = new("rep-aoife", "Aoife", null);
    private static readonly StaffMember _brian = new("rep-brian", "Brian", null);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 25, 9, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CoverageStore _coverage = null!;
    private TransferStore _store = null!;
    private PlaceKey _leinster;
    private PlaceKey _wicklow;
    private PlaceKey _kildare;
    private PlaceKey _rathdrum;
    private PlaceKey _arklow;
    private PlaceKey _naas;
    private PlaceKey[] _rathdrumShops = [];
    private int _customerId;

    // Leinster has Wicklow, with Rathdrum (3 locations) and Arklow (2), and Kildare, with Naas (1).
    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _coverage = new CoverageStore(_db, new GeographyStore(_db), new RepStore(_db), _clock);
        _store = new TransferStore(_db, _coverage, new RepStore(_db), _clock);
        _leinster = await AddAsync(CoverageLevel.Region, "Leinster");
        _wicklow = await AddAsync(CoverageLevel.County, "Wicklow", _leinster.Id);
        _kildare = await AddAsync(CoverageLevel.County, "Kildare", _leinster.Id);
        _rathdrum = await AddAsync(CoverageLevel.Town, "Rathdrum", _leinster.Id, _wicklow.Id);
        _arklow = await AddAsync(CoverageLevel.Town, "Arklow", _leinster.Id, _wicklow.Id);
        _naas = await AddAsync(CoverageLevel.Town, "Naas", _leinster.Id, _kildare.Id);
        _customerId = (await new CustomerStore(_db).AddAsync("Murphy Group"))!.Id;
        _rathdrumShops = [await AddShopAsync(_rathdrum), await AddShopAsync(_rathdrum), await AddShopAsync(_rathdrum)];
        await AddShopAsync(_arklow);
        await AddShopAsync(_arklow);
        await AddShopAsync(_naas);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_MoveOnlyTheTickedTown_When_ItsCountyIsExpanded()
    {
        await AssignAsync(_wicklow, _colm);

        HeldArea wicklow = Assert.Single(await _store.ListAreasAsync(_colm.Id));
        Assert.Equal((_wicklow, "Leinster", 5), (wicklow.Place, wicklow.Within, wicklow.Locations));
        Assert.Equal([(_arklow, 2), (_rathdrum, 3)], wicklow.Parts.Select(town => (town.Place, town.Locations)));

        TransferImpact impact = await TransferAsync(_rathdrum);

        Assert.Equal((3, 2), (impact.Locations, impact.Kept));
        Assert.Equal("Aoife via Rathdrum", await OwnerAsync(_rathdrumShops[0]));
        Assert.Equal("Colm via Wicklow", await OwnerAsync(_arklow));
        HeldArea after = Assert.Single(await _store.ListAreasAsync(_colm.Id));
        Assert.Equal(2, after.Locations);
        Assert.Equal([null, "Aoife"], after.Parts.Select(town => town.HeldBy));
    }

    [Fact]
    public async Task Should_MoveTheRegion_When_TheLastOfItsCountiesGoes()
    {
        await AssignAsync(_leinster, _colm);

        TransferImpact first = await TransferAsync(_wicklow);
        Assert.Empty(first.Regions);
        Assert.Equal("Colm via Leinster", await OwnerAsync(_leinster));
        Assert.Equal("Colm via Leinster", await OwnerAsync(_naas));

        TransferImpact last = await TransferAsync(_kildare);
        Assert.Equal([new FollowingRegion(_leinster.Id, "Leinster")], last.Regions);
        Assert.Equal((1, 0), (last.Locations, last.Kept));
        Assert.Equal("Aoife via Leinster", await OwnerAsync(_leinster));
        Assert.Equal("Aoife via Leinster", await OwnerAsync(_naas));
        Assert.Empty(await _store.ListAreasAsync(_colm.Id));
        Assert.DoesNotContain(await _store.ListHoldersAsync(), rep => rep.Id == _colm.Id);
    }

    [Fact]
    public async Task Should_AssignOnlyTheRegion_When_AllItsCountiesGoAtOnce()
    {
        await AssignAsync(_leinster, _colm);

        TransferImpact impact = await TransferAsync(_wicklow, _kildare);

        Assert.Equal(6, impact.Locations);
        Assert.Equal([_wicklow, _kildare], impact.Areas.Select(area => area.Place).OrderBy(place => place.Id));
        TerritoryAssignment current = await _db.TerritoryAssignments.AsNoTracking().SingleAsync(a => a.EndedAtUtc == null);
        Assert.Equal((_leinster.Id, _aoife.Id), (current.RegionId, current.RepId));
    }

    [Fact]
    public async Task Should_KeepTheRegion_When_OnlyTownsGoOrACountyIsLeft()
    {
        await AssignAsync(_leinster, _colm);
        await AssignAsync(_kildare, _brian);

        TransferImpact towns = await TransferAsync(_rathdrum, _arklow);

        Assert.Empty(towns.Regions);
        Assert.Equal("Colm via Leinster", await OwnerAsync(_wicklow));

        // Kildare went to Brian earlier, so Wicklow is the last one, although nobody's location depends on the region.
        TransferImpact county = await TransferAsync(_wicklow);
        Assert.Equal(0, county.Locations);
        Assert.Equal("Leinster", Assert.Single(county.Regions).Name);
        Assert.Equal("Aoife via Leinster", await OwnerAsync(_wicklow));
        Assert.Equal("Brian via Kildare", await OwnerAsync(_naas));
    }

    [Fact]
    public async Task Should_TakeOnlyWhatTheRepOwns_When_TheAreaIsPartlyAssigned()
    {
        await AssignAsync(_leinster, _colm);
        await AssignAsync(_rathdrum, _brian);
        await AssignAsync(_rathdrumShops[0], _colm);
        await AssignAsync(_arklow, _colm);
        await AssignAsync(_kildare, _brian);
        await AssignAsync(_naas, _colm);

        // Naas and the shop are in places that Brian holds, so they are listed by themselves.
        IReadOnlyList<HeldArea> areas = await _store.ListAreasAsync(_colm.Id);
        Assert.Equal([_leinster, _naas, _rathdrumShops[0]], areas.Select(area => area.Place));
        Assert.Equal([4, 1, 1], areas.Select(area => area.Locations));
        Assert.Equal("Brian", areas[0].Parts.Single(county => county.Place == _kildare).HeldBy);

        TransferImpact impact = await TransferAsync(_leinster);

        Assert.Equal((4, 0), (impact.Locations, impact.Kept));
        Assert.Equal("Aoife via Leinster", await OwnerAsync(_wicklow));
        Assert.Equal("Aoife via Arklow", await OwnerAsync(_arklow));
        Assert.Equal("Aoife via Naas", await OwnerAsync(_naas));
        Assert.Equal("Aoife via Shop", await OwnerAsync(_rathdrumShops[0]));
        Assert.Equal("Brian via Rathdrum", await OwnerAsync(_rathdrumShops[1]));
        Assert.Equal("Brian via Kildare", await OwnerAsync(_kildare));
    }

    [Fact]
    public async Task Should_CountEachLocationOnce_When_TickedAreasOverlap()
    {
        await AssignAsync(_wicklow, _colm);
        await AssignAsync(_rathdrumShops[0], _colm);

        TransferImpact impact = await TransferAsync(_wicklow, _rathdrum, _rathdrumShops[0]);

        Assert.Equal((5, 0), (impact.Locations, impact.Kept));
        Assert.Equal(_wicklow, Assert.Single(impact.Areas).Place);
        Assert.Equal(2, await _db.TerritoryAssignments.CountAsync(a => a.EndedAtUtc == null));
    }

    [Fact]
    public async Task Should_KeepThePreviousAssignment_When_AnAreaIsTransferred()
    {
        await AssignAsync(_wicklow, _colm);
        DateTimeOffset start = _clock.GetUtcNow();
        _clock.Advance(TimeSpan.FromDays(1));

        await TransferAsync(_wicklow);

        List<TerritoryAssignment> history = await _db.TerritoryAssignments.AsNoTracking().OrderBy(a => a.Id).ToListAsync();
        Assert.Equal([_colm.Id, _aoife.Id], history.Select(a => a.RepId));
        Assert.Equal([start, start.AddDays(1)], history.Select(a => a.AssignedAtUtc));
        Assert.Equal([start.AddDays(1), null], history.Select(a => a.EndedAtUtc));
        Assert.Equal("manager", history[1].AssignedById);
        Assert.Equal(RepOwnership.Former, await _coverage.ReadOwnershipAsync(_rathdrumShops[0].Id, _colm.Id));
        Assert.Equal(RepOwnership.Current, await _coverage.ReadOwnershipAsync(_rathdrumShops[0].Id, _aoife.Id));
    }

    [Fact]
    public async Task Should_ChangeNothing_When_TheTransferIsNotTheOneAgreedTo()
    {
        await AssignAsync(_leinster, _colm);
        PlaceKey[] both = [_wicklow, _kildare];
        var agreed = new AgreedTransfer(6, [_leinster.Id]);

        // A location was added, the region was not mentioned, and a county went to someone else.
        await AddShopAsync(_naas);
        Assert.Equal(TransferStatus.ImpactChanged, await SaveAsync(both, agreed));
        Assert.Equal(TransferStatus.ImpactChanged, await SaveAsync(both, new AgreedTransfer(7, [])));
        await AssignAsync(_kildare, _brian);
        Assert.Equal(TransferStatus.ImpactChanged, await SaveAsync(both, new AgreedTransfer(7, [_leinster.Id])));
        Assert.Null(await _store.PreviewAsync(_colm.Id, both));
        Assert.Null(await _store.PreviewAsync(_colm.Id, []));

        Assert.Equal("Colm via Leinster", await OwnerAsync(_wicklow));
        Assert.Equal(2, await _db.TerritoryAssignments.CountAsync());
    }

    private Task<TransferStatus> SaveAsync(PlaceKey[] places, AgreedTransfer agreed) =>
        _store.TransferAsync(_colm.Id, _aoife, places, agreed, "manager");

    /// <summary>Transfers from Colm to Aoife what the preview shows.</summary>
    private async Task<TransferImpact> TransferAsync(params PlaceKey[] places)
    {
        TransferImpact impact = (await _store.PreviewAsync(_colm.Id, places))!;
        int before = await _coverage.OwnedBy(_aoife.Id).CountAsync();
        Assert.Equal(TransferStatus.Transferred, await SaveAsync(
            places, new AgreedTransfer(impact.Locations, [.. impact.Regions.Select(region => region.Id)])));

        // What the preview promised is what the ownership rules say afterwards.
        Assert.Equal(before + impact.Locations, await _coverage.OwnedBy(_aoife.Id).CountAsync());
        Assert.Equal(impact.Kept, await _coverage.OwnedBy(_colm.Id).CountAsync());
        return impact;
    }

    private async Task AssignAsync(PlaceKey place, StaffMember rep)
    {
        AssignmentImpact impact = (await _coverage.PreviewAsync(place, rep.Id))!;
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            place, rep, "manager", [.. impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count))]));
    }

    private async Task<string?> OwnerAsync(PlaceKey place) =>
        (await _coverage.FindAsync(place))![^1].Owner is { } owner ? $"{owner.RepName} via {owner.ViaName}" : null;

    private async Task<PlaceKey> AddAsync(CoverageLevel level, string name, int? regionId = null, int? countyId = null) =>
        new(level, (await new GeographyStore(_db).AddAsync(name, regionId, countyId)).Place!.Id);

    private async Task<PlaceKey> AddShopAsync(PlaceKey town)
    {
        int customer = _customerId;
        // One customer can't use a name twice in a town.
        if (await _db.Locations.AnyAsync(l => l.TownId == town.Id))
            customer = (await new CustomerStore(_db).AddAsync($"Customer {Guid.NewGuid():N}"))!.Id;
        return new PlaceKey(
            CoverageLevel.Location, (await new CustomerStore(_db).AddLocationAsync(customer, "Shop", town.Id)).Location!.Id);
    }
}
