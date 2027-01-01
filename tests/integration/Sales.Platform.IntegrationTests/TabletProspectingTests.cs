extern alias Tablet;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Prospecting;
using Tablet::Sales.Tablet.Core.Calls;
using Tablet::Sales.Tablet.Core.Day;
using Tablet::Sales.Tablet.Core.Orders;
using Tablet::Sales.Tablet.Core.Positions;
using Tablet::Sales.Tablet.Core.Prospecting;
using Tablet::Sales.Tablet.Core.Work;
using OpenLead = Tablet::Sales.Tablet.Core.Prospecting.OpenLead;
using SettledLead = Tablet::Sales.Tablet.Core.Prospecting.SettledLead;
using OpenProspect = Tablet::Sales.Tablet.Core.Prospecting.OpenProspect;
using SettledProspect = Tablet::Sales.Tablet.Core.Prospecting.SettledProspect;
using DetailsOnTablet = Tablet::Sales.ProspectDetailsDto;
using RepSnapshot = Tablet::Sales.Tablet.Core.Day.RepSnapshot;
using SnapshotLocation = Tablet::Sales.Tablet.Core.Day.SnapshotLocation;

namespace Sales.Platform.IntegrationTests;

/// <summary>Leads, Prospects and positions that a rep records on a tablet, and that the tablet's own code sends.</summary>
public sealed class TabletProspectingTests(StaffSite site) : IClassFixture<StaffSite>, IDisposable
{
    private static readonly PositionResult InTheShop = new(PositionStatus.Found, new(52.9339, -6.2244, 12.5));
    private readonly string _folder = Directory.CreateTempSubdirectory("tablet").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task Should_ConvertTheLead_When_ItAndItsProspectWereBothCapturedOffline()
    {
        (StaffSite.Account rep, int town, string name) = await AddTownAsync();
        RepSnapshot day = await site.DownloadAsync(rep);
        Assert.Contains(day.Towns, row => (row.Id, row.Name) == (town, name));
        CapturedLead lead = await SaveLeadAsync(day, $"New chemist, Main Street {name}");

        ProspectBook prospects = Prospects();
        CapturedProspect prospect = prospects.Start(day, lead.ToOpen());
        Assert.Equal(town, prospect.Town!.Id);
        (prospect.Name, prospect.Susceptibility, prospect.SusceptibilityNotes, prospect.Position) =
            ("Main Street Pharmacy", "High", "Unhappy with deliveries", InTheShop.Reading);
        prospect.Sells.Add(new CapturedNote { Text = "Rival plasters" });
        Assert.Empty(prospect.FindProblems());
        Assert.True(await prospects.FinishAsync(prospect));

        SentWork sentLead = await site.SendAcceptedAsync(lead, rep);
        Assert.Equal(sentLead.Id, (await site.SendAcceptedAsync(lead, rep)).Id);
        SentWork sent = await site.SendAcceptedAsync(prospect, rep);
        SentWork again = await site.SendAcceptedAsync(prospect, rep);
        Assert.Equal((sent.Id, 0, 0), (again.Id, sent.Changes.Length, again.Changes.Length));

        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        Prospect saved = await db.Prospects.SingleAsync(row => row.RepId == rep.Subject);
        Assert.Equal((sentLead.Id, prospect.SavedAt!.Value), (saved.LeadId, saved.CreatedAtUtc));
        using HttpClient browser = site.Browser(rep);
        string page = await browser.GetStringAsync($"/rep/prospects/{sent.Id}");
        Assert.Contains("Main Street Pharmacy", page);
        Assert.Contains("Unhappy with deliveries", page);
        Assert.Contains("Rival plasters", page);
        Assert.Contains("52.93390, -6.22440, to within about 13 m", page);
        Assert.Contains("Converted (1)</h2>", await browser.GetStringAsync("/rep/leads?show=converted"));
        RepSnapshot next = await site.DownloadAsync(rep);
        Assert.Empty(next.Leads);
        Assert.False(next.SettledLeads!.HasEarlier);
        SettledLead converted = Assert.Single(next.SettledLeads.Latest);
        Assert.Equal((lead.Id, RepTablet.Today, null), (converted.Lead.SubmissionId, converted.SettledOn, converted.ClosedReason));
        Assert.Equal((prospect.Id, $"Main Street Pharmacy in {name}, {next.Towns.Single(row => row.Id == town).County}"), (converted.Prospect!.SubmissionId, converted.Prospect.Text));
    }

    [Fact]
    public async Task Should_DownloadTheLead_When_ItWasSentBefore()
    {
        (StaffSite.Account rep, _, string town) = await AddTownAsync();
        CapturedLead lead = await SaveLeadAsync(
            await site.DownloadAsync(rep), $"Vet, {town}", RepTablet.Today.AddDays(30));
        await site.SendAcceptedAsync(lead, rep);

        OpenLead open = Assert.Single((await site.DownloadAsync(rep)).Leads);

        Assert.Equal(
            (lead.Id, $"Vet, {town}", "Mary Walsh", RepTablet.Today.AddDays(30), RepTablet.Today),
            (open.SubmissionId, open.Description, open.Source, open.ActionableFrom, open.CapturedOn));
        Assert.True(open.IsScheduledOn(RepTablet.Today));
    }

    [Fact]
    public async Task Should_SaveTheProspectWithoutItsLead_When_TheRepClosedThatOnTheWebsite()
    {
        (StaffSite.Account rep, _, string town) = await AddTownAsync();
        CapturedLead lead = await SaveLeadAsync(await site.DownloadAsync(rep), $"New chemist, {town}");
        int leadId = (await site.SendAcceptedAsync(lead, rep)).Id;
        CapturedProspect prospect = await SaveProspectAsync(await site.DownloadAsync(rep));
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<LeadStore>().CloseAsync(rep.Subject, leadId, "Now a bank");

        SentWork sent = await site.SendAcceptedAsync(prospect, rep);

        Assert.Equal(["LeadSettled"], sent.Changes);
        Assert.NotNull(SentWork.Describe("LeadSettled", "Prospect"));
        using HttpClient browser = site.Browser(rep);
        Assert.Contains("Dead (1)</h2>", await browser.GetStringAsync("/rep/leads?show=dead"));
    }

    [Fact]
    public async Task Should_CloseTheLeadWithItsReason_When_TheRepCapturedFollowedUpAndArchivedItOffline()
    {
        (StaffSite.Account rep, _, string town) = await AddTownAsync();
        RepSnapshot day = await site.DownloadAsync(rep);
        CapturedLead lead = await SaveLeadAsync(day, $"New unit, {town}");
        LeadUpdateBook updates = LeadUpdates();
        Assert.True(await updates.SaveAsync(day, lead.ToOpen()));
        Assert.True(await updates.SaveAsync(day, lead.ToOpen(), "Unit never opened"));
        CapturedLeadUpdate[] inOrder = [.. updates.All.OrderBy(update => update.SavedAt)];
        Assert.Equal([false, true], inOrder.Select(update => update.IsArchived));

        // The server can't know the Lead before it has it.
        Assert.Equal((int)HttpStatusCode.NotFound, (await site.SendAsync(inOrder[0], rep)).RefusedWith);
        int id = (await site.SendAcceptedAsync(lead, rep)).Id;
        foreach (CapturedLeadUpdate update in inOrder.Append(inOrder[1]))
        {
            SentWork sent = await site.SendAcceptedAsync(update, rep);
            Assert.Equal((id, 0), (sent.Id, sent.Changes.Length));
        }

        using HttpClient browser = site.Browser(rep);
        string dead = await browser.GetStringAsync("/rep/leads?show=dead");
        Assert.Contains("Dead (1)</h2>", dead);
        Assert.Contains("Unit never opened", dead);
        RepSnapshot next = await site.DownloadAsync(rep);
        Assert.Empty(next.Leads);
        SettledLead closed = Assert.Single(next.SettledLeads!.Latest);
        Assert.Equal((lead.Id, "Unit never opened", null), (closed.Lead.SubmissionId, closed.ClosedReason, closed.Prospect));
    }

    [Fact]
    public async Task Should_SayWhatCountsInstead_When_TheRepDidSomethingElseWithTheLeadOnTheWebsite()
    {
        (StaffSite.Account rep, _, string town) = await AddTownAsync();
        int leadId = (await site.SendAcceptedAsync(
            await SaveLeadAsync(await site.DownloadAsync(rep), $"New unit, {town}"), rep)).Id;
        RepSnapshot day = await site.DownloadAsync(rep);
        LeadUpdateBook updates = LeadUpdates();
        Assert.True(await updates.SaveAsync(day, Assert.Single(day.Leads), "Unit never opened"));
        CapturedLeadUpdate archived = Assert.Single(updates.All);
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        LeadStore leads = scope.ServiceProvider.GetRequiredService<LeadStore>();
        await leads.FollowUpAsync(rep.Subject, leadId);

        Assert.Equal(["LeadFollowedUp"], (await site.SendAcceptedAsync(archived, rep)).Changes);
        Assert.Single((await site.DownloadAsync(rep)).Leads);
        await leads.CloseAsync(rep.Subject, leadId, "Now a bank");

        Assert.Equal(["LeadSettled"], (await site.SendAcceptedAsync(archived, rep)).Changes);
        Assert.NotEqual(SentWork.Describe("LeadSettled", "Prospect"), SentWork.Describe("LeadSettled", archived.Kind));
    }

    [Fact]
    public async Task Should_CompleteTheProspect_When_TheRepAddedDetailsToOneThatWasNotSentYet()
    {
        (StaffSite.Account rep, _, string town) = await AddTownAsync();
        int type = await AddLocationTypeAsync();
        await site.SendAcceptedAsync(await SaveLeadAsync(await site.DownloadAsync(rep), $"New chemist, {town}"), rep);
        RepSnapshot day = await site.DownloadAsync(rep);
        Assert.Contains(day.LocationTypes, row => row.Id == type);
        CapturedProspect prospect = await SaveProspectAsync(day);
        CapturedProspectUpdate update = await SaveUpdateAsync(day, prospect.ToOpen(), change =>
        {
            (change.Address, change.MainContact, change.LocationTypeId) = ("12 Main Street\r\nA67 X285", "Mary Walsh", type);
            (change.Susceptibility, change.SusceptibilityNotes) = ("High", "New owner");
        });

        Assert.Equal((int)HttpStatusCode.NotFound, (await site.SendAsync(update, rep)).RefusedWith);
        int id = (await site.SendAcceptedAsync(prospect, rep)).Id;
        SentWork sent = await site.SendAcceptedAsync(update, rep);
        SentWork again = await site.SendAcceptedAsync(update, rep);

        Assert.Equal((id, 0, id, 0), (sent.Id, sent.Changes.Length, again.Id, again.Changes.Length));
        OpenProspect open = Assert.Single((await site.DownloadAsync(rep)).Prospects);
        Assert.Equal(new DetailsOnTablet("12 Main Street\nA67 X285", "Mary Walsh", type), open.Details);
        Assert.Equal((prospect.Id, null), (open.SubmissionId, open.ToCompleteText));
        Assert.Equal(["High", "Low"], open.Ratings.Select(rating => rating.Susceptibility));
        using HttpClient browser = site.Browser(rep);
        Assert.Contains("Complete (1)</h2>", await browser.GetStringAsync("/rep/prospects"));
        Assert.Contains("New owner", await browser.GetStringAsync($"/rep/prospects/{id}"));

        // Once it is a customer, the tablet still has all that the rep wrote.
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Prospects.Where(row => row.Id == id)
            .ExecuteUpdateAsync(row => row.SetProperty(p => p.ConvertedAtUtc, DateTimeOffset.UtcNow));
        RepSnapshot next = await site.DownloadAsync(rep);
        Assert.Empty(next.Prospects);
        SettledProspect customer = Assert.Single(next.SettledProspects!.Latest);
        Assert.Equal((prospect.Id, true, RepTablet.Today), (customer.Prospect.SubmissionId, customer.IsCustomer, customer.SettledOn));
        Assert.Equal(open.Details, customer.Prospect.Details);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_KeepTheDetailsOfTheWebsite_When_TheRepChangedTheSameOnesThereSinceTheSync(bool isTypeDeleted)
    {
        (StaffSite.Account rep, _, string town) = await AddTownAsync();
        int type = await AddLocationTypeAsync();
        await site.SendAcceptedAsync(await SaveLeadAsync(await site.DownloadAsync(rep), $"New chemist, {town}"), rep);
        int id = (await site.SendAcceptedAsync(await SaveProspectAsync(await site.DownloadAsync(rep)), rep)).Id;
        RepSnapshot day = await site.DownloadAsync(rep);
        CapturedProspectUpdate update = await SaveUpdateAsync(day, Assert.Single(day.Prospects), change =>
            (change.Address, change.MainContact, change.LocationTypeId) = ("12 Main Street", "Mary Walsh", type));
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ProspectStore>()
                .CompleteAsync(rep.Subject, id, 0, new ProspectDetails(null, "Tom Byrne", null));
            if (isTypeDeleted)
                await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().LocationTypes
                    .Where(row => row.Id == type).ExecuteDeleteAsync();
        }

        UploadResult sent = await site.SendAsync(update, rep);

        Assert.Equal(isTypeDeleted ? (int)HttpStatusCode.Gone : null, sent.RefusedWith);
        if (!isTypeDeleted)
            Assert.Equal(["DetailsKept"], sent.Sent!.Changes);
        Assert.Equal(
            isTypeDeleted
                ? new DetailsOnTablet(null, "Tom Byrne", null)
                : new DetailsOnTablet("12 Main Street", "Tom Byrne", type),
            Assert.Single((await site.DownloadAsync(rep)).Prospects).Details);
    }

    [Fact]
    public async Task Should_SaveTheCallAndTheOrderAtOneLocation_When_TheRepRecordedThemAtAProspectThatWasNotSentYet()
    {
        (StaffSite.Account rep, _, string town) = await AddTownAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Bandage at a prospect"));
        await site.SendAcceptedAsync(await SaveLeadAsync(await site.DownloadAsync(rep), $"New chemist, {town}"), rep);
        RepSnapshot day = await site.DownloadAsync(rep);
        CapturedProspect prospect = await SaveProspectAsync(day);
        SnapshotLocation shop = prospect.ToOpen().ToLocation();
        CapturedCall call = await SaveCallAsync(day, shop);
        CapturedOrder order = day.TakeOrder(shop, [new TabletLine(product, 2m)], call);

        // The tablet waits for the prospect, because the server can't save anything at one that it does not know.
        Assert.Equal((int)HttpStatusCode.NotFound, (await site.SendAsync(call, rep)).RefusedWith);
        Assert.Equal((int)HttpStatusCode.NotFound, (await site.SendAsync(order, rep)).RefusedWith);
        await site.SendAcceptedAsync(prospect, rep);
        Assert.Equal(
            (int)HttpStatusCode.NotFound,
            (await site.SendAsync(call, site.CreateAccount(["Field Salesperson"]))).RefusedWith);
        SentWork called = await site.SendAcceptedAsync(call, rep);
        SentWork ordered = await site.SendAcceptedAsync(order, rep);

        int location = called.LocationId!.Value;
        Assert.Equal((location, 0, 0), (ordered.LocationId, called.Changes.Length, ordered.Changes.Length));
        Assert.NotNull(ordered.CutOffAt);
        Assert.Equal((called.Id, location), await ReadPlaceAsync(call));
        Assert.Equal((ordered.Id, location), await ReadPlaceAsync(order));
        using HttpClient browser = site.Browser(rep);
        Assert.Contains("Asked about suncare", await browser.GetStringAsync($"/rep/locations/{location}/calls/{called.Id}"));
        Assert.Contains("Bandage at a prospect", await browser.GetStringAsync($"/rep/locations/{location}/orders/{ordered.Id}/details"));

        // The next day has the location, and what the rep began before it is sent for the prospect all the same.
        RepSnapshot next = await site.DownloadAsync(rep);
        Assert.True(Assert.Single(next.Prospects).HasLocation);
        SnapshotLocation made = next.FindLocationOf(prospect.Id)!;
        Assert.Equal((location, true, called.Id), (made.Match.Id, made.Match.IsProspect, Assert.Single(made.RecentCalls).Id));
        CapturedOrder second = next.TakeOrder(
            made with { Match = made.Match with { Id = 0 } }, [new TabletLine(product, 1m)]);
        Assert.Equal(prospect.Id, second.ProspectId);
        Assert.Equal(location, (await site.SendAcceptedAsync(second, rep)).LocationId);
    }

    [Fact]
    public async Task Should_SaveTheOrderForWhatTheProspectTurnedOutToBe_When_HeadOfficeDecidedBeforeTheSync()
    {
        (StaffSite.Account rep, int town, string name) = await AddTownAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Bandage elsewhere"));
        await site.SendAcceptedAsync(await SaveLeadAsync(await site.DownloadAsync(rep), $"New chemist, {name}"), rep);
        CapturedProspect prospect = await SaveProspectAsync(await site.DownloadAsync(rep));
        int known;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            CustomerStore customers = scope.ServiceProvider.GetRequiredService<CustomerStore>();
            int customer = (await customers.AddAsync(prospect.Name!))!.Id;
            known = (await customers.AddLocationAsync(customer, prospect.Name!, town)).Location!.Id;
        }

        int id = (await site.SendAcceptedAsync(prospect, rep)).Id;
        RepSnapshot day = await site.DownloadAsync(rep);
        SnapshotLocation shop = Assert.Single(day.Prospects).ToLocation();
        CapturedCall call = await SaveCallAsync(day, shop);
        CapturedOrder order = day.TakeOrder(shop, [new TabletLine(product, 2m)], call);
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            DuplicateStore duplicates = scope.ServiceProvider.GetRequiredService<DuplicateStore>();
            LocationMatch match = Assert.Single((await duplicates.FindAsync(id))!.Locations);
            Assert.Equal(DecideDuplicateStatus.Decided, await duplicates.DecideAsync(
                id, "office", new DuplicateDecision(DuplicateOutcome.KeptWithRep, [match.MatchId], match.MatchId)));
        }

        SentWork called = await site.SendAcceptedAsync(call, rep);
        SentWork ordered = await site.SendAcceptedAsync(order, rep);

        Assert.Equal((null, null), (called.LocationId, ordered.LocationId));
        Assert.Equal(["ProspectClosed"], called.Changes);
        Assert.Equal(["ProspectClosed"], ordered.Changes);
        Assert.Equal((called.Id, known), await ReadPlaceAsync(call));
        Assert.Equal((ordered.Id, known), await ReadPlaceAsync(order));
        Assert.Contains("it turned out to be", SentWork.Describe("ProspectClosed", order.Kind));
        Assert.DoesNotContain("it turned out to be", SentWork.Describe("ProspectClosed", "Prospect update"));
        RepSnapshot next = await site.DownloadAsync(rep);
        Assert.Empty(next.Prospects);
        SettledProspect decided = Assert.Single(next.SettledProspects!.Latest);
        Assert.Equal((prospect.Id, RepTablet.Today, null), (decided.Prospect.SubmissionId, decided.SettledOn, decided.MergedIntoId));
        Assert.Equal(("Already a customer, without a rep", null), (decided.Outcome!.Text, decided.Outcome.Location));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_RefuseTheProspectOnlyWithoutItsTown_When_HeadOfficeChangedTheTowns(bool isDeleted)
    {
        (StaffSite.Account rep, int town, string name) = await AddTownAsync();
        await site.SendAcceptedAsync(
            await SaveLeadAsync(await site.DownloadAsync(rep), $"New chemist, {name}"), rep);
        CapturedProspect prospect = await SaveProspectAsync(await site.DownloadAsync(rep));
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            GeographyStore geography = scope.ServiceProvider.GetRequiredService<GeographyStore>();
            if (isDeleted)
                Assert.Equal(DeleteTownStatus.Deleted, (await geography.DeleteTownAsync(town)).Status);
            else
                await geography.SetTownArchivedAsync(town, true);
        }

        UploadResult sent = await site.SendAsync(prospect, rep);

        Assert.Equal(isDeleted ? UploadStatus.Refused : UploadStatus.Done, sent.Status);
        Assert.Equal(isDeleted ? (int)HttpStatusCode.Gone : null, sent.RefusedWith);
        Assert.DoesNotContain((await site.DownloadAsync(rep)).Towns, row => row.Id == town);
    }

    [Fact]
    public async Task Should_KeepTheLatestPosition_When_AnEarlierOneArrivesAfterIt()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        RepSnapshot day = await site.DownloadAsync(rep);
        Assert.Null(day.FindLocation(location)!.Position);
        CapturedPosition first = await TakeAsync(day, location);
        CapturedPosition second = await TakeAsync(day, location, latitude: 52.934);
        await site.SendAcceptedAsync(second, rep);

        SentWork late = await site.SendAcceptedAsync(first, rep);
        await site.SendAcceptedAsync(first, rep);

        Assert.Equal(["PositionReplaced"], late.Changes);
        SnapshotLocation after = (await site.DownloadAsync(rep)).FindLocation(location)!;
        Assert.Equal((52.934, 12.5, null), (after.Position!.Latitude, after.Position.AccuracyMetres, after.Position.RepName));
        using HttpClient browser = site.Browser(rep);
        Assert.Contains("52.93400, -6.22440", await browser.GetStringAsync($"/rep/locations/{location}"));
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        Assert.Equal(2, await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().LocationPositions
            .CountAsync(row => row.LocationId == location));
    }

    [Fact]
    public async Task Should_GoBackToTheEarlierPosition_When_TheRepFindsTheLastOneWrong()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        RepSnapshot day = await site.DownloadAsync(rep);
        Assert.Empty(day.FindLocation(location)!.EarlierPositions!);
        await site.SendAcceptedAsync(await TakeAsync(day, location), rep);
        await site.SendAcceptedAsync(await TakeAsync(day, location, latitude: 52.934), rep);
        day = await site.DownloadAsync(rep);
        SnapshotLocation before = day.FindLocation(location)!;
        Assert.Equal(52.9339, Assert.Single(before.EarlierPositions!).Latitude);
        PositionCorrectionBook book = new(
            new WorkFiles<CapturedPositionCorrection>(
                RepTablet.Settings(_folder), "position-corrections", TabletJson.Default.CapturedPositionCorrection),
            TimeProvider.System);
        Assert.True(await book.SaveAsync(day, before, before.Position!, before.EarlierPositions![0]));
        CapturedPositionCorrection correction = Assert.Single(book.All);
        (StaffSite.Account other, int elsewhere) = await site.AddRepAsync();
        Assert.Equal(400, (await site.SendAsync(correction, other)).RefusedWith);
        correction.LocationId = elsewhere;
        Assert.Equal(400, (await site.SendAsync(correction, rep)).RefusedWith);
        correction.LocationId = location;

        for (int i = 0; i < 2; i++)
            Assert.Empty((await site.SendAcceptedAsync(correction, rep)).Changes);

        SnapshotLocation after = (await site.DownloadAsync(rep)).FindLocation(location)!;
        Assert.Equal((before.EarlierPositions[0].Id, 52.9339), (after.Position!.Id, after.Position.Latitude));
        Assert.Empty(after.EarlierPositions!);
    }

    [Fact]
    public async Task Should_AcceptAPositionAndSaySo_When_TheLocationWentToAnotherRepAndClosed()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        CapturedPosition position = await TakeAsync(await site.DownloadAsync(rep), location);
        await site.AssignAsync(location, site.CreateAccount(["Field Salesperson"]).Subject);
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            db.PermanentClosures.Add(new PermanentClosure
            {
                LocationId = location, ClosedById = "office", ClosedAtUtc = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        Assert.Equal(
            ["LocationReassigned", "LocationClosed"], (await site.SendAcceptedAsync(position, rep)).Changes);
    }

    [Fact]
    public async Task Should_RefuseIt_When_TheSnapshotIsAnotherRepsOrLacksTheLocation()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        (StaffSite.Account other, int elsewhere) = await site.AddRepAsync();
        RepSnapshot day = await site.DownloadAsync(rep);
        RepSnapshot otherDay = await site.DownloadAsync(other);

        CapturedPosition notInIt = await TakeAsync(otherDay, elsewhere);
        notInIt.SnapshotId = day.Id;
        Assert.Equal(400, (await site.SendAsync(notInIt, rep)).RefusedWith);
        Assert.Equal(400, (await site.SendAsync(await SaveLeadAsync(day, "Shop"), other)).RefusedWith);
        CapturedPosition someoneElses = await TakeAsync(day, location);
        Assert.Equal(400, (await site.SendAsync(someoneElses, other)).RefusedWith);
    }

    [Fact]
    public async Task Should_MeasureFromTheTown_When_HeadOfficeSaidWhereItIs()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            int town = await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Locations
                .Where(row => row.Id == location).Select(row => row.TownId).SingleAsync();
            await scope.ServiceProvider.GetRequiredService<GeographyStore>()
                .SetTownPositionAsync(town, new GeoPosition(52.9329, -6.2244));
        }

        SnapshotLocation downloaded = (await site.DownloadAsync(rep)).FindLocation(location)!;

        Assert.Null(downloaded.FindFar(InTheShop.Reading!, downloaded.Position));
        Assert.Equal("Rathdrum", downloaded.FindFar(InTheShop.Reading! with { Latitude = 53 }, downloaded.Position)!.Town);
    }

    private async Task<(StaffSite.Account Rep, int Town, string Name)> AddTownAsync()
    {
        string unique = Guid.NewGuid().ToString("N")[..12];
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        GeographyStore geography = scope.ServiceProvider.GetRequiredService<GeographyStore>();
        int region = (await geography.AddAsync($"Region {unique}", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        string name = $"Town {unique}";
        int town = (await geography.AddAsync(name, region, county)).Place!.Id;
        return (site.CreateAccount(["Field Salesperson"]), town, name);
    }

    private async Task<CapturedLead> SaveLeadAsync(RepSnapshot day, string description, DateOnly? actionableFrom = null)
    {
        LeadBook book = Leads();
        CapturedLead lead = book.Start(day);
        (lead.Description, lead.Source, lead.ActionableFrom) = (description, "Mary Walsh", actionableFrom);
        Assert.Empty(lead.FindProblems(RepTablet.Today));
        Assert.True(await book.FinishAsync(lead));
        return lead;
    }

    /// <summary>Visits the only Lead of a day.</summary>
    private async Task<CapturedProspect> SaveProspectAsync(RepSnapshot day)
    {
        ProspectBook book = Prospects();
        CapturedProspect prospect = book.Start(day, Assert.Single(day.Leads));
        prospect.Susceptibility = "Low";
        Assert.Empty(prospect.FindProblems());
        Assert.True(await book.FinishAsync(prospect));
        return prospect;
    }

    private async Task<CapturedCall> SaveCallAsync(RepSnapshot day, SnapshotLocation location)
    {
        var book = new CallBook(
            new WorkFiles<CapturedCall>(RepTablet.Settings(_folder), "calls", TabletJson.Default.CapturedCall),
            TimeProvider.System);
        CapturedCall call = book.Start(day, location);
        (call.Channel, call.PitchNotes) = (CapturedCall.InPerson, "Asked about suncare");
        Assert.Empty(call.FindProblems());
        Assert.True(await book.FinishAsync(call));
        return call;
    }

    /// <summary>Reads the id of a Call or an Order on the server, and the location that it is saved at.</summary>
    private async Task<(int Id, int Location)> ReadPlaceAsync(LocationWork work)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        if (work is CapturedCall)
        {
            var call = await db.Calls.Where(row => row.SubmissionId == work.Id)
                .Select(row => new { row.Id, row.LocationId }).SingleAsync();
            return (call.Id, call.LocationId);
        }

        var order = await db.LocationOrders.Where(row => row.SubmissionId == work.Id)
            .Select(row => new { row.Id, row.LocationId }).SingleAsync();
        return (order.Id, order.LocationId);
    }

    private async Task<CapturedPosition> TakeAsync(RepSnapshot day, int location, double latitude = 52.9339)
    {
        // Each has its own book, because one book keeps only the last that was not sent.
        PositionBook book = new(
            new WorkFiles<CapturedPosition>(RepTablet.Settings(_folder), "positions", TabletJson.Default.CapturedPosition),
            TimeProvider.System);
        Assert.True(await book.TakeAsync(day, day.FindLocation(location)!, InTheShop.Reading! with { Latitude = latitude }));
        return Assert.Single(book.All);
    }

    private async Task<int> AddLocationTypeAsync()
    {
        string name = $"Type {Guid.NewGuid():N}";
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        var type = new LocationType { Name = name, NormalizedName = name.ToUpperInvariant() };
        db.LocationTypes.Add(type);
        await db.SaveChangesAsync();
        return type.Id;
    }

    private async Task<CapturedProspectUpdate> SaveUpdateAsync(
        RepSnapshot day, OpenProspect prospect, Action<CapturedProspectUpdate> change)
    {
        var book = new ProspectUpdateBook(
            new WorkFiles<CapturedProspectUpdate>(
                RepTablet.Settings(_folder), "prospect-updates", TabletJson.Default.CapturedProspectUpdate),
            TimeProvider.System);
        CapturedProspectUpdate update = await book.OpenAsync(day, prospect);
        change(update);
        Assert.Empty(update.FindProblems(day.LocationTypes));
        Assert.True(await book.FinishAsync(update));
        return update;
    }

    private LeadBook Leads() => new(
        new WorkFiles<CapturedLead>(RepTablet.Settings(_folder), "leads", TabletJson.Default.CapturedLead),
        TimeProvider.System);

    private LeadUpdateBook LeadUpdates() => new(
        new WorkFiles<CapturedLeadUpdate>(
            RepTablet.Settings(_folder), "lead-updates", TabletJson.Default.CapturedLeadUpdate),
        TimeProvider.System);

    private ProspectBook Prospects() => new(
        new WorkFiles<CapturedProspect>(RepTablet.Settings(_folder), "prospects", TabletJson.Default.CapturedProspect),
        TimeProvider.System);
}
