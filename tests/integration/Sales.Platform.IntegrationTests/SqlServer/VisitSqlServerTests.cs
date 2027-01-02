using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Tablet;
using Sales.Api.Features.Visits;

namespace Sales.Platform.IntegrationTests.SqlServer;

/// <summary>Covers visits, absences and calls, on SQL Server.</summary>
public sealed class VisitSqlServerTests(OrderingSqlServer sqlServer) : OrderingSqlServerTestBase(sqlServer)
{
    [Fact]
    public async Task Should_KeepOneWholePlan_When_ManagersSetVisitsAtTheSameMoment()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int shop = (await customers.AddLocationAsync(customer, "Murphy's", town)).Location!.Id;
        int large = (await new LocationProfileStore(db).AddAsync("Large pharmacy"))!.Id;
        db.LocationProfileLinks.Add(new LocationProfileLink { LocationId = shop, ProfileId = large });
        await db.SaveChangesAsync();
        DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);

        VisitPlan[] rivals = [.. Enumerable.Range(1, 5).Select(i => new VisitPlan(i, i * 10, today.AddDays(i)))];
        SetVisitPlanResult[] results = await Task.WhenAll(rivals.Select(async rival =>
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await new VisitPlanStore(
                    own, new LocationSetupStore(own), new VisitDueStore(own, TimeProvider.System), TimeProvider.System)
                .SetAsync(shop, rival, VisitPlan.None, "manager");
        }));

        // Whoever saves first wins, and the others are told that something else is set now.
        int winner = Array.FindIndex(results, result => result.Status == SetVisitPlanStatus.Saved);
        Assert.All(
            results.Where((_, i) => i != winner),
            result => Assert.Equal(SetVisitPlanStatus.PlanChanged, result.Status));
        LocationVisits visits = await new LocationSetupStore(db).ReadVisitsAsync(shop);
        Assert.Equal(rivals[winner], visits.Own);
        Assert.Equal(new LocationProfileImpact(1, 0), await new LocationProfileStore(db).PreviewVisitsAsync(large, 6, 60));
    }

    [Fact]
    public async Task Should_GenerateEachVisitOnceAndMissNoVisit_When_ServersAndRepsWorkAtTheSameMoment()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        Assert.Equal(AssignStatus.Assigned, await CoverageOn(db).AssignAsync(
            new PlaceKey(CoverageLevel.County, county), new StaffMember("rep-a", "Colm", null), "manager",
            []));
        var profiles = new LocationProfileStore(db);
        int large = (await profiles.AddAsync("Large pharmacy"))!.Id;
        await profiles.SetVisitsAsync(large, 4, 30, new LocationProfileImpact(0, 0));
        List<int> shops = [];
        for (int i = 0; i < 6; i++)
        {
            shops.Add((await customers.AddLocationAsync(customer, $"Murphy's {i}", town)).Location!.Id);
            db.LocationProfileLinks.Add(new LocationProfileLink { LocationId = shops[i], ProfileId = large });
        }

        await db.SaveChangesAsync();

        Task<int>[] servers = [.. Enumerable.Range(0, 3).Select(_ => GenerateAsync())];
        Task[] visits = [.. shops.Take(4).Select(VisitAsync)];
        Task closing = CloseAsync(shops[4]);
        await Task.WhenAll([.. servers, .. visits, closing]);
        await GenerateAsync();

        VisitDue[] dues = await db.VisitDues.AsNoTracking().OrderBy(due => due.StartsOn).ToArrayAsync();
        DateOnly today = new BusinessCalendar(TimeProvider.System).Today;
        foreach (int shop in shops.Take(4))
        {
            VisitDue[] own = [.. dues.Where(due => due.LocationId == shop)];
            Assert.True(own[0].StartsOn <= today && own[0].EndsOn >= today);
            Assert.Equal(VisitDueState.Done, own[0].State);
            Assert.NotNull(own[0].CallId);
            Assert.All(own[1..], due => Assert.Equal((VisitDueState.Open, null), (due.State, due.CallId)));
            Assert.Equal(own[1..].Select(due => due.StartsOn), own[..^1].Select(due => due.EndsOn.AddDays(1)));
        }

        Assert.DoesNotContain(dues, due => due.LocationId == shops[4] && due.State == VisitDueState.Open);
        Assert.All(dues.Where(due => due.LocationId == shops[5]), due => Assert.Equal(VisitDueState.Open, due.State));
        Assert.Equal(0, await GenerateAsync());

        // The rep's planner has the visit that is still waiting, and the one that was scheduled and made.
        await db.VisitDues.Where(due => due.LocationId == shops[0] && due.State == VisitDueState.Done)
            .ExecuteUpdateAsync(due => due.SetProperty(d => d.ScheduledOn, today));
        db.LocationPositions.Add(new LocationPosition
        {
            LocationId = shops[5], Latitude = 52.9, Longitude = -6.2, RepId = "rep-a", CapturedAtUtc = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        var setups = new LocationSetupStore(db);
        var planner = new PlannerStore(
            db, setups, new RepWorkingDayStore(db, new RepStore(db)), new BusinessCalendar(TimeProvider.System));
        IReadOnlyList<PlannedLocation> planned = (await planner.ReadAsync("rep-a", today)).Locations;
        Assert.Equal(today, planned.Single(p => p.Location.Id == shops[0]).Visits.Single(v => v.ScheduledOn != null).ScheduledOn);
        Assert.Equal(new GeoPosition(52.9, -6.2), planned.Single(p => p.Location.Id == shops[5]).Position);

        foreach (PlannedLocation location in planned)
            Assert.Equal((await setups.ReadVisitsAsync(location.Location.Id)).Minutes, location.Minutes);

        // The rep schedules a visit on two devices while they also make it on a third.
        Task<ScheduleVisitResult>[] scheduling = [ScheduleAsync(today), ScheduleAsync(today.AddDays(1))];
        await Task.WhenAll([.. scheduling, VisitAsync(shops[5])]);
        db.ChangeTracker.Clear();
        VisitDue made = await db.VisitDues.SingleAsync(due => due.LocationId == shops[5] && due.StartsOn <= today);
        Assert.Equal(VisitDueState.Done, made.State);
        ScheduleVisitStatus[] outcomes = [.. scheduling.Select(task => task.Result.Status)];

        // Whoever comes after the visit finds only later ones, which are not due yet.
        Assert.All(outcomes, status => Assert.True(
            status is ScheduleVisitStatus.Saved or ScheduleVisitStatus.VisitChanged or ScheduleVisitStatus.NotAllowed));
        Assert.Equal(outcomes.Contains(ScheduleVisitStatus.Saved), made.ScheduledOn is not null);

        async Task<ScheduleVisitResult> ScheduleAsync(DateOnly day)
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await new VisitScheduleStore(own, CoverageOn(own), TimeProvider.System)
                .SetDayAsync(shops[5], "rep-a", null, day, isLateConfirmed: true);
        }

        async Task<int> GenerateAsync()
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await new VisitDueStore(own, TimeProvider.System).GenerateAsync();
        }

        async Task VisitAsync(int shop)
        {
            await using OrderingDbContext own = CreateRetryingContext();
            SaveCallResult result = await new CallStore(
                    own, CoverageOn(own), new RepProductStore(own, TimeProvider.System), TimeProvider.System)
                .SaveAsync(shop, "rep-a", new CallSubmission(Guid.NewGuid(), CallChannel.InPerson, "New range", [], []));
            Assert.Equal(SaveCallStatus.Saved, result.Status);
        }

        async Task CloseAsync(int shop)
        {
            await using OrderingDbContext own = CreateRetryingContext();
            await new PermanentClosureStore(own, TimeProvider.System).SetAsync(customer, shop, true, "office");
        }

        static CoverageStore CoverageOn(OrderingDbContext context) =>
            new(context, new GeographyStore(context), new RepStore(context), TimeProvider.System);
    }

    [Fact]
    public async Task Should_IncludeOnlyMatchingOutsideStopsAndScopedDecisions_When_ReadingTeamVisits()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        var reps = new RepStore(db);
        var coverage = new CoverageStore(db, geography, reps, TimeProvider.System);
        var areas = new ManagedAreaStore(db);
        var days = new RepWorkingDayStore(db, reps);
        var decisions = new AbsenceVisitStore(db, reps, TimeProvider.System);
        var absences = new PlannedAbsenceStore(db, reps, days, decisions, TimeProvider.System);
        var calendar = new BusinessCalendar(TimeProvider.System);
        var team = new TeamVisitStore(db, coverage, areas, new LocationSetupStore(db), days, absences, calendar);
        var rep = new StaffMember("rep-a", "Aoife", null);
        (int region, int local) = await AddShopAsync("Leinster", "Wicklow", "Rathdrum");
        (_, int outside) = await AddShopAsync("Munster", "Cork", "Cobh");
        Assert.True(await areas.SetAsync("manager", [new PlaceKey(CoverageLevel.Region, region)]));
        DateOnly today = calendar.Today, day = today.AddDays(1), off = today.AddDays(4);
        foreach (int shop in new[] { local, outside })
        {
            db.VisitDues.Add(new VisitDue
            {
                LocationId = shop, StartsOn = today, EndsOn = day, ScheduledOn = day,
                State = VisitDueState.Open, Minutes = 240
            });
            db.VisitDues.Add(new VisitDue
            {
                LocationId = shop, StartsOn = today.AddDays(2), EndsOn = off, State = VisitDueState.Open
            });
        }
        await db.SaveChangesAsync();
        await absences.RecordAsync(rep, new AbsentDays(off, off, null), null, "manager");

        TeamVisitDetails details = (await team.ReadAsync("manager", rep.Id, null, everywhere: false))!;
        Assert.Equal(local, Assert.Single(details.ToDecide).Visit.LocationId);
        Assert.Equal(local, Assert.Single(details.DueSoon).LocationId);
        Assert.Equal(new OverDay("Aoife", day, 510, 480, 0), Assert.Single(details.OverDays));

        async Task<(int Region, int Shop)> AddShopAsync(string name, string county, string town)
        {
            int id = (await geography.AddAsync(name, null, null)).Place!.Id;
            int countyId = (await geography.AddAsync(county, id, null)).Place!.Id;
            int townId = (await geography.AddAsync(town, id, countyId)).Place!.Id;
            Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
                new PlaceKey(CoverageLevel.Region, id), rep, "manager", []));
            return (id, (await customers.AddLocationAsync(customer, town, townId)).Location!.Id);
        }
    }

    [Fact]
    public async Task Should_KeepVisitsOffTheDaysOff_When_TwoManagersAndTheRepSaveAtTheSameTime()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        var rep = new StaffMember("rep-a", "Colm", null);
        Assert.Equal(AssignStatus.Assigned, await CoverageOn(db).AssignAsync(
            new PlaceKey(CoverageLevel.County, county), rep, "manager", []));
        DateOnly today = new BusinessCalendar(TimeProvider.System).Today, day = today.AddDays(3);
        List<int> shops = [];
        for (int i = 0; i < 6; i++)
        {
            shops.Add((await customers.AddLocationAsync(customer, $"Murphy's {i}", town)).Location!.Id);
            db.VisitDues.Add(new VisitDue
            {
                LocationId = shops[i], StartsOn = today, EndsOn = today.AddDays(20), State = VisitDueState.Open,
                ScheduledOn = i < 2 ? day : null
            });
        }

        await db.SaveChangesAsync();

        Task<RecordAbsenceResult>[] recording = [RecordAsync(3, 5), RecordAsync(2, 4)];
        Task<ScheduleVisitResult>[] scheduling = [.. shops.Skip(2).Select(shop => ScheduleAsync(shop, "rep-a"))];
        RecordAbsenceResult[] recorded = await Task.WhenAll(recording);
        ScheduleVisitResult[] scheduled = await Task.WhenAll(scheduling);

        Assert.Equal(
            [RecordAbsenceStatus.Recorded, RecordAbsenceStatus.Overlaps], recorded.Select(result => result.Status).Order());
        PlannedAbsence saved = Assert.Single(await db.PlannedAbsences.AsNoTracking().ToListAsync());
        Assert.Equal(recorded.Single(result => result.Days is not null).Days,
            new AbsentDays(saved.StartsOn, saved.EndsOn, saved.MinutesOff));
        Assert.All(scheduled, result => Assert.True(
            result.Status is ScheduleVisitStatus.Saved or ScheduleVisitStatus.NotAllowed));
        Assert.All(await db.VisitDues.AsNoTracking().ToListAsync(), due => Assert.Null(due.ScheduledOn));

        // Two managers decide about the visits that were on the day, at the same time.
        var visits = new AbsenceVisitStore(db, new RepStore(db), TimeProvider.System);
        AbsenceDecisions affected = (await visits.FindAsync(saved.Id))!;
        int[] ids = [.. affected.Visits.Select(visit => visit.Id)];
        Assert.True(ids.Length >= 2);
        DecideVisitsResult[] results = await Task.WhenAll(
            DecideAsync(new VisitDecision(AbsenceDecision.Extend)),
            DecideAsync(new VisitDecision(AbsenceDecision.Cover, CoveringRep: new StaffMember("rep-b", "Aoife", null))));
        Assert.All(results, result => Assert.Equal((DecideVisitsStatus.Decided, ids.Length), (result.Status, result.Count)));
        await AssertDecidedAsync();

        // Absences that become one keep one decision for each visit.
        await RecordAsync(8, 9);
        Assert.Equal(RecordAbsenceStatus.Recorded,
            (await RecordAsync(1, 9, new AbsentDays(today.AddDays(1), today.AddDays(9), null))).Status);
        Assert.Single(await db.PlannedAbsences.AsNoTracking().ToListAsync());
        await AssertDecidedAsync();

        // A covering rep can do their work while another manager takes the cover back.
        var cover = new VisitDecision(AbsenceDecision.Cover, CoveringRep: new StaffMember("rep-b", "Aoife", null));
        affected = (await visits.FindAsync((await db.PlannedAbsences.AsNoTracking().SingleAsync()).Id))!;
        Assert.Equal(ids.Length, (await DecideAsync(cover)).Count);
        var calendar = new BusinessCalendar(TimeProvider.System);
        Assert.Equal(ids.Length, (await new RepHomeStore(db, calendar).ReadCoveringAsync("rep-b")).Count);
        Assert.Equal(ids.Length, await CoverageOn(db).AssignedTo("rep-b").CountAsync());

        // Aoife owns nothing in the area of another manager, so she is not one of their reps.
        var areas = new ManagedAreaStore(db);
        var teamCovers = new TeamCoverStore(db, areas, calendar);
        Assert.True((await teamCovers.ReadAsync("other-manager")).NeedsArea);
        Assert.True(await areas.SetAsync("other-manager",
            [.. (await areas.ReadChoicesAsync("other-manager")).Areas.Select(area => new PlaceKey(area.Level, area.Id))]));
        TeamCovers told = await teamCovers.ReadAsync("other-manager");
        Assert.False(told.NeedsArea);
        Assert.Empty(told.Covers);

        // The overview translates to SQL, and has the visits at the rep who covers them.
        var teamReps = new RepStore(db);
        var teamDays = new RepWorkingDayStore(db, teamReps);
        var team = new TeamVisitStore(
            db, CoverageOn(db), areas, new LocationSetupStore(db), teamDays,
            new PlannedAbsenceStore(db, teamReps, teamDays, visits, TimeProvider.System), calendar);
        await db.VisitDues.ExecuteUpdateAsync(due => due.SetProperty(d => d.EndsOn, today.AddDays(10)));
        TeamVisitOverview overview = await team.SummarizeAsync("other-manager", byRegion: false, everywhere: false);
        Assert.Equal(0, overview.Unassigned);
        Assert.Equal(ids.Length, overview.Rows.Single(row => row.RepId == "rep-b").DueSoon);
        Assert.Equal(shops.Count, Assert.Single(
            (await team.SummarizeAsync("other-manager", byRegion: true, everywhere: false)).Rows).DueSoon);
        await db.VisitDues.ExecuteUpdateAsync(due => due.SetProperty(d => d.EndsOn, today.AddDays(20)));
        var planner = new PlannerStore(
            db, new LocationSetupStore(db), new RepWorkingDayStore(db, new RepStore(db)), calendar);
        RepPlanner covering = await planner.ReadAsync("rep-b", null);
        Assert.Equal(ids.Length, covering.Locations.Count);
        Assert.All(covering.Locations, location => Assert.Equal("Colm", location.Cover?.ForRepName));
        Assert.Equal(ids.Length, (await planner.ReadAsync("rep-a", null)).HandedOver.Count);
        Task<DecideVisitsResult> takingBack = DecideAsync(new VisitDecision(AbsenceDecision.Keep));
        Task<ScheduleVisitResult>[] planning = [.. covering.Locations.Select(l => ScheduleAsync(l.Location.Id, "rep-b"))];
        Assert.Equal(ids.Length, (await takingBack).Count);
        Assert.All(await Task.WhenAll(planning), result => Assert.True(
            result.Status is ScheduleVisitStatus.Saved or ScheduleVisitStatus.NotFound));
        Assert.All(await db.VisitDues.AsNoTracking().ToListAsync(), due => Assert.Null(due.ScheduledOn));
        Assert.Empty(await CoverageOn(db).AssignedTo("rep-b").ToListAsync());

        // Once the visits have ended, the rep decides about them in two windows while they visit one of the shops.
        await db.VisitDues.ExecuteUpdateAsync(
            due => due.SetProperty(d => d.StartsOn, today.AddDays(-20)).SetProperty(d => d.EndsOn, today.AddDays(-8)));
        CycleEndDigest digest = await new CycleEndStore(db, TimeProvider.System).ReadAsync("rep-a");
        Assert.Equal(shops, digest.Waiting.Select(visit => visit.Location.Id).Order());
        await Task.WhenAll(
            SettleAsync(CycleEndDecision.KeepOverdue), SettleAsync(CycleEndDecision.Missed), VisitAsync(shops[0]));
        VisitDue[] settled = await db.VisitDues.AsNoTracking().ToArrayAsync();
        Assert.Single(settled.Where(due => due.LocationId != shops[0]).Select(due => due.State).Distinct());
        Assert.True(settled.Single(due => due.LocationId == shops[0]).State is VisitDueState.Done or VisitDueState.Missed);
        digest = await new CycleEndStore(db, TimeProvider.System).ReadAsync("rep-a");
        Assert.Empty(digest.Waiting);
        Assert.InRange(digest.Decided.Count, shops.Count - 1, shops.Count);

        async Task SettleAsync(CycleEndDecision decision)
        {
            await using OrderingDbContext own = CreateRetryingContext();
            await new CycleEndStore(own, TimeProvider.System).SettleAsync(
                "rep-a", [.. digest.Waiting.Select(visit => new VisitSettlement(visit.Id, decision))], onlyWaiting: true);
        }

        async Task VisitAsync(int shop)
        {
            await using OrderingDbContext own = CreateRetryingContext();
            SaveCallResult call = await new CallStore(
                own, CoverageOn(own), new RepProductStore(own, TimeProvider.System), TimeProvider.System).SaveAsync(
                shop, "rep-a", new CallSubmission(Guid.NewGuid(), CallChannel.InPerson, "New range", [], []));
            Assert.Equal(SaveCallStatus.Saved, call.Status);
        }

        async Task AssertDecidedAsync()
        {
            AbsenceVisit[] decided = await db.AbsenceVisits.AsNoTracking().ToArrayAsync();
            Assert.Equal(ids.Order(), decided.Select(visit => visit.VisitDueId).Order());
            Assert.Single(decided.Select(visit => visit.Decision).Distinct());
            foreach (VisitDue due in await db.VisitDues.AsNoTracking().Where(due => ids.Contains(due.Id)).ToListAsync())
                Assert.Equal(
                    decided.Single(visit => visit.VisitDueId == due.Id).ExtendedTo ?? today.AddDays(20), due.EndsOn);
        }

        async Task<DecideVisitsResult> DecideAsync(VisitDecision decision)
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await new AbsenceVisitStore(own, new RepStore(own), TimeProvider.System)
                .DecideAsync(affected.Id, affected.Days, ids, decision, onlyUndecided: false, "manager");
        }

        async Task<RecordAbsenceResult> RecordAsync(int first, int last, AbsentDays? extended = null)
        {
            await using OrderingDbContext own = CreateRetryingContext();
            var reps = new RepStore(own);
            return await new PlannedAbsenceStore(
                    own,
                    reps,
                    new RepWorkingDayStore(own, reps),
                    new AbsenceVisitStore(own, reps, TimeProvider.System),
                    TimeProvider.System)
                .RecordAsync(rep, new AbsentDays(today.AddDays(first), today.AddDays(last), null), extended, "manager");
        }

        async Task<ScheduleVisitResult> ScheduleAsync(int shop, string repId)
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await new VisitScheduleStore(own, CoverageOn(own), TimeProvider.System)
                .SetDayAsync(shop, repId, null, day, isLateConfirmed: false);
        }

        static CoverageStore CoverageOn(OrderingDbContext context) =>
            new(context, new GeographyStore(context), new RepStore(context), TimeProvider.System);
    }

    /// <summary>As the application connects, so that a change that lost a deadlock starts again.</summary>
    [Fact]
    public async Task Should_KeepOneConflict_When_ATabletSendsItsMoveSeveralTimesAtOnce()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int shop = (await customers.AddLocationAsync(customer, "Murphy's", town)).Location!.Id;
        var rep = new StaffMember("rep-a", "Colm", null);
        Assert.Equal(AssignStatus.Assigned, await new CoverageStore(
            db, geography, new RepStore(db), TimeProvider.System).AssignAsync(
            new PlaceKey(CoverageLevel.County, county), rep, "manager", [new ExpectedMove(null, 1)]));
        Assert.True(await new ManagedAreaStore(db).SetAsync("manager", [new PlaceKey(CoverageLevel.Region, region)]));
        DateOnly today = new BusinessCalendar(TimeProvider.System).Today;
        VisitDue visit = new()
        {
            LocationId = shop, StartsOn = today, EndsOn = today.AddDays(2), State = VisitDueState.Open, ScheduledOn = today
        };
        RepSnapshot snapshot = new()
        {
            Id = Guid.NewGuid(), RepId = rep.Id, TakenAtUtc = DateTimeOffset.UtcNow, LocationIds = [shop]
        };
        db.AddRange(visit, snapshot);
        await db.SaveChangesAsync();
        var move = new CapturedMove(
            Guid.NewGuid(), new OfflineCapture(snapshot.Id, DateTimeOffset.UtcNow), null, today, today.AddDays(5),
            [new SeenVisit(visit.Id, today, today.AddDays(6))]);

        CapturedMoveResult[] results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SendAsync()));

        Assert.All(results, result => Assert.Equal([ScheduleConflictReason.WindowMoved], result.Saved!.Conflicts));
        Assert.Single(results.Select(result => result.Saved!.Id).Distinct());
        ScheduleConflictSummary open = Assert.Single((await ListAsync()).Open);
        Assert.Equal((today.AddDays(5), today, "Colm"), (open.Day, open.ScheduledOn!.Value, open.MakerName));

        // The visit goes, for instance because the plan changed. That settles the conflict once, and the history stays.
        await db.VisitDues.Where(due => due.Id == visit.Id).ExecuteDeleteAsync();
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => ListAsync()));
        ScheduleConflicts listed = await ListAsync();
        Assert.Empty(listed.Open);
        Assert.Equal(ScheduleConflictEnd.WindowMoved, Assert.Single(listed.Resolved).End!.How);

        async Task<CapturedMoveResult> SendAsync()
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await new CapturedMoveStore(
                    own, new ScheduleConflictStore(own, new ManagedAreaStore(own), TimeProvider.System), TimeProvider.System)
                .SaveAsync(shop, rep.Id, move);
        }

        async Task<ScheduleConflicts> ListAsync()
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await new ScheduleConflictStore(own, new ManagedAreaStore(own), TimeProvider.System)
                .ListAsync("manager", everywhere: false, page: 1);
        }
    }

    [Fact]
    public async Task Should_CreateAndCompleteOneVisit_When_CopiesOfAOneOffRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int shop = (await customers.AddLocationAsync(customer, "Murphy's", town)).Location!.Id;
        StaffMember colm = new("colm", "Colm", null);
        Assert.Equal(AssignStatus.Assigned, await CoverageOn(db).AssignAsync(
            new PlaceKey(CoverageLevel.Location, shop), colm, "manager", [new ExpectedMove(null, 1)]));
        DateOnly today = new BusinessCalendar(TimeProvider.System).Today;
        db.VisitDues.Add(new VisitDue
        {
            LocationId = shop, StartsOn = today.AddDays(-2), EndsOn = today.AddDays(4), State = VisitDueState.Open
        });
        await db.SaveChangesAsync();
        var entry = new OneOffEntry(
            Guid.NewGuid(), colm, colm.Id, today, today.AddDays(10), "Range order closes", 1, today.AddDays(2), 45);

        CreateOneOffResult[] created = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await OneOffsOn(own).CreateAsync(shop, entry, "manager");
        }));

        Assert.Equal(CreateOneOffStatus.Created, created[0].Status);
        Assert.All(created, result => Assert.Equal(created[0], result));
        int id = created[0].Id!.Value;

        // Every page that lists visits reads both from SQL Server, and the rep plans them apart.
        var calendar = new BusinessCalendar(TimeProvider.System);
        var home = new RepHomeStore(db, calendar);
        Assert.Equal([null, id], (await home.ReadUpcomingAsync(colm.Id)).Select(visit => visit.Due.OneOff?.Id));
        Assert.Equal(2, (await OneOffsOn(db).ReadFormAsync(shop))!.VisitsDue.Count);
        var schedule = new VisitScheduleStore(db, CoverageOn(db), TimeProvider.System);
        foreach (int? oneOffId in new int?[] { null, id })
            Assert.Equal(
                ScheduleVisitStatus.Saved,
                (await schedule.SetDayAsync(shop, colm.Id, null, today, isLateConfirmed: false, oneOffId)).Status);
        Assert.Equal(1, (await schedule.MoveInSequenceAsync(
            new VisitStop(shop, id), colm.Id, today, new VisitStop(shop)))!.Number);
        Assert.Equal([id, null], (await home.ReadTodayAsync(colm.Id)).Visits.Select(visit => visit.Due.OneOff?.Id));

        // The tablet sends another sequence twice at once.
        var snapshot = new RepSnapshot
        {
            Id = Guid.NewGuid(), RepId = colm.Id, TakenAtUtc = TimeProvider.System.GetUtcNow(), LocationIds = [shop]
        };
        db.RepSnapshots.Add(snapshot);
        await db.SaveChangesAsync();
        var sequence = new CapturedSequence(
            new OfflineCapture(snapshot.Id, TimeProvider.System.GetUtcNow()), today, [new VisitStop(shop), new VisitStop(shop, id)]);
        SavedCapture?[] sequenced = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await new CapturedSequenceStore(own, TimeProvider.System).SaveAsync(colm.Id, sequence);
        }));
        Assert.All(sequenced, saved => Assert.Empty(saved!.Changes));
        Assert.Equal([null, id], (await home.ReadTodayAsync(colm.Id)).Visits.Select(visit => visit.Due.OneOff?.Id));
        var workingDays = new RepWorkingDayStore(db, new RepStore(db));
        Assert.Equal(2, (await new PlannerStore(db, new LocationSetupStore(db), workingDays, calendar)
            .ReadAsync(colm.Id, null)).Locations.Count);
        Assert.Empty((await new CycleEndStore(db, TimeProvider.System).ReadAsync(colm.Id)).Waiting);

        // Two devices record a call for it. Only one of them made the visit.
        SaveCallResult[] calls = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await new CallStore(
                    own, CoverageOn(own), new RepProductStore(own, TimeProvider.System), TimeProvider.System)
                .SaveAsync(shop, colm.Id, new CallSubmission(Guid.NewGuid(), CallChannel.InPerson, "Pitched", [], [])
                {
                    OneOffVisitId = id
                });
        }));
        Assert.Equal([SaveCallStatus.Saved, SaveCallStatus.VisitChanged], calls.Select(call => call.Status).Order());
        Assert.Equal(
            [VisitDueState.Open, VisitDueState.Done],
            await db.VisitDues.AsNoTracking().OrderBy(due => due.IsOneOff).Select(due => due.State).ToListAsync());

        static OneOffStore OneOffsOn(OrderingDbContext context) => new(
            context, new RepStore(context), new LocationSetupStore(context),
            new VisitDueStore(context, TimeProvider.System), TimeProvider.System);

        static CoverageStore CoverageOn(OrderingDbContext context) =>
            new(context, new GeographyStore(context), new RepStore(context), TimeProvider.System);
    }

    [Fact]
    public async Task Should_ReadEachRepsOwnDay_When_SubjectIdsDifferOnlyByCase()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int location = (await customers.AddLocationAsync(customer, "Murphy's Rathdrum", town)).Location!.Id;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (string rep in new[] { "rep-a", "REP-A" })
        {
            // EF Core tracks keys without regard to case, so each rep needs a context of their own.
            await using OrderingDbContext own = CreateContext();
            await new RepStore(own).SaveAsync(new StaffMember(rep, rep, null));
            var call = new Call
            {
                SubmissionId = Guid.NewGuid(),
                LocationId = location, RepId = rep, Channel = CallChannel.InPerson, CapturedAtUtc = now
            };
            own.LocationOrders.Add(new LocationOrder
            {
                LocationId = location, RepId = rep, Call = call, State = LocationOrderState.Draft, CapturedAtUtc = now
            });
            await own.SaveChangesAsync();
        }

        LocationOrder expected = await db.LocationOrders.AsNoTracking().SingleAsync(order => order.RepId == "rep-a");

        RepDay day = await new RepHomeStore(db, new BusinessCalendar(TimeProvider.System)).ReadTodayAsync("rep-a");

        RecordedActivity activity = Assert.Single(day.Activities);
        Assert.Equal(CallChannel.InPerson, activity.Channel);
        Assert.Equal([new RecordedOrder(expected.Id, LocationOrderState.Draft)], activity.Orders);
    }

    [Fact]
    public async Task Should_RecordTheCallOnce_When_CopiesOfItRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int location = (await customers.AddLocationAsync(customer, "Murphy's Rathdrum", town)).Location!.Id;
        Assert.Equal(AssignStatus.Assigned, await CoverageOn(db).AssignAsync(
            new PlaceKey(CoverageLevel.County, county),
            new StaffMember("rep-a", "Colm", null),
            "manager",
            [new ExpectedMove(null, 1)]));
        await new CatalogStore(db, TimeProvider.System).TryAddAsync("PLA-1", "Fabric Plasters", 2m);
        RepProduct product = Assert.Single(
            (await new RepProductStore(db, TimeProvider.System).SearchAsync("rep-a", "pla-1 PLASTERS")).Items);
        var submission = new CallSubmission(
            Guid.NewGuid(), CallChannel.Phone, "New range", [new StockEntry(product.Id, null, true)],
            [new OrderEntry(product.Id, 4)]);

        SaveCallResult[] results = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await new CallStore(own, CoverageOn(own), new RepProductStore(own, TimeProvider.System), TimeProvider.System)
                .SaveAsync(location, "rep-a", submission);
        }));

        Call call = await db.Calls.AsNoTracking().Include(c => c.StockLines)
            .Include(c => c.Orders).ThenInclude(order => order.Lines).SingleAsync();
        Assert.All(results, result => Assert.Equal(new SaveCallResult(SaveCallStatus.Saved, call.Id), result));
        Assert.Equal(product.Id, Assert.Single(call.StockLines).ProductId);
        Assert.Equal(4, Assert.Single(Assert.Single(call.Orders).Lines).Quantity);

        // Changing a draft and submitting it at the same moment must not submit a line that nobody reviewed.
        int draft = Assert.Single(call.Orders).Id;
        ReviewedLine[] reviewed = [new(product.Id, 4, 2m)];
        DraftOrderResult[] changes = await Task.WhenAll(Enumerable.Range(0, 8).Select(async i =>
        {
            await using OrderingDbContext own = CreateContext();
            DraftOrderStore orders = StoreOn(own);
            return i % 2 == 0
                ? await orders.SubmitAsync(location, "rep-a", draft, reviewed)
                : await orders.SetLineAsync(new SetLineRequest(location, "rep-a", draft, new OrderEntry(product.Id, 9)));
        }));
        LocationOrder settled = await db.LocationOrders.AsNoTracking().Include(order => order.Lines).SingleAsync();
        LocationOrderLine only = Assert.Single(settled.Lines);
        Assert.Equal(
            settled.State == LocationOrderState.Pending ? (4, 2m) : (9, (decimal?)null), (only.Quantity, only.UnitPrice));
        Assert.All(changes, change => Assert.Contains(
            change.Status, new[] { DraftOrderStatus.Done, DraftOrderStatus.Closed, DraftOrderStatus.Changed }));

        // A cancelled order never takes an edit that arrives with the cancellation, and a deleted one is gone.
        int pending = (await StoreOn(db).StartAsync(location, "rep-a", Guid.NewGuid(), new OrderEntry(product.Id, 4)))
            .OrderId!.Value;
        await StoreOn(db).SubmitAsync(location, "rep-a", pending, reviewed);
        DraftOrderResult[] endings = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            await using OrderingDbContext own = CreateContext();
            return i % 2 == 0
                ? await StoreOn(own).CancelAsync(location, "rep-a", pending)
                : await StoreOn(own).SetLineAsync(
                    new SetLineRequest(location, "rep-a", pending, new OrderEntry(product.Id, 10 + i), LocationOrderState.Pending));
        }));
        Assert.All(endings.Where((_, i) => i % 2 == 0), ending => Assert.Equal(DraftOrderStatus.Done, ending.Status));
        Assert.Equal(LocationOrderState.Cancelled,
            (await db.LocationOrders.AsNoTracking().SingleAsync(order => order.Id == pending)).State);
        int unwanted = (await StoreOn(db).StartAsync(location, "rep-a", Guid.NewGuid(), new OrderEntry(product.Id, 4)))
            .OrderId!.Value;
        await StoreOn(db).RemoveLineAsync(location, "rep-a", unwanted, product.Id);
        Assert.Equal(DraftOrderStatus.Done, (await StoreOn(db).DeleteAsync(location, "rep-a", unwanted)).Status);

        // Copies of the request that starts an order start one.
        Guid startId = Guid.NewGuid();
        DraftOrderResult[] starts = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            await using OrderingDbContext own = CreateContext();
            return await StoreOn(own).StartAsync(location, "rep-a", startId, new OrderEntry(product.Id, 1));
        }));
        Assert.Equal(DraftOrderStatus.Done, Assert.Single(starts.Distinct()).Status);
        Assert.NotNull((await StoreOn(db).ReadAsync(location, "rep-a", starts[0].OrderId)).Order);

        // What was saved reads back, with the state that each order settled in.
        var records = new SavedRecordStore(db, CoverageOn(db), new RepProductStore(db, TimeProvider.System), TestCutOff.FarAway());
        SavedCallRecord savedCall = (await records.ReadCallAsync(location, "rep-a", call.Id))!;
        Assert.Equal("New range", savedCall.PitchNotes);
        Assert.Equal([new RecordedOrder(draft, settled.State)], savedCall.Orders);
        Assert.Equal(new SavedProduct(product.Sku, product.Name), Assert.Single(savedCall.Stock).Product);
        SavedOrderRecord savedOrder = (await records.ReadOrderAsync(location, "rep-a", pending))!;
        Assert.Equal((LocationOrderState.Cancelled, null), (savedOrder.State, savedOrder.Call));
        Assert.Equal(2m, Assert.Single(savedOrder.Lines).UnitPrice);

        // The suggested list and the category filter use queries that only SQL Server can prove.
        db.LocationOrders.Add(new LocationOrder
        {
            LocationId = location,
            RepId = "rep-a",
            State = LocationOrderState.Accepted,
            CapturedAtUtc = DateTimeOffset.UtcNow,
            Lines = [new LocationOrderLine { ProductId = product.Id, Quantity = 3 }]
        });
        db.Calls.Add(new Call
        {
            SubmissionId = Guid.NewGuid(),
            LocationId = location,
            RepId = "rep-a",
            Channel = CallChannel.InPerson,
            CapturedAtUtc = DateTimeOffset.UtcNow,
            StockLines = [new CallStockLine { ProductId = product.Id, Count = 5, IsLow = false }]
        });
        await db.SaveChangesAsync();
        int category = (await new CategoryStore(db).AddAsync("First aid", null)).Category!.Id;
        await db.CatalogItems.ExecuteUpdateAsync(item => item.SetProperty(i => i.CategoryId, category));
        var products = new RepProductStore(db, TimeProvider.System);
        SuggestedStock suggested = (await new StockSuggestionStore(db, CoverageOn(db), products)
            .ReadAsync(location, "rep-a"))!;
        Assert.Equal(
            [new SuggestedProduct(product.Id, product.Sku, product.Name, true, 5, UnitOfMeasure.Each, false, true)], suggested.Items);
        Assert.Equal(category, Assert.Single(await products.ReadCategoriesAsync("rep-a")).Id);
        Assert.Equal([product], (await products.SearchAsync("rep-a", "plasters", category)).Items);

        // What a follow-up counts is the current reading, and the first call keeps what it said.
        int range = (await new ProductRangeStore(db).CreateAsync("Summer", new HashSet<Guid> { product.Id })).Range!.Id;
        var visit = new CallSubmission(
            Guid.NewGuid(), CallChannel.InPerson, "Visit", [new StockEntry(product.Id, null, false)], [])
        {
            CompetitorNotes =
            [
                new CompetitorNoteEntry("Cheaper", CompetitorNoteLink.Products, [product.Id], null),
                new CompetitorNoteEntry("New stand", CompetitorNoteLink.Category, [], category),
                new CompetitorNoteEntry("Half price", CompetitorNoteLink.Range, [], null, range)
            ]
        };
        var calls = new CallStore(db, CoverageOn(db), new RepProductStore(db, TimeProvider.System), TimeProvider.System);
        int visited = (await calls.SaveAsync(location, "rep-a", visit)).CallId!.Value;
        var suggestions = new StockSuggestionStore(db, CoverageOn(db), new RepProductStore(db, TimeProvider.System));
        Assert.Single((await suggestions.ReadFollowUpAsync(location, "rep-a", visited))!.NotChecked);
        int added = (await calls.SaveAsync(location, "rep-a", new CallSubmission(
            Guid.NewGuid(), CallChannel.Phone, null, [new StockEntry(product.Id, 3, true)], [], visited))).CallId!.Value;
        Assert.Empty((await suggestions.ReadFollowUpAsync(location, "rep-a", added))!.NotChecked);
        Assert.Equal(3, Assert.Single((await suggestions.ReadAsync(location, "rep-a"))!.Items).LastCount);
        Assert.Equal(3, Assert.Single((await StoreOn(db).ReadAsync(location, "rep-a", null)).Order!.Low!.Items).Count);
        SavedCallRecord followedUp = (await records.ReadCallAsync(location, "rep-a", visited))!;
        Assert.Null(Assert.Single(followedUp.Stock).Count);
        Assert.Equal(added, Assert.Single(followedUp.FollowUps).Id);
        Assert.Equal(["Cheaper", "New stand", "Half price"], followedUp.CompetitorNotes.Select(note => note.Text));
        Assert.Equal(product.Name, Assert.Single(followedUp.CompetitorNotes[0].Products)!.Name);
        Assert.Equal(["First aid"], followedUp.CompetitorNotes[1].CategoryPath);
        Assert.Equal(new SavedNoteRange("Summer", false), followedUp.CompetitorNotes[2].Range);
        Assert.Equal(CorrectCallStatus.Corrected, await new CallCorrectionStore(db, new RepProductStore(db, TimeProvider.System)).CorrectAsync(
            location, "rep-a", visited, new CallCorrection(0, CallChannel.InPerson, "Visit", [])
            {
                CompetitorNotes = [new CompetitorNoteText(2, "Bigger stand")]
            }));
        Assert.Equal("Bigger stand", (await db.CompetitorNotes.AsNoTracking().SingleAsync()).Text);

        // One of several different corrections is saved whole, and the others are told.
        CorrectCallStatus[] corrections = await Task.WhenAll(Enumerable.Range(0, 8).Select(async i =>
        {
            await using OrderingDbContext own = CreateContext();
            return await new CallCorrectionStore(own, new RepProductStore(own, TimeProvider.System)).CorrectAsync(
                location,
                "rep-a",
                call.Id,
                new CallCorrection(0, CallChannel.Phone, $"Range {i}", i % 2 == 0 ? [] : [new StockEntry(product.Id, i, true)]));
        }));
        int winner = Assert.Single(Enumerable.Range(0, 8), i => corrections[i] == CorrectCallStatus.Corrected);
        Assert.Equal(7, corrections.Count(status => status == CorrectCallStatus.Changed));
        Call corrected = await db.Calls.AsNoTracking().Include(c => c.StockLines)
            .SingleAsync(c => c.Id == call.Id);
        Assert.Equal(($"Range {winner}", 1), (corrected.PitchNotes, corrected.Revision));
        Assert.Equal(winner % 2 == 0 ? [] : [winner], corrected.StockLines.Select(line => line.Count!.Value));

        static DraftOrderStore StoreOn(OrderingDbContext context) =>
            new(context, CoverageOn(context), new RepProductStore(context, TimeProvider.System), TestCutOff.FarAway(), TimeProvider.System);

        static CoverageStore CoverageOn(OrderingDbContext context) =>
            new(context, new GeographyStore(context), new RepStore(context), TimeProvider.System);
    }
}
