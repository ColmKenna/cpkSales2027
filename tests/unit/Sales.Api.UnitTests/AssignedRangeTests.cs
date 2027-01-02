using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

/// <summary>The ranges that managers assign to reps, and what they put outside a rep's ranges.</summary>
public sealed class AssignedRangeTests : OrderingTestBase
{
    private const string Colm = "rep-colm";
    private const string Aoife = "rep-aoife";

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 25, 9, 0, 0, TimeSpan.Zero));
    private AssignedRangeStore _assigned = null!;
    private RepProductStore _products = null!;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _assigned = new AssignedRangeStore(_db);
        _products = new RepProductStore(_db, _clock);
        await _db.CatalogItems.ExecuteDeleteAsync();
        var reps = new RepStore(_db);
        await reps.SaveAsync(new StaffMember(Colm, "Colm", null));
        await reps.SaveAsync(new StaffMember(Aoife, "Aoife", null));
    }

    [Fact]
    public async Task Should_ReplaceTheRangesOfOneRepOnly_When_TheManagerSawTheCurrentOnes()
    {
        int summer = await AddRangeAsync("Summer"), core = await AddRangeAsync("Core");
        await AssignAsync(Aoife, summer);

        Assert.True(await _assigned.SetAsync(Colm, [summer, core], []));
        Assert.Equal(["Core", "Summer"], (await _assigned.ListActiveAsync())[Colm]);
        Assert.True(await _assigned.SetAsync(Colm, [core], [core, summer]));
        Assert.Equal(
            [new RangeChoice(core, "Core", false, true), new RangeChoice(summer, "Summer", false, false)],
            await _assigned.ListForRepAsync(Colm));

        // Somebody who still sees both ranges changes nothing, unless they ask for what is there already.
        Assert.False(await _assigned.SetAsync(Colm, [summer], [core, summer]));
        Assert.True(await _assigned.SetAsync(Colm, [core], [core, summer]));
        Assert.Equal(["Core"], (await _assigned.ListActiveAsync())[Colm]);

        Assert.True(await _assigned.SetAsync(Colm, [], [core]));
        Assert.Empty((await _assigned.ListActiveAsync())[Colm]);
        Assert.Equal(["Summer"], (await _assigned.ListActiveAsync())[Aoife]);
    }

    [Fact]
    public async Task Should_KeepAnArchivedRangeButNotAddOne_When_SettingRanges()
    {
        int old = await AddRangeAsync("Old"), core = await AddRangeAsync("Core"), gone = await AddRangeAsync("Gone");
        await AssignAsync(Colm, old);
        await ArchiveAsync(old);
        await ArchiveAsync(gone);

        Assert.False(await _assigned.SetAsync(Colm, [old, gone], [old]));
        Assert.False(await _assigned.SetAsync(Colm, [old, 999999], [old]));
        Assert.True(await _assigned.SetAsync(Colm, [old, core], [old]));

        Assert.Equal(["Core"], (await _assigned.ListActiveAsync())[Colm]);
        Assert.Equal(
            [new RangeChoice(core, "Core", false, true), new RangeChoice(old, "Old", true, true)],
            await _assigned.ListForRepAsync(Colm));
        Assert.Equal([new RangeChoice(core, "Core", false, false)], await _assigned.ListForRepAsync(Aoife));
    }

    [Fact]
    public async Task Should_PutOnlyProductsOfOtherActiveRangesOutside_When_ARepHasRanges()
    {
        Guid own = await AddAsync("Own"), both = await AddAsync("Both"), other = await AddAsync("Other");
        Guid dropped = await AddAsync("Dropped");
        await AddAsync("Unranged");
        int summer = await AddRangeAsync("Summer", own, both);
        int winter = await AddRangeAsync("Winter", both, other);
        await ArchiveAsync(await AddRangeAsync("Archived", dropped));

        Assert.Empty(await OutsideAsync(Colm));
        Assert.DoesNotContain(await _products.ReadRangesAsync(Colm), range => range.IsOutside);

        await AssignAsync(Colm, summer);
        Assert.Equal(["Other"], await OutsideAsync(Colm));
        Assert.Empty(await OutsideAsync(Aoife));
        Assert.Equal(
            [new RepRange(summer, "Summer"), new RepRange(winter, "Winter") { IsOutside = true }],
            await _products.ReadRangesAsync(Colm));
        Assert.All((await _products.SearchAsync(null, null)).Items, product => Assert.False(product.IsOutsideRanges));
        Assert.Equal(
            ["Other"],
            (await _products.ReadCountableAsync(Colm)).Where(product => product.IsOutsideRanges).Select(p => p.Name));

        // A range that is archived no longer counts, and a rep without any that counts has every range.
        await ArchiveAsync(summer);
        Assert.Empty(await OutsideAsync(Colm));
    }

    [Fact]
    public async Task Should_LeaveOutWhatIsOutsideOnlyWhenAsked_When_Listing()
    {
        Guid own = await AddAsync("Balm own");
        for (int i = 0; i <= RepProductStore.PageLimit; i++)
            await AddAsync($"Balm {i:00}");
        Guid[] others = [await AddAsync("Balm 00b"), await AddAsync("Zinc")];
        await AssignAsync(Colm, await AddRangeAsync("Summer", own));
        int winter = await AddRangeAsync("Winter", others);

        RepProductMatches first = await _products.SearchAsync(Colm, null, excludeOutside: true);
        RepProductMatches second = await _products.SearchAsync(Colm, null, cursor: first.Next, excludeOutside: true);
        Assert.Equal((RepProductStore.PageLimit, 2), (first.Items.Count, second.Items.Count));
        Assert.Null(second.Next);
        Assert.DoesNotContain(first.Items.Concat(second.Items), product => others.Contains(product.Id));

        // A search and a range that the rep chooses reach everything.
        Assert.True(Assert.Single((await _products.SearchAsync(Colm, "zinc")).Items).IsOutsideRanges);
        Assert.Equal(others, (await _products.SearchAsync(Colm, null, rangeId: winter)).Items.Select(p => p.Id));
    }

    [Fact]
    public async Task Should_NotCheckEveryProduct_When_ARepHasEveryRange()
    {
        int old = await AddRangeAsync("Old", await AddAsync("Balm"));
        await AddRangeAsync("Winter", await AddAsync("Zinc"));
        var queries = new SqlCaptureInterceptor();
        await using OrderingDbContext db = _database.CreateContext(queries);
        var products = new RepProductStore(db, _clock);

        // An archived range doesn't count, so this rep has every range too.
        await AssignAsync(Aoife, old);
        await ArchiveAsync(old);
        foreach (string rep in new[] { Colm, Aoife })
        {
            queries.Commands.Clear();
            RepProductMatches all = await products.SearchAsync(rep, null);
            string[] plain = [.. queries.Commands];
            queries.Commands.Clear();
            RepProductMatches checkedToo = await products.SearchAsync(rep, null, excludeOutside: true);

            Assert.Equal(["Balm", "Zinc"], checkedToo.Items.Select(product => product.Name));
            Assert.Equal(all.Items.Select(product => product.Id), checkedToo.Items.Select(product => product.Id));
            Assert.Equal(plain, queries.Commands.Skip(1));
        }
    }

    [Fact]
    public async Task Should_KeepAgreedRangesOnThePad_When_TheyAreOutsideTheRepsRanges()
    {
        Guid own = await AddAsync("Own"), agreed = await AddAsync("Agreed");
        await AddAsync("Unranged");
        await AddRangeAsync("Elsewhere", await AddAsync("Elsewhere"));
        await AssignAsync(Colm, await AddRangeAsync("Summer", own));
        int chainRange = await AddRangeAsync("Everyday", agreed);
        int branch = await AddBranchAsync(chainRange);

        RepProductMatches pad = await _products.SearchAsync(
            Colm, null, locationId: branch, separateAgreed: true, excludeOutside: true);

        RepProduct inSection = Assert.Single(Assert.Single(pad.Agreed).Items);
        Assert.Equal(("Agreed", true), (inSection.Name, inSection.IsOutsideRanges));
        Assert.Equal(["Own", "Unranged"], pad.Items.Select(product => product.Name));
    }

    [Fact]
    public async Task Should_LabelReplacementsToo_When_TheyAreOutside()
    {
        Guid old = await AddAsync("Old"), replacement = await AddAsync("New");
        await AssignAsync(Colm, await AddRangeAsync("Summer", old));
        await AddRangeAsync("Winter", replacement);
        await new ProductReplacementStore(_db).LinkAsync(old, replacement);
        await _db.CatalogItems.Where(item => item.Id == old).ExecuteUpdateAsync(item =>
            item.SetProperty(i => i.MarkedAs, ProductAvailability.Discontinuing));

        RepProduct product = Assert.Single(await _products.ReadAsync(Colm, [old]));

        Assert.False(product.IsOutsideRanges);
        Assert.True(Assert.Single(product.Replacements).IsOutsideRanges);
    }

    [Fact]
    public async Task Should_KeepASpecialistsBrandInside_When_TheAssignmentIsCurrent()
    {
        var sunCo = new Brand { Name = "SunCo", NormalizedName = "SUNCO" };
        var other = new Brand { Name = "Other", NormalizedName = "OTHER" };
        _db.AddRange(sunCo, other);
        await _db.SaveChangesAsync();
        Guid primary = await AddAsync("Primary"), alternative = await AddAsync("Alternative"), rest = await AddAsync("Rest");
        await SetBrandAsync(primary, sunCo.Id);
        await SetBrandAsync(rest, other.Id);
        _db.AlternativeBrands.Add(new AlternativeBrand { ProductId = alternative, BrandId = sunCo.Id });
        await _db.SaveChangesAsync();
        await AssignAsync(Colm, await AddRangeAsync("Summer", await AddAsync("Own")));
        await AddRangeAsync("Winter", primary, alternative, rest);
        Assert.Equal(["Alternative", "Primary", "Rest"], await OutsideAsync(Colm));

        var specialists = new SpecialistStore(_db, new RepStore(_db), _products, _clock);
        (IReadOnlyList<ScopeGroup> groups, _) =
            await specialists.ResolveAsync([new ScopeGroupEntry(null, null, null, sunCo.Id, [])]);
        int id = await specialists.AssignAsync(new StaffMember(Colm, "Colm", null), groups, "manager");
        Assert.Equal(["Rest"], await OutsideAsync(Colm));

        await specialists.EndAsync(id, "manager");
        Assert.Equal(["Alternative", "Primary", "Rest"], await OutsideAsync(Colm));

        Task SetBrandAsync(Guid product, int brand) => _db.CatalogItems.Where(item => item.Id == product)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.PrimaryBrandId, brand));
    }

    private async Task<string[]> OutsideAsync(string repId) =>
    [
        .. (await _products.SearchAsync(repId, null)).Items.Where(product => product.IsOutsideRanges)
            .Select(product => product.Name)
    ];

    private async Task AssignAsync(string repId, int rangeId) => Assert.True(await _assigned.SetAsync(repId, [rangeId], []));

    private async Task<Guid> AddAsync(string name) =>
        (await new CatalogStore(_db, _clock).TryAddAsync(name.ToUpperInvariant(), name, 2m)).Item!.Id;

    private async Task<int> AddRangeAsync(string name, params Guid[] products)
    {
        var range = new ProductRange
        {
            Name = name,
            NormalizedName = name.ToUpperInvariant(),
            Products = [.. products.Select(product => new RangeProduct { ProductId = product })]
        };
        _db.ProductRanges.Add(range);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return range.Id;
    }

    private Task ArchiveAsync(int range) => _db.ProductRanges.Where(r => r.Id == range)
        .ExecuteUpdateAsync(r => r.SetProperty(row => row.IsArchived, true));

    /// <summary>Adds a chain that agreed a range, and returns its branch.</summary>
    private async Task<int> AddBranchAsync(int agreedRange)
    {
        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy"))!.Id;
        int master = (await customers.AddLocationAsync(customer, "Head office", town)).Location!.Id;
        int branch = (await customers.AddLocationAsync(customer, "Shop", town)).Location!.Id;
        await _db.Locations.Where(location => location.Id == branch)
            .ExecuteUpdateAsync(location => location.SetProperty(l => l.MasterLocationId, master));
        _db.AgreedRanges.Add(new AgreedRange
        {
            MasterLocationId = master, RangeId = agreedRange, AgreedAtUtc = _clock.GetUtcNow()
        });
        await _db.SaveChangesAsync();
        return branch;
    }
}
