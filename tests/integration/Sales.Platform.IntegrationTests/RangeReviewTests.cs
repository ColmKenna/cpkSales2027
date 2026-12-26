using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class RangeReviewTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Worklist = "/head-office/worklist";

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
        Assert.Contains("Range Proposals (1)", worklist);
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
