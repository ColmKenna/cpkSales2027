using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Prospecting;
using Sales.Api.Features.Visits;

namespace Sales.Platform.IntegrationTests.SqlServer;

/// <summary>Covers leads, prospects and campaigns, on SQL Server.</summary>
public sealed class ProspectingSqlServerTests(OrderingSqlServer sqlServer) : OrderingSqlServerTestBase(sqlServer)
{
    [Fact]
    public async Task Should_SaveOneLead_When_TheSameRequestsRace()
    {
        await MigrateAsync();
        var entry = new LeadEntry(Guid.NewGuid(), "New chemist, Main Street Arklow", "Seen from the car", null);

        LeadSummary?[] saved = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await Leads(own).CaptureAsync("colm", entry);
        }));

        await using OrderingDbContext db = CreateContext();
        LeadSummary lead = Assert.Single((await Leads(db).ListAsync("colm")).Leads);
        Assert.All(saved, one => Assert.Equal(lead, one));

        // Subject ids that differ only in letter case are different people.
        Assert.Empty((await Leads(db).ListAsync("Colm")).Leads);

        Assert.True((await Leads(db).FollowUpAsync("colm", lead.Id)).IsSaved);
        Assert.Null((await Leads(db).CloseAsync("Colm", lead.Id, "Not mine")).Lead);
        Assert.Equal(LeadState.Dead, (await Leads(db).CloseAsync("colm", lead.Id, "Unit never opened")).Lead!.State);

        static LeadStore Leads(OrderingDbContext db) =>
            new(db, TimeProvider.System, Options.Create(new LeadOptions()));
    }

    [Fact]
    public async Task Should_SaveOneProspectOrCloseTheLead_When_TheRequestsRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int wicklow = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int arklow = (await geography.AddAsync("Arklow", region, wicklow)).Place!.Id;
        LeadSummary lead = await CaptureAsync(), contested = await CaptureAsync();
        Assert.Equal(arklow, Assert.Single((await Prospects(db).StartAsync("colm", lead.Id))!.Towns.Items).Id);

        var entry = new ProspectEntry(
            Guid.NewGuid(), lead.Id, "Main Street Pharmacy", arklow, Susceptibility.High, null, null)
        {
            Position = new PositionReading(new GeoPosition(52.79413333333333, -6.164912345678901), 12.345678)
        };
        CreateProspectResult[] saved = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await Prospects(own).CreateAsync("colm", entry);
        }));
        Assert.All(saved, one => Assert.Equal((CreateProspectStatus.Created, saved[0].Prospect), (one.Status, one.Prospect)));
        Assert.Equal(1, await db.Prospects.CountAsync());

        // Without a lead nothing but the submission id keeps the copies apart, and two reps can save one shop at once.
        ProspectEntry walkIn = entry with { SubmissionId = Guid.NewGuid(), LeadId = null, Name = "Harbour Chemist" };
        CreateProspectResult[] both = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await Prospects(own).CreateAsync(i % 2 == 0 ? "colm" : "aoife", walkIn);
        }));
        Assert.All(both, one => Assert.Equal(CreateProspectStatus.Created, one.Status));
        Assert.Equal(3, await db.Prospects.CountAsync());
        DuplicateMatch match = await db.DuplicateMatches.SingleAsync();
        Assert.Equal(
            both.Select(one => one.Prospect!.Id).Distinct().Order(), [match.EarlierProspectId!.Value, match.ProspectId]);

        // Copies of one change to the susceptibility add it once, and of two different completions one is saved.
        int walkedIn = both[0].Prospect!.Id;
        ProspectRating?[] ratings = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await Prospects(own).RateAsync("colm", walkedIn, Susceptibility.Low, "Owner changed");
        }));
        Assert.All(ratings, rating => Assert.Equal(Susceptibility.Low, rating!.Susceptibility));
        CompleteProspectResult[] completions = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await Prospects(own).CompleteAsync("colm", walkedIn, 0, new ProspectDetails($"{i % 2} Main Street", null, null));
        }));
        Assert.Equal(3, completions.Count(completion => completion.Status == CompleteProspectStatus.Saved));
        Assert.Equal(3, completions.Count(completion => completion.Status == CompleteProspectStatus.DetailsChanged));
        ProspectRecord completed = (await Prospects(db).FindAsync("colm", walkedIn))!;
        Assert.Equal((1, 2), (completed.Revision, completed.Ratings.Count));

        // Only one of these decisions is saved.
        DuplicateReview review = (await Duplicates(db).FindAsync(match.ProspectId))!;
        Assert.Equal(match.Id, Assert.Single(review.Prospects).MatchId);
        Assert.Equal(1, (await Duplicates(db).ListWaitingAsync()).Count);
        DecideDuplicateStatus[] decisions = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await Duplicates(own).DecideAsync(match.ProspectId, "office", new DuplicateDecision(
                DuplicateOutcome.Merged, [match.Id], match.Id, null, i % 2 == 0 ? match.ProspectId : match.EarlierProspectId));
        }));
        Assert.Equal(3, decisions.Count(decision => decision == DecideDuplicateStatus.Decided));
        Assert.Equal(3, decisions.Count(decision => decision == DecideDuplicateStatus.Changed));
        Assert.Equal(1, await db.Prospects.CountAsync(p => p.MergedIntoId != null && p.Outcome == DuplicateOutcome.Merged));
        Assert.Equal(0, (await Duplicates(db).ListWaitingAsync()).Count);

        // Handing a location over and deciding that the prospect is new exclude each other too.
        var customers = new CustomerStore(db);
        int location = (await customers.AddLocationAsync(
            (await customers.AddAsync("Kavanagh"))!.Id, "Kavanagh Pharmacy", arklow)).Location!.Id;
        await new RepStore(db).SaveAsync(new StaffMember("colm", "Colm", null));
        int lapsed = (await Prospects(db).CreateAsync(
            "colm", walkIn with { SubmissionId = Guid.NewGuid(), Name = "Kavanagh Chemist" })).Prospect!.Id;
        LocationMatch account = Assert.Single((await Duplicates(db).FindAsync(lapsed))!.Locations);
        Assert.Equal(new OrderingPattern(null, null), account.Orders);
        decisions = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await Duplicates(own).DecideAsync(lapsed, "office", i % 2 == 0
                ? new DuplicateDecision(DuplicateOutcome.HandedOver, [account.MatchId], account.MatchId)
                : new DuplicateDecision(DuplicateOutcome.New, [account.MatchId]));
        }));
        Assert.Equal(3, decisions.Count(decision => decision == DecideDuplicateStatus.Decided));
        bool isHandedOver = await db.OwnersNow().AnyAsync(owner => owner.Location.Id == location && owner.RepId == "colm");
        Assert.Equal(isHandedOver, (await Prospects(db).FindAsync("colm", lapsed))!.Outcome?.Location?.Id == location);

        // A prospect gets one location, and becomes a customer once, however many ask, on the website or with a tablet.
        int toOrder = saved[0].Prospect!.Id;
        Guid sent = await db.Prospects.Where(p => p.Id == toOrder).Select(p => p.SubmissionId).SingleAsync();
        int?[] opened = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            var locations = new ProspectLocationStore(
                own, new CoverageStore(own, new GeographyStore(own), new RepStore(own), TimeProvider.System), new RepStore(own));
            var colm = new StaffMember("colm", "Colm", null);
            return i % 2 == 0
                ? (await locations.OpenAsync(colm, toOrder)).LocationId
                : (await locations.FindPlaceAsync(colm, sent))?.LocationId;
        }));
        int ordered = Assert.Single(opened.Distinct())!.Value;
        db.LocationOrders.Add(new LocationOrder
        {
            LocationId = ordered, RepId = "colm", State = LocationOrderState.Accepted,
            CapturedAtUtc = DateTimeOffset.UtcNow, SubmittedAtUtc = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        int[] converted = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return await own.ConvertProspectsAsync(DateTimeOffset.UtcNow, CancellationToken.None);
        }));
        Assert.Equal(1, converted.Sum());
        Assert.False(await db.Locations.Where(l => l.Id == ordered).Select(l => l.Customer.IsProspect).SingleAsync());

        // Only one of these can have the lead: two different prospects, or closing it.
        bool[] won = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            await using OrderingDbContext own = CreateRetryingContext();
            return i % 2 == 0
                ? (await Leads(own).CloseAsync("colm", contested.Id, $"Reason {i}")).IsSaved
                : (await Prospects(own).CreateAsync(
                    "colm", entry with { SubmissionId = Guid.NewGuid(), LeadId = contested.Id })).Prospect is not null;
        }));
        Assert.Single(won, isWinner => isWinner);
        LeadSummary after = (await Leads(db).FindAsync("colm", contested.Id))!;
        Assert.Equal(after.Prospect is null, after.State == LeadState.Dead);

        async Task<LeadSummary> CaptureAsync() => (await Leads(db).CaptureAsync(
            "colm", new LeadEntry(Guid.NewGuid(), "New chemist, Main Street Arklow", "Seen from the car", null)))!;

        OrderingDbContext CreateRetryingContext() => new(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
            .Options);

        static LeadStore Leads(OrderingDbContext db) =>
            new(db, TimeProvider.System, Options.Create(new LeadOptions()));

        static DuplicateStore Duplicates(OrderingDbContext db) => new(
            db,
            TimeProvider.System,
            new CoverageStore(db, new GeographyStore(db), new RepStore(db), TimeProvider.System),
            Prospects(db));

        static ProspectStore Prospects(OrderingDbContext db) =>
            new(
                db, TimeProvider.System, Leads(db), new GeographyStore(db), new RepProductStore(db, TimeProvider.System));
    }

    [Fact]
    public async Task Should_CreateOneFullCampaign_When_CopiesOfItRace()
    {
        await MigrateAsync();
        await using OrderingDbContext db = CreateContext();
        var geography = new GeographyStore(db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        int customer = (await new CustomerStore(db).AddAsync("Murphy Group"))!.Id;
        db.Locations.AddRange(Enumerable.Range(0, CampaignRules.MaxLocations).Select(i => new Location
        {
            CustomerId = customer, TownId = town, Name = $"Murphy's {i:D4}", NormalizedName = $"MURPHY'S {i:D4}"
        }));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        int[] shops = await db.Locations.OrderBy(l => l.Id).Select(l => l.Id).ToArrayAsync();
        StaffMember colm = new("colm", "Colm", null), aoife = new("aoife", "Aoife", null);
        CoverageStore coverage = CoverageOn(db);
        Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, shops[0]), colm, "manager", [new ExpectedMove(null, 1)]));

        // Aoife is a Specialist in the first shop and gets that visit. The others have no rep, so they become Colm's.
        await db.Locations.Where(l => l.Id == shops[0])
            .ExecuteUpdateAsync(l => l.SetProperty(x => x.Name, "Specialist's shop"));
        var specialists = new SpecialistStore(
            db, new RepStore(db), new RepProductStore(db, TimeProvider.System), TimeProvider.System);
        await specialists.AssignAsync(
            aoife, (await specialists.ResolveAsync([new ScopeGroupEntry("Murphy Group", null, null, null, [])])).Groups, "manager");
        HashSet<string> reps = [colm.Id, aoife.Id];
        DateOnly today = new BusinessCalendar(TimeProvider.System).Today;
        CampaignChoices choices = await StoreOn(db).FindLocationsAsync(
            "manager", new CampaignFilter("murphy", false, region, county, null, null, null), reps);
        Assert.Equal((shops.Length, shops.Length), (choices.Matching, choices.Locations.Count));
        Assert.All(choices.Locations, item => Assert.Equal(aoife.Id, Assert.Single(item.Specialists).Id));
        var entry = new CampaignEntry(
            Guid.NewGuid(), "Autumn range launch", today, today.AddDays(14), "Order deadline", 1,
            [("Accepted", true), ("Closed", false)], null,
            [.. shops.Select((id, i) => new CampaignVisitEntry(id, i == 0 ? aoife : colm, AssignsLocation: i > 0))]);

        CreateCampaignResult[] results = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await StoreOn(own).CreateAsync(entry, reps, "manager");
        }));

        CreateCampaignResult first = results[0];
        Assert.Equal(CreateCampaignStatus.Created, first.Status);
        Assert.All(results, result => Assert.Equal(first, result));
        CampaignDetails details = (await StoreOn(db).FindAsync(first.Id!.Value))!;
        Assert.Equal((shops.Length, shops.Length), (details.Campaign.Progress.Visits, details.Visits.Count));
        Assert.Single(details.Visits, visit => visit.RepName == "Aoife");
        Assert.Equal(shops.Length, await coverage.OwnedBy(colm.Id).CountAsync());
        Assert.Equal(shops.Length, await db.TerritoryAssignments.CountAsync());

        // Every page that lists visits reads them from SQL Server.
        var calendar = new BusinessCalendar(TimeProvider.System);
        var home = new RepHomeStore(db, calendar);
        Assert.Equal(shops.Length - 1, (await home.ReadUpcomingAsync(colm.Id)).Count);
        UpcomingVisit routed = Assert.Single(await home.ReadUpcomingAsync(aoife.Id));
        Assert.Equal((shops[0], "Order deadline"), (routed.LocationId, routed.Due.Campaign?.ReasonType?.Name));
        await db.VisitDues.ExecuteUpdateAsync(due => due.SetProperty(d => d.ScheduledOn, today));
        Assert.Equal(
            "Autumn range launch",
            Assert.Single(Assert.Single((await home.ReadTodayAsync(aoife.Id)).Visits).Campaigns).Name);
        var workingDays = new RepWorkingDayStore(db, new RepStore(db));
        Assert.Single((await new PlannerStore(db, new LocationSetupStore(db), workingDays, calendar)
            .ReadAsync(aoife.Id, null)).Locations);
        Assert.Empty((await new CycleEndStore(db, TimeProvider.System).ReadAsync(aoife.Id)).Waiting);

        // A manager extends all of it, and cancels all but one visit.
        db.ChangeTracker.Clear();
        var changes = new CampaignChangeStore(db, TimeProvider.System);
        Assert.Equal(
            new ExtendCampaignResult(ExtendCampaignStatus.Extended, shops.Length),
            await changes.ExtendAsync(first.Id.Value, today.AddDays(14), today.AddDays(21)));
        Assert.Equal(
            new CancelledVisits(shops.Length - 1, 0),
            await changes.CancelAsync(first.Id.Value, [.. details.Visits.Skip(1).Select(visit => visit.Id)], "manager"));
        Assert.Equal(
            (today.AddDays(21), new CampaignProgress(1, 0, 0, 0, shops.Length - 1)),
            Assert.Single((await StoreOn(db).ListAsync(null)).Items) is var item ? (item.EndsOn, item.Progress) : default);

        // Copies of the call that completes the visit which is left. The others find the first one.
        CampaignVisit left = details.Visits[0];
        int accepted = await db.CampaignOutcomes.Where(outcome => outcome.CompletesVisit).Select(o => o.Id).SingleAsync();
        CallSubmission submission =
            new(Guid.NewGuid(), CallChannel.InPerson, null, [], []) { OutcomeIds = [accepted] };
        SaveCallResult[] saved = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var own = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
                .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
                .Options);
            return await CallsOn(own).SaveAsync(left.Location.Id, colm.Id, submission);
        }));
        Assert.Equal(SaveCallStatus.Saved, saved[0].Status);
        Assert.All(saved, result => Assert.Equal(saved[0], result));
        CampaignVisit made = (await StoreOn(db).FindAsync(first.Id.Value))!.Visits.Single(visit => visit.Id == left.Id);
        Assert.Equal((VisitDueState.Done, accepted), (made.State, made.OutcomeId));
        Assert.False(Assert.Single((await CallsOn(db).ReadCampaignsAsync(left.Location.Id, colm.Id, [accepted]))!).IsWaiting);

        static CallStore CallsOn(OrderingDbContext context) =>
            new(context, CoverageOn(context), new RepProductStore(context, TimeProvider.System), TimeProvider.System);

        static CoverageStore CoverageOn(OrderingDbContext context) =>
            new(context, new GeographyStore(context), new RepStore(context), TimeProvider.System);

        static CampaignStore StoreOn(OrderingDbContext context) =>
            new(context, new ManagedAreaStore(context), new RepStore(context), TimeProvider.System);
    }
}
