using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Platform.IntegrationTests.SqlServer;

/// <summary>
///     Has a time limit, so it runs after the other tests and by itself. Beside them it can fail without being slow.
/// </summary>
[Collection(TimedTestsCollection.Name)]
public sealed class SearchTimeSqlServerTests(OrderingSqlServer sqlServer) : OrderingSqlServerTestBase(sqlServer)
{
    [Fact]
    public async Task Should_FindOwnedLocationsWithinASecond_When_TheRepHasOverFiveHundred()
    {
        await MigrateAsync();
        var recorder = new SqlCommandRecorder();
        await using var db = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString).AddInterceptors(recorder).Options);
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int rathdrum = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        int arklow = (await geography.AddAsync("Arklow", region, county)).Place!.Id;
        int customer = (await new CustomerStore(db).AddAsync("Murphy Group"))!.Id;
        const int perTown = 3000;
        db.Locations.AddRange(new[] { rathdrum, arklow }.SelectMany(town => Enumerable.Range(0, perTown).Select(i =>
            new Location
            {
                CustomerId = customer, TownId = town, Name = $"Murphy's {i:D4}", NormalizedName = $"MURPHY'S {i:D4}"
            })));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var coverage = new CoverageStore(db, geography, new RepStore(db), TimeProvider.System);
        await AssignAsync(new PlaceKey(CoverageLevel.County, county), "rep-a", new ExpectedMove(null, 2 * perTown));
        await AssignAsync(new PlaceKey(CoverageLevel.Town, arklow), "rep-b", new ExpectedMove("rep-a", perTown));
        var store = new RepLocationStore(
            db,
            coverage,
            new LocationPositionStore(db, coverage, TimeProvider.System),
            new TemporaryClosureStore(db, coverage, TimeProvider.System),
            new RepProductStore(db, TimeProvider.System),
            new ChainStore(
                db, coverage, new RepProductStore(db, TimeProvider.System), new BusinessCalendar(TimeProvider.System)),
            new BusinessCalendar(TimeProvider.System));

        // The first search also prepares the query, which later searches do not.
        recorder.Commands.Clear();
        await store.SearchAsync("rep-a", "murphy 0000", null);
        long started = TimeProvider.System.GetTimestamp();
        RepLocationMatches found = (await store.SearchAsync("rep-a", "murphy’s 2999", null))!;
        RepLocationMatches everything = (await store.SearchAsync("rep-a", null, null))!;
        TimeSpan elapsed = TimeProvider.System.GetElapsedTime(started);

        Assert.Equal("Rathdrum", Assert.Single(found.Items).Town);
        Assert.Equal(CursorPagination.DefaultPageLimit, everything.Items.Count);
        Assert.NotNull(everything.Next);
        Assert.Empty((await store.SearchAsync("rep-a", "arklow", null))!.Items);
        Assert.Empty((await store.SearchAsync("REP-A", null, null))!.Items);
        Assert.Empty((await store.SearchAsync("rep-a", "%", null))!.Items);
        Assert.DoesNotContain(recorder.Commands, sql => sql.Contains("[Address]", StringComparison.Ordinal));
        Assert.InRange(elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(1));

        RepLocation hub = (await store.FindAsync(found.Items[0].Id, "rep-a"))!;
        Assert.True(hub.IsAssigned);
        Assert.Empty(hub.Recent);
        Assert.Null(hub.Chain);
        Assert.Null(await store.FindAsync(hub.Location.Id, "rep-b"));

        // The same location with a chain of 200 branches in the other rep's town, and one in its own.
        int master = hub.Location.Id;
        await db.Locations.Where(l => l.Id != master && (l.NormalizedName == "MURPHY'S 0000"
                ? l.TownId == rathdrum
                : l.TownId == arklow && string.Compare(l.NormalizedName, "MURPHY'S 0201") < 0))
            .ExecuteUpdateAsync(l => l.SetProperty(x => x.MasterLocationId, master));
        var range = new ProductRange { Name = "Everyday", NormalizedName = "EVERYDAY" };
        db.AddRange(
            new AgreedRange { MasterLocationId = master, RangeId = 0, Range = range, AgreedAtUtc = FixedUtcNow },
            new RangeProposal
            {
                CallId = 0,
                Call = new Call
                {
                    SubmissionId = Guid.NewGuid(), LocationId = master, RepId = "rep-a",
                    Channel = CallChannel.InPerson, CapturedAtUtc = FixedUtcNow
                },
                Changes = [new ProposedRangeChange { RangeId = 0, Range = range, Kind = RangeChangeKind.Remove }]
            });
        await db.SaveChangesAsync();
        Chain chain = (await store.FindAsync(master, "rep-a"))!.Chain!;
        Assert.Equal(201, chain.Branches.Count);
        Assert.Equal(1, chain.Branches.Count(branch => branch.CanOpen && branch.IsReaders));
        Assert.Equal("Everyday", Assert.Single(chain.AgreedRanges).Name);
        Assert.Equal(["Everyday"], Assert.Single(chain.Proposals).Remove);

        // A specialist finds what they are attached to as fast. Their scopes overlap, and one has every kind of condition.
        var brand = new Brand { Name = "SunCo", NormalizedName = "SUNCO" };
        var profile = new LocationProfile { Name = "Large", NormalizedName = "LARGE" };
        db.AddRange(brand, profile);
        await db.SaveChangesAsync();
        db.LocationProfileLinks.Add(
            new LocationProfileLink { LocationId = hub.Location.Id, ProfileId = profile.Id });
        await db.SaveChangesAsync();
        var specialists = new SpecialistStore(
            db, new RepStore(db), new RepProductStore(db, TimeProvider.System), TimeProvider.System);
        ScopeGroupEntry[] entries =
        [
            new("murphy group", new PlaceKey(CoverageLevel.County, county), "rathdrum", brand.Id, [profile.Id]),
            new(null, new PlaceKey(CoverageLevel.Region, region), null, null, [])
        ];
        (IReadOnlyList<ScopeGroup> groups, IReadOnlyList<ScopeProblem> problems) =
            await specialists.ResolveAsync(entries);
        Assert.Empty(problems);
        Assert.Equal(2 * perTown, (await specialists.PreviewAsync("rep-b", groups)).Locations);
        Assert.Equal(1, (await specialists.PreviewAsync("rep-b", [groups[0]])).Locations);

        // Managers who send the same scope at once make one assignment.
        int[] saved = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new SpecialistStore(
                    own, new RepStore(own), new RepProductStore(own, TimeProvider.System), TimeProvider.System)
                .AssignAsync(new StaffMember("rep-b", "rep-b", null), groups, "manager");
        }));
        Assert.Single(saved.Distinct());
        Assert.Equal(2 * perTown, (await specialists.FindAsync(saved[0]))!.Matching);

        recorder.Commands.Clear();
        await store.SearchAsync("rep-b", "murphy 0000", null);
        started = TimeProvider.System.GetTimestamp();
        RepLocationMatches attached = (await store.SearchAsync("rep-b", "murphy’s 2999", null))!;
        Assert.NotNull((await store.SearchAsync("rep-b", null, null))!.Next);
        elapsed = TimeProvider.System.GetElapsedTime(started);
        Assert.Equal(
            [("Arklow", false), ("Rathdrum", true)], attached.Items.Select(item => (item.Town, item.IsSpecialist)));
        Assert.DoesNotContain(recorder.Commands, sql => sql.Contains("[Address]", StringComparison.Ordinal));
        Assert.InRange(elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(1));
        Assert.Equal("rep-a", (await store.FindAsync(hub.Location.Id, "rep-b"))!.Specialist!.PrimaryRep);
        Assert.Null(await store.FindAsync(hub.Location.Id, "REP-B"));

        async Task AssignAsync(PlaceKey place, string repId, ExpectedMove move) => Assert.Equal(
            AssignStatus.Assigned,
            await coverage.AssignAsync(place, new StaffMember(repId, repId, null), "manager", [move]));
    }
}
