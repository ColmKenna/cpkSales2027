extern alias Tablet;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using Tablet::Sales.Tablet.Core.Calls;
using Tablet::Sales.Tablet.Core.Day;
using Tablet::Sales.Tablet.Core.Visits;
using Tablet::Sales.Tablet.Core.Work;
using static Sales.Platform.IntegrationTests.StaffForms;
using RepSnapshot = Tablet::Sales.Tablet.Core.Day.RepSnapshot;

namespace Sales.Platform.IntegrationTests;

/// <summary>Visits that a rep moves on a tablet, and that the tablet's own code sends.</summary>
public sealed class TabletVisitTests(StaffSite site) : IClassFixture<StaffSite>, IDisposable
{
    private const string Page = "/manager/visits/conflicts";
    private const string Endpoint = "/api/v1/staff/manager/visits/conflicts";
    private static readonly DateOnly Tomorrow = RepTablet.Today.AddDays(1);
    private readonly string _folder = Directory.CreateTempSubdirectory("tablet").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task Should_MoveTheVisitOnce_When_TheTabletSendsItTwice()
    {
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        int visit = await AddVisitAsync(shop);
        CapturedMove move = await MoveAsync(await site.DownloadAsync(rep), shop, Tomorrow);

        SentWork sent = await site.SendAcceptedAsync(move, rep);
        SentWork again = await site.SendAcceptedAsync(move, rep);

        Assert.Equal((sent.Id, 0, 0), (again.Id, sent.Changes.Length, sent.Conflicts.Length));
        Assert.Equal(Tomorrow, await ScheduledOnAsync(visit));
        RepSnapshot after = await site.DownloadAsync(rep);
        Assert.Equal((visit, Tomorrow), after.Planner.Locations.Single().Visits.Select(row => (row.Id, row.ScheduledOn!.Value)).Single());
        Assert.Empty(after.Planner.Conflicts);
    }

    [Fact]
    public async Task Should_ShowTheConflictUntilTheVisitChangesAgain_When_TheOfficeOvertookTheMove()
    {
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        rep.Name = "Rep";
        int visit = await AddVisitAsync(shop);
        CapturedMove move = await MoveAsync(await site.DownloadAsync(rep), shop, Tomorrow);
        await ChangeAsync(visit, due => due.SetProperty(d => d.EndsOn, RepTablet.Today));

        SentWork sent = await site.SendAcceptedAsync(move, rep);

        Assert.Equal(["WindowMoved"], sent.Conflicts);
        Assert.Equal(["WindowMoved"], (await site.SendAcceptedAsync(move, rep)).Conflicts);
        Assert.Equal(RepTablet.Today, await ScheduledOnAsync(visit));
        Assert.Equal("WindowMoved", Assert.Single((await site.DownloadAsync(rep)).Planner.Conflicts).Reason);
        using HttpClient own = site.Browser(rep), manager = site.Browser(site.CreateAccount([StaffRoles.Manager]));
        string planner = Flat(await ReadAsync(own, "/rep/planner"));
        Assert.Contains("Schedule Conflicts</h2>", planner);
        Assert.Contains($"You moved it from {Short(RepTablet.Today)} to {Short(Tomorrow)}.", planner);
        Assert.Contains($@"href=""{Page}""><strong>1 open Schedule Conflict</strong>", Flat(await ReadAsync(manager, "/manager/visits")));
        string open = Flat(await ReadAsync(manager, Page));
        Assert.Contains("<h2>Open (1)</h2>", open);
        Assert.Contains($"Rep moved this visit from {Short(RepTablet.Today)} to {Short(Tomorrow)} without a connection", open);
        Assert.Contains($"to {Short(RepTablet.Today)}.</strong>", open);
        Assert.Contains($"Meanwhile it is on {Short(RepTablet.Today)}.", open);
        Assert.Contains($@"href=""/manager/territories/location/{shop}/coverage""", open);
        Assert.DoesNotContain("<button", open[open.IndexOf("<h1>", StringComparison.Ordinal)..open.IndexOf("</main>", StringComparison.Ordinal)]);

        await ChangeAsync(visit, due => due.SetProperty(d => d.ScheduledOn, Tomorrow));

        string resolved = Flat(await ReadAsync(manager, Page));
        Assert.Contains("There are no open Schedule Conflicts.", resolved);
        Assert.Contains($"Rep put the visit on {Short(Tomorrow)}.", resolved);
        Assert.DoesNotContain("Schedule Conflicts</h2>", await ReadAsync(own, "/rep/planner"));
        Assert.Contains("There are no older ones.", await ReadAsync(manager, $"{Page}?older=2"));
        await AssertStatusAsync(HttpStatusCode.NotFound, manager.GetAsync($"{Page}?older=0"));
    }

    [Fact]
    public async Task Should_RefuseTheMove_When_ItIsNotFromTheRepsTablet()
    {
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        await AddVisitAsync(shop);
        CapturedMove move = await MoveAsync(await site.DownloadAsync(rep), shop, Tomorrow);

        (StaffSite.Account other, _) = await site.AddRepAsync();
        Assert.Equal(400, (await site.SendAsync(move, other)).RefusedWith);
        move.SnapshotId = Guid.NewGuid();
        Assert.Equal(400, (await site.SendAsync(move, rep)).RefusedWith);

        using HttpClient api = site.Api(rep), browser = site.Browser(rep),
            manager = site.Api(site.CreateAccount([StaffRoles.Manager]));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(Endpoint));
        await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(Page));
        await AssertStatusAsync(HttpStatusCode.BadRequest, manager.GetAsync($"{Endpoint}?page=0"));
        Assert.Equal(UploadStatus.NotAllowed, (await site.SendAsync(move, site.CreateAccount([StaffRoles.Manager]))).Status);
    }

    [Fact]
    public async Task Should_ListTodayInTheTabletsSequence_When_TheTabletSendsIt()
    {
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        int other = await site.WithDbAsync(async db =>
        {
            var first = await db.Locations.Where(l => l.Id == shop).Select(l => new { l.CustomerId, l.TownId }).SingleAsync();
            return (await new CustomerStore(db).AddLocationAsync(first.CustomerId, "Daly's", first.TownId)).Location!.Id;
        });
        await site.AssignAsync(other, rep.Subject);
        await AddVisitAsync(shop);
        await AddVisitAsync(other);
        RepSnapshot day = await site.DownloadAsync(rep);
        Tablet::Sales.PlannedLocationDto[] stops = [.. day.Planner.On(RepTablet.Today)];
        Assert.Equal(2, stops.Length);
        int[] chosen = [stops[1].Location.Id, stops[0].Location.Id];
        SequenceBook book = new(
            new WorkFiles<CapturedSequence>(RepTablet.Settings(_folder), "sequences", TabletJson.Default.CapturedSequence),
            TimeProvider.System);
        Assert.True(await book.SaveAsync(day, RepTablet.Today, [stops[1], stops[0]]));
        CapturedSequence sequence = Assert.Single(book.All);

        Assert.Empty((await site.SendAcceptedAsync(sequence, rep)).Changes);
        Assert.Empty((await site.SendAcceptedAsync(sequence, rep)).Changes);

        // The website and the next Sync list them like that.
        using HttpClient browser = site.Browser(rep);
        string home = await ReadAsync(browser, "/rep/home");
        int[] places = [.. chosen.Select(id => home.IndexOf($"data-visit=\"{id}\"", StringComparison.Ordinal))];
        Assert.True(places[0] > 0 && places[0] < places[1]);
        RepSnapshot after = await site.DownloadAsync(rep);
        Assert.Equal(chosen, after.Today.Visits.Select(visit => visit.LocationId));
        Assert.Equal(chosen, after.Planner.On(RepTablet.Today).Select(stop => stop.Location.Id));

        // It has to be from the rep's own tablet, and name each stop once.
        (StaffSite.Account another, _) = await site.AddRepAsync();
        Assert.Equal(400, (await site.SendAsync(sequence, another)).RefusedWith);
        using HttpClient api = site.Api(rep);
        foreach (object stopsSent in new object[] { Array.Empty<object>(), new[] { new { locationId = shop }, new { locationId = shop } } })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync("/api/v1/staff/rep/home/sequence", new
            {
                captured = new { snapshotId = day.Id, at = DateTimeOffset.UtcNow }, day = RepTablet.Today, stops = stopsSent
            }));
    }

    [Fact]
    public async Task Should_TakeTheMinutesOver_When_TheRepSetThemOnTheTablet()
    {
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        int visit = await AddVisitAsync(shop);
        RepSnapshot day = await site.DownloadAsync(rep);
        CapturedDuration duration = new()
        {
            Id = Guid.NewGuid(), RepId = day.RepId, SnapshotId = day.Id, LocationId = shop, Location = "Shop", Place = "Town",
            StartedAt = day.TakenAt, SavedAt = DateTimeOffset.UtcNow, OneOffId = null, Day = RepTablet.Today, Minutes = 75,
            Visits = [new TimedVisit(visit, null)]
        };

        Assert.Empty((await site.SendAcceptedAsync(duration, rep)).Changes);
        Assert.Empty((await site.SendAcceptedAsync(duration, rep)).Changes);

        Assert.Equal(75, (await site.DownloadAsync(rep)).Planner.Locations.Single().OwnMinutesOn(RepTablet.Today));
        using HttpClient browser = site.Browser(rep), api = site.Api(rep);
        Assert.Contains(@"name=""minutes"" value=""75""", await ReadAsync(browser, $"/rep/planner?selected={shop}"));

        (StaffSite.Account other, _) = await site.AddRepAsync();
        Assert.Equal(400, (await site.SendAsync(duration, other)).RefusedWith);
        foreach ((int minutes, int[] visits) in new[] { (4, new[] { visit }), (60, []), (60, [visit, visit]) })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(
                $"/api/v1/staff/rep/locations/{shop}/captured-durations", new
                {
                    captured = new { snapshotId = day.Id, at = DateTimeOffset.UtcNow }, minutes,
                    visits = visits.Select(id => new { id, minutes = (int?)null })
                }));
    }

    private async Task<CapturedMove> MoveAsync(RepSnapshot day, int location, DateOnly to)
    {
        TabletSettings settings = RepTablet.Settings(_folder);
        MoveBook book = new(
            new WorkFiles<CapturedMove>(settings, "moves", TabletJson.Default.CapturedMove),
            new ClosureBook(
                new WorkFiles<CapturedClosure>(settings, "closures", TabletJson.Default.CapturedClosure), TimeProvider.System),
            new DurationBook(
                new WorkFiles<CapturedDuration>(settings, "durations", TabletJson.Default.CapturedDuration), TimeProvider.System),
            new DecisionBook(
                new WorkFiles<CapturedDecision>(settings, "decisions", TabletJson.Default.CapturedDecision), TimeProvider.System),
            new CallBook(new WorkFiles<CapturedCall>(settings, "calls", TabletJson.Default.CapturedCall), TimeProvider.System),
            TimeProvider.System);
        Assert.True(await book.MoveAsync(
            day, RepTablet.Today, day.FindLocation(location)!, new(location), RepTablet.Today, to));
        return Assert.Single(book.All);
    }

    /// <summary>Adds a visit that is scheduled for today and can wait for two weeks.</summary>
    private async Task<int> AddVisitAsync(int location)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        var visit = new VisitDue
        {
            LocationId = location,
            StartsOn = RepTablet.Today.AddDays(-5),
            EndsOn = RepTablet.Today.AddDays(14),
            ScheduledOn = RepTablet.Today,
            State = VisitDueState.Open
        };
        db.VisitDues.Add(visit);
        await db.SaveChangesAsync();
        return visit.Id;
    }

    private async Task ChangeAsync(int visit, Action<Microsoft.EntityFrameworkCore.Query.UpdateSettersBuilder<VisitDue>> change)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().VisitDues.Where(due => due.Id == visit)
            .ExecuteUpdateAsync(change);
    }

    private async Task<DateOnly?> ScheduledOnAsync(int visit)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().VisitDues
            .Where(due => due.Id == visit).Select(due => due.ScheduledOn).SingleAsync();
    }
}
