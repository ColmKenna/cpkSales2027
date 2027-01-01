extern alias Tablet;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using Tablet::Sales.Tablet.Core.Calls;
using Tablet::Sales.Tablet.Core.Day;
using Tablet::Sales.Tablet.Core.Work;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class RangeReviewTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Worklist = "/head-office/worklist";

    [Fact]
    public async Task Should_KeepOneRangeProposal_When_TheChainChangesBeforeTheTabletSyncs()
    {
        (StaffSite.Account rep, int master) = await site.AddRepAsync();
        (int everyday, int christmas, _) = await AddChainAsync(master, "Offline");
        RepSnapshot day = await site.DownloadAsync(rep);
        SnapshotLocation location = day.FindLocation(master)!;
        var book = new CallBook(
            new WorkFiles<CapturedCall>(RepTablet.Settings(), "calls", TabletJson.Default.CapturedCall),
            TimeProvider.System);
        CapturedCall call = book.Start(day, location);
        call.Channel = CapturedCall.Phone;
        call.ProposedRangeIds.UnionWith([everyday, christmas]);
        call.SavedAt = day.TakenAt;
        Assert.Empty(call.FindProblems());

        await SetArchivedAsync(christmas, true);
        await site.AssignAsync(master, site.CreateAccount(["Field Salesperson"]).Subject);
        SentWork saved = await site.SendAcceptedAsync(call, rep);
        Assert.Contains("LocationReassigned", saved.Changes);
        Assert.Equal(saved.Id, (await site.SendAcceptedAsync(call, rep)).Id);
        Assert.Equal(saved.Id, await ReadCallIdAsync(master));

        using HttpClient office = site.Browser(site.CreateAccount(["Head Office User"]));
        string worklist = await ReadAsync(office, Worklist);
        Assert.Contains("Offline Christmas", worklist);
        Assert.Contains("Remove: Offline everyday", worklist);
    }

    [Fact]
    public async Task Should_RejectChangesThatWereNotOfferedOnTheTablet_EvenWhenTheyArePossibleNow()
    {
        (StaffSite.Account rep, int master) = await site.AddRepAsync();
        RepSnapshot before = await site.DownloadAsync(rep);
        (int everyday, int christmas, int summer) = await AddChainAsync(master, "Unavailable");
        await ProposeAsync(rep, master, everyday, summer);
        RepSnapshot day = await site.DownloadAsync(rep);
        SnapshotChain chain = day.FindLocation(master)!.Chain!;
        Assert.True(chain.ReviewedRanges.Single(range => range.Id == summer).IsWaiting);
        var waiting = Assert.Single(chain.Proposals);
        Assert.Equal(
            (null, "Unavailable summer", "Unavailable everyday"),
            (waiting.RepName, Assert.Single(waiting.Assign), Assert.Single(waiting.Remove)));
        var agreed = Assert.Single(chain.AllAgreedRanges!);
        Assert.Equal((everyday, "Unavailable everyday", false, 1), (agreed.Id, agreed.Name, agreed.IsArchived, agreed.ProductCount));
        using HttpClient api = site.Api(rep);
        await AssertStatusAsync(HttpStatusCode.PreconditionFailed, SendAsync(before, christmas, "Assign"));
        await AssertStatusAsync(HttpStatusCode.PreconditionFailed, SendAsync(day, christmas, "Remove"));
        await AssertStatusAsync(HttpStatusCode.PreconditionFailed, SendAsync(day, summer, "Assign"));
        await AssertStatusAsync(HttpStatusCode.PreconditionFailed, SendAsync(day, everyday, "Remove"));
        await AssertStatusAsync(HttpStatusCode.OK, SendAsync(day, christmas, "Assign"));

        Task<HttpResponseMessage> SendAsync(RepSnapshot snapshot, int rangeId, string kind) =>
            api.PostAsJsonAsync($"/api/v1/staff/rep/locations/{master}/calls", new
            {
                submissionId = Guid.NewGuid(), channel = "Phone",
                captured = new { snapshotId = snapshot.Id, at = snapshot.TakenAt },
                rangeChanges = new[] { new { rangeId, kind } }
            });
    }

    [Fact]
    public async Task Should_PutTheProposalOnTopOfTheWorklist_When_ARepReviewsTheRangesOfAChain()
    {
        (StaffSite.Account rep, int master) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        using HttpClient office = site.Browser(site.CreateAccount(["Head Office User"]));
        string hub = $"/rep/locations/{master}";
        string page = $"{hub}/calls/new";
        Assert.DoesNotContain("Range Review", await ReadAsync(browser, page));

        (int everyday, int christmas, int summer) = await AddChainAsync(master, "Flow");
        string form = await ReadAsync(browser, page);
        Assert.Contains("subject to Head Office confirmation", form);
        Assert.Contains(@"aria-label=""Propose to remove Flow everyday""", form);
        Assert.Contains($@"<option value=""{christmas}"">Flow Christmas</option>", form);
        Assert.DoesNotContain($@"<option value=""{everyday}""", form);

        List<(string, string)> call =
            [("SubmissionId", Guid.NewGuid().ToString()), ("Channel", "InPerson"), ("AsksRanges", "true")];
        Assert.Contains("A Range change is enough too.", await PostPageAsync(browser, page, form, [.. call]));

        // Adding a Range moves it from the list to the Call, and taking it off moves it back.
        call.Add(("RemovedRanges", $"{everyday}"));
        string added = await PostPageAsync(browser, $"{page}?handler=AddRange", form, [.. call, ("AddRangeId", $"{christmas}")]);
        Assert.Contains($@"name=""AddedRanges"" value=""{christmas}""", added);
        Assert.DoesNotContain($@"<option value=""{christmas}""", added);
        Assert.Matches($@"name=""RemovedRanges"" value=""{everyday}"" checked", added);
        Assert.Contains($@"<option value=""{christmas}""", await PostPageAsync(
            browser, $"{page}?handler=RemoveRange&rangeId={christmas}", form, [.. call, ("AddedRanges", $"{christmas}")]));

        // One that is only chosen in the list counts too.
        call.Add(("AddedRanges", $"{christmas}"));
        string summary = await PostPageAsync(browser, page, form, [.. call, ("AddRangeId", $"{summer}")]);
        Assert.Contains("Add: <strong>Flow Christmas</strong>", summary);
        Assert.Contains("Add: <strong>Flow summer</strong>", summary);
        Assert.Contains("Remove: <strong>Flow everyday</strong>", summary);
        Assert.Contains($@"name=""AddedRanges"" value=""{summer}""", summary);
        call.AddRange([("AddedRanges", $"{summer}"), ("confirmed", "true")]);
        for (int i = 0; i < 2; i++)
        {
            using HttpResponseMessage saved = await PostAsync(browser, page, summary, [.. call]);
            Assert.Equal(hub, saved.Headers.Location?.OriginalString);
        }

        string after = await ReadAsync(browser, hub);
        Assert.Contains("Its Range changes wait for Head Office.", after);
        Assert.Contains("Add: Flow Christmas, Flow summer", after);
        string worklist = await ReadAsync(office, Worklist);
        Assert.Matches(@"Range Proposals \([1-9]", worklist);
        Assert.True(worklist.IndexOf("Range Proposals", StringComparison.Ordinal) < worklist.IndexOf("<h2>Orders", StringComparison.Ordinal));
        Assert.Contains("Add: Flow Christmas, Flow summer", worklist);
        Assert.Contains("Remove: Flow everyday", worklist);
        Assert.Contains("Proposed by Rep", worklist);

        // Nobody can propose another change for a Range that waits.
        string next = await ReadAsync(browser, page);
        Assert.Contains("Already proposed and waiting for Head Office: Flow Christmas, Flow summer.", next);
        Assert.DoesNotContain("Propose to remove Flow everyday", next);
        string late = await PostPageAsync(browser, page, next, [
            ("SubmissionId", Guid.NewGuid().ToString()), ("Channel", "Phone"), ("PitchNotes", "Late"),
            ("AddedRanges", $"{christmas}")
        ]);
        Assert.Contains("can't be proposed any more, so they were taken off: Flow Christmas.", late);
        Assert.DoesNotContain("AddedRanges", late);

        // The rep takes one change off again.
        string record = $"{hub}/calls/{await ReadCallIdAsync(master)}";
        Assert.Contains("Waiting for Head Office.", await ReadAsync(browser, record));
        string edit = await ReadAsync(browser, $"{record}/edit");
        Assert.Contains(@"aria-label=""Take off: Add Flow summer""", edit);
        (string, string)[] fields = [("Revision", "0"), ("Channel", "InPerson"), ("TakenOffRanges", $"{summer}")];
        Assert.Contains("A saved Call cannot be deleted", await PostPageAsync(browser, $"{record}/edit", edit, [
            .. fields, ("TakenOffRanges", $"{christmas}"), ("TakenOffRanges", $"{everyday}")
        ]));
        for (int i = 0; i < 2; i++)
        {
            using HttpResponseMessage corrected = await PostAsync(browser, $"{record}/edit", edit, fields);
            Assert.Equal(record, corrected.Headers.Location?.OriginalString);
        }

        Assert.DoesNotContain("Flow summer", await ReadAsync(office, Worklist));
    }

    [Fact]
    public async Task Should_ShowTheRepEachDecision_When_HeadOfficeDecidesTheProposal()
    {
        (StaffSite.Account rep, int master) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        using HttpClient office = site.Browser(site.CreateAccount(["Head Office User"]));
        (int everyday, int christmas, int summer) = await AddChainAsync(master, "Decided");
        int proposal = await ProposeAsync(rep, master, everyday, christmas, summer);
        string page = $"/head-office/range-proposals/{proposal}";
        Assert.Contains($@"href=""{page}""", await ReadAsync(office, Worklist));

        string form = await ReadAsync(office, page);
        Assert.Contains("Add Decided Christmas", form);
        Assert.Contains("Remove Decided everyday", form);
        Assert.Contains("with 1 branch", form);
        Assert.DoesNotContain("checked", form);
        (string, string)[] ranges =
        [
            ("Choices[0].RangeId", $"{christmas}"), ("Choices[1].RangeId", $"{summer}"), ("Choices[2].RangeId", $"{everyday}"),
            ("Choices[0].Decision", "Confirm"), ("Choices[2].Decision", "Reject")
        ];
        string incomplete = await PostPageAsync(office, page, form, ranges);
        Assert.Contains("Nothing is decided yet.", incomplete);
        Assert.Contains("Choose Confirm or Reject", incomplete);
        AssertInvalid("Choices[1].Decision", incomplete);
        Assert.Contains("Enter a reason, which the rep will see", incomplete);

        // A Range that is archived before the decision can't be added any more.
        await SetArchivedAsync(summer, true);
        (string, string)[] complete =
            [.. ranges, ("Choices[1].Decision", "Confirm"), ("Choices[2].Reason", " Contracted until year end ")];
        string archived = await PostPageAsync(office, page, form, complete);
        Assert.Contains("Your decision was not saved", archived);
        Assert.Contains("It was archived after the rep proposed it", archived);
        Assert.Contains(@"value=""Contracted until year end""", archived);
        await SetArchivedAsync(summer, false);

        for (int i = 0; i < 2; i++)
        {
            using HttpResponseMessage saved = await PostAsync(office, page, form, complete);
            Assert.Equal(Worklist, saved.Headers.Location?.OriginalString);
        }

        string worklist = await ReadAsync(office, Worklist);
        Assert.Contains("Partly Confirmed: the Range Proposal for", worklist);
        Assert.DoesNotContain($@"href=""{page}""", worklist);
        string late = await PostPageAsync(office, page, form, [.. ranges, ("Choices[1].Decision", "Confirm"), ("Choices[2].Reason", "Late")]);
        Assert.Contains("Your decision was not saved", late);
        Assert.Contains("Reason: Contracted until year end", late);
        Assert.DoesNotContain("Save decision", late);

        string hub = $"/rep/locations/{master}";
        string after = await ReadAsync(browser, hub);
        Assert.Contains("Range Review: Partly Confirmed", after);
        Assert.DoesNotContain("Waiting for Head Office", after);
        Assert.Matches("(?s)id=\"agreed-ranges\".*Decided everyday.*Decided Christmas.*Decided summer", after);
        string call = await ReadAsync(browser, $"{hub}/calls/{await ReadCallIdAsync(master)}");
        Assert.Contains("<strong>Partly Confirmed</strong> by Head Office on", call);
        Assert.Contains("Add: Confirmed", call);
        Assert.Contains("Remove: Rejected", call);
        Assert.Contains("Reason: Contracted until year end", call);

        // The tablet has the same with the chain's recent Calls.
        var review = Assert.Single((await site.DownloadAsync(rep)).FindLocation(master)!.RecentCalls).RangeReview!;
        Assert.Equal("Partly Confirmed", review.StatusText);
        Assert.Equal(
            [("Decided Christmas", "Add: Confirmed", null), ("Decided summer", "Add: Confirmed", null),
                ("Decided everyday", "Remove: Rejected", "Contracted until year end")],
            review.Changes.Select(change => (change.NameText, change.OutcomeText, change.RejectionReason)));
    }

    [Fact]
    public async Task Should_RefuseTheDecision_When_ItIsInvalidOrFromAnotherRole()
    {
        (StaffSite.Account rep, int master) = await site.AddRepAsync();
        (int everyday, int christmas, int summer) = await AddChainAsync(master, "Guarded");
        int proposal = await ProposeAsync(rep, master, everyday, christmas, summer);
        using HttpClient office = site.Api(site.CreateAccount(["Head Office User"]));
        using HttpClient reps = site.Api(rep);
        object confirmed = new { rangeId = christmas, isConfirmed = true };
        object?[]?[] invalid =
        [
            null,
            [],
            [null],
            [confirmed, confirmed],
            [new { rangeId = christmas }],
            [new { rangeId = christmas, isConfirmed = false }],
            [new { rangeId = christmas, isConfirmed = false, rejectionReason = " " }],
            [new { rangeId = christmas, isConfirmed = false, rejectionReason = new string('a', CallLimits.MaxRejectionReasonLength + 1) }]
        ];
        foreach (object?[]? decisions in invalid)
            await AssertStatusAsync(HttpStatusCode.BadRequest, DecideAsync(office, proposal, decisions));
        await AssertStatusAsync(HttpStatusCode.Conflict, DecideAsync(office, proposal, [confirmed]));
        await AssertStatusAsync(HttpStatusCode.NotFound, DecideAsync(office, int.MaxValue, [confirmed]));
        await AssertStatusAsync(HttpStatusCode.NotFound, office.GetAsync(PathOf(int.MaxValue)));
        await AssertStatusAsync(HttpStatusCode.Forbidden, DecideAsync(reps, proposal, [confirmed]));
        await AssertStatusAsync(HttpStatusCode.Forbidden, reps.GetAsync(PathOf(proposal)));

        static string PathOf(int id) => $"/api/v1/staff/head-office/range-proposals/{id}";
        static Task<HttpResponseMessage> DecideAsync(HttpClient client, int id, object?[]? decisions) =>
            client.PostAsJsonAsync($"{PathOf(id)}/decision", new { decisions });
    }

    /// <summary>Proposes to remove the first range and to add the others. Returns the proposal's id.</summary>
    private async Task<int> ProposeAsync(StaffSite.Account rep, int master, int remove, params int[] add)
    {
        using HttpClient api = site.Api(rep);
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync($"/api/v1/staff/rep/locations/{master}/calls", new
        {
            submissionId = Guid.NewGuid(),
            channel = "InPerson",
            rangeChanges = add.Select(id => new { rangeId = id, kind = "Assign" }).Append(new { rangeId = remove, kind = "Remove" })
        }));
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().RangeProposals
            .Where(proposal => proposal.Call.LocationId == master).Select(proposal => proposal.Id).SingleAsync();
    }

    private async Task SetArchivedAsync(int range, bool isArchived)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().ProductRanges.Where(r => r.Id == range)
            .ExecuteUpdateAsync(r => r.SetProperty(x => x.IsArchived, isArchived));
    }

    [Fact]
    public async Task Should_RefuseTheRequest_When_ItIsInvalidOrFromAnotherRole()
    {
        (StaffSite.Account rep, int master) = await site.AddRepAsync();
        (int everyday, int christmas, _) = await AddChainAsync(master, "Refused");
        using HttpClient api = site.Api(rep);
        object add = new { rangeId = christmas, kind = "Assign" };
        object[][] invalid =
        [
            [add, add],
            [add, new { rangeId = christmas, kind = "Remove" }],
            [new { rangeId = christmas }],
            [.. Enumerable.Range(1, CallLimits.MaxRangeChanges + 1).Select(id => new { rangeId = id, kind = "Assign" })],
            []
        ];
        foreach (object[] changes in invalid)
            await AssertStatusAsync(HttpStatusCode.BadRequest, SaveAsync(api, changes));
        await AssertStatusAsync(
            HttpStatusCode.PreconditionFailed, SaveAsync(api, [new { rangeId = everyday, kind = "Assign" }]));

        (StaffSite.Account other, _) = await site.AddRepAsync();
        using HttpClient others = site.Api(other);
        await AssertStatusAsync(HttpStatusCode.NotFound, SaveAsync(others, [add]));
        string ranges = $"/api/v1/staff/rep/locations/{master}/reviewed-ranges";
        await AssertStatusAsync(HttpStatusCode.NotFound, others.GetAsync(ranges));
        await AssertStatusAsync(HttpStatusCode.OK, api.GetAsync(ranges));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync("/api/v1/staff/head-office/range-proposals"));

        await AssertStatusAsync(HttpStatusCode.OK, SaveAsync(api, [add]));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PutAsJsonAsync(
            $"/api/v1/staff/rep/locations/{master}/calls/{await ReadCallIdAsync(master)}",
            new
            {
                revision = 0, channel = "Phone", pitchNotes = "Notes", stock = Array.Empty<object>(),
                competitorNotes = Array.Empty<object>(), outcomeIds = Array.Empty<int>()
            }));

        Task<HttpResponseMessage> SaveAsync(HttpClient client, object[] rangeChanges) => client.PostAsJsonAsync(
            $"/api/v1/staff/rep/locations/{master}/calls",
            new { submissionId = Guid.NewGuid(), channel = "Phone", rangeChanges });
    }

    private async Task<int> ReadCallIdAsync(int location)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Calls
            .Where(call => call.LocationId == location).Select(call => call.Id).SingleAsync();
    }

    /// <summary>Gives the location a branch, an Agreed Range and two others that it could have.</summary>
    private async Task<(int Everyday, int Christmas, int Summer)> AddChainAsync(int master, string prefix)
    {
        Guid product = Assert.Single(await site.AddProductsAsync($"{prefix} balm"));
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        Location location = await db.Locations.AsNoTracking().SingleAsync(l => l.Id == master);
        int branch = (await new CustomerStore(db).AddLocationAsync(location.CustomerId, $"{prefix} branch", location.TownId))
            .Location!.Id;
        Assert.Equal(SetLocationSetupStatus.Saved, await new LocationSetupStore(db).SetAsync(
            location.CustomerId, branch, new LocationSetup(null, [], master), new LocationSetup(null, [], null)));
        ProductRange[] ranges =
        [
            .. new[] { "everyday", "Christmas", "summer" }.Select(name => new ProductRange
            {
                Name = $"{prefix} {name}",
                NormalizedName = $"{prefix} {name}".ToUpperInvariant(),
                Products = [new RangeProduct { ProductId = product }]
            })
        ];
        db.ProductRanges.AddRange(ranges);
        await db.SaveChangesAsync();
        db.AgreedRanges.Add(new AgreedRange
        {
            MasterLocationId = master, RangeId = ranges[0].Id, AgreedAtUtc = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        return (ranges[0].Id, ranges[1].Id, ranges[2].Id);
    }
}
