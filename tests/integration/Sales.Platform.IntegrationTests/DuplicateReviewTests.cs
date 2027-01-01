using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Prospecting;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class DuplicateReviewTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Worklist = "/head-office/worklist";
    private const string Prospects = "/rep/prospects";

    [Fact]
    public async Task Should_HandTheLocationOver_When_HeadOfficeDecidesThatTheAccountLapsed()
    {
        (StaffSite.Account owner, int location) = await site.AddRepAsync();
        StaffSite.Account rep = site.CreateAccount([StaffRoles.Rep]);
        rep.Name = "Niamh Walsh";
        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice])), browser = site.Browser(rep);
        int id = await SaveAsync(rep, location, "Murphy Chemist");
        string page = $"/head-office/duplicates/{id}";

        // Nobody ever assigned this rep anything, and Head Office still reads who they are.
        string worklist = await ReadAsync(office, Worklist);
        Assert.Contains($@"href=""{page}""", worklist);
        Assert.Contains("Saved by Niamh Walsh on", worklist);
        Assert.Contains(": Murphy's Pharmacy, with Rep. No Accepted Orders", WebUtility.HtmlDecode(worklist));
        Assert.True(worklist.IndexOf("Duplicate Review (", StringComparison.Ordinal) < worklist.IndexOf("<h2>Orders", StringComparison.Ordinal));

        string form = await ReadAsync(office, page);
        Assert.Contains("This Prospect</th>", form);
        Assert.Matches(@"Customer<span class=""sr-only"">: [^<]+, Murphy[^<]+Pharmacy</span></th>", form);
        Assert.Contains("<caption", form);
        Assert.Contains("Notes: Ask for Mary", form);
        Assert.Contains("Keep it with Rep", form);
        Assert.Contains("Hand it over to Niamh Walsh", form);
        Assert.DoesNotContain("checked", form);
        int match = await ReadMatchAsync(id);
        (string, string)[] seen = [("Matches", $"{match}"), ("Owners", $"{match}:{owner.Subject}")];
        string undecided = await PostPageAsync(office, page, form, seen);
        Assert.Contains("Choose what this Prospect is.", undecided);
        AssertInvalid("Decision", undecided);
        foreach (string unusable in new[] { "handover", "handover-x", $"merge-{match}", "other-1" })
            await AssertStatusAsync(HttpStatusCode.BadRequest, PostAsync(office, page, form, [.. seen, ("Decision", unusable)]));
        await AssertStatusAsync(HttpStatusCode.BadRequest, PostAsync(office, page, form, ("Decision", "new")));

        // The Location went to somebody else after the page was opened.
        StaffSite.Account other = site.CreateAccount([StaffRoles.Rep]);
        await site.AssignAsync(location, other.Subject);
        string changed = await PostPageAsync(office, page, form, [.. seen, ("Decision", $"handover-{match}")]);
        Assert.Contains("Your decision was not saved", changed);
        Assert.Contains($@"value=""{match}:{other.Subject}""", changed);
        seen[1] = ("Owners", $"{match}:{other.Subject}");
        for (int i = 0; i < 2; i++)
        {
            using HttpResponseMessage saved = await PostAsync(office, page, form, [.. seen, ("Decision", $"handover-{match}")]);
            Assert.Equal(Worklist, saved.Headers.Location?.OriginalString);
        }

        worklist = await ReadAsync(office, Worklist);
        Assert.Contains("is a customer already, and is now assigned to Niamh Walsh.", worklist);
        Assert.DoesNotContain($@"href=""{page}""", worklist);
        Assert.Contains("a customer already, handed over to Niamh Walsh.", await ReadAsync(office, page));

        string mine = await ReadAsync(browser, Prospects);
        Assert.Contains("Decided by Head Office (1)</h2>", mine);
        Assert.Contains("Already a customer — now assigned to you", mine);
        Assert.Contains($@"href=""/rep/locations/{location}""", mine);
        Assert.Contains("Record Call", await ReadAsync(browser, $"/rep/locations/{location}"));
    }

    [Fact]
    public async Task Should_ShowWhoCoversItAndStopTheRep_When_HeadOfficeKeepsTheLocationWithItsRep()
    {
        (StaffSite.Account owner, int location) = await site.AddRepAsync();
        StaffSite.Account rep = site.CreateAccount([StaffRoles.Rep]);
        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice])), browser = site.Browser(rep);
        int id = await SaveAsync(rep, location, "Murphy Chemist");
        string open = await ReadAsync(browser, $"{Prospects}/{id}");
        int match = await ReadMatchAsync(id);
        string page = $"/head-office/duplicates/{id}";
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            office, page, await ReadAsync(office, page),
            ("Matches", $"{match}"), ("Owners", $"{match}:{owner.Subject}"), ("Decision", $"keep-{match}")));

        // The rep's page was still open.
        foreach ((string handler, (string, string)[] fields) in new[]
        {
            ("", new[] { ("Revision", "0"), ("Address", "12 Main Street") }), ("?handler=Rate", [("Susceptibility", "Low")])
        })
        {
            string late = await PostPageAsync(browser, $"{Prospects}/{id}{handler}", open, fields);
            Assert.Contains("because Head Office closed this Prospect in the meantime.", late);
            Assert.Contains("Already covered by Rep", late);
            Assert.DoesNotContain("Save details", late);
            Assert.DoesNotContain("Change Susceptibility", late);
        }

        string mine = await ReadAsync(browser, Prospects);
        Assert.Contains("Already covered by Rep", mine);
        Assert.DoesNotContain($"/rep/locations/{location}", mine);
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"/rep/locations/{location}"));
    }

    [Fact]
    public async Task Should_ShowBothAddresses_When_AProspectHasTheAddressOfACustomer()
    {
        (_, int location) = await site.AddRepAsync();
        StaffSite.Account rep = site.CreateAccount([StaffRoles.Rep]);
        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice])), browser = site.Browser(rep);
        int customer;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            customer = await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Locations
                .Where(l => l.Id == location).Select(l => l.CustomerId).SingleAsync();
        string shop = $"/head-office/customers/{customer}/locations/{location}";
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            office, $"{shop}?handler=SetAddress", await ReadAsync(office, shop), ("Address", "12 Main Street, Co. Wicklow")));

        // The name is like nothing that we have. The rep adds the address after the visit.
        int id = await SaveAsync(rep, location, "Harbour Vet");
        string page = $"/head-office/duplicates/{id}", mine = $"{Prospects}/{id}";
        Assert.DoesNotContain($@"href=""{page}""", await ReadAsync(office, Worklist));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, mine, await ReadAsync(browser, mine), ("Revision", "0"), ("Address", "12 Main St.")));

        Assert.Contains($@"href=""{page}""", await ReadAsync(office, Worklist));
        Assert.Matches(
            @"Address</th>\s*<td class=""typed"">12 Main St\.</td>\s*<td class=""typed"">12 Main Street, Co\. Wicklow</td>",
            await ReadAsync(office, page));

        // The rep isn't told about it.
        Assert.DoesNotContain("Co. Wicklow", await ReadAsync(browser, mine));
    }

    [Fact]
    public async Task Should_ShowBothRepsNotes_When_HeadOfficeMergesTwoProspects()
    {
        (_, int location) = await site.AddRepAsync();
        StaffSite.Account first = site.CreateAccount([StaffRoles.Rep]), second = site.CreateAccount([StaffRoles.Rep]);
        (first.Name, second.Name) = ("Aoife Byrne", "Colm Kelly");
        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        int earlier = await SaveAsync(first, location, "Harbour Vet", "Opens at ten");
        int later = await SaveAsync(second, location, "Harbour Vets");
        int match = await ReadMatchAsync(later);
        string page = $"/head-office/duplicates/{later}";
        string form = await ReadAsync(office, page);
        Assert.Matches(@"Another Prospect<span class=""sr-only"">: [^<]+</span></th>", form);
        Assert.Contains("Merge them, and Aoife Byrne goes on with the other one", form);
        Assert.Contains("Merge them, and Colm Kelly goes on with this one", form);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            office, page, form, ("Matches", $"{match}"), ("Decision", $"merge-{match}-{later}")));

        using HttpClient aoife = site.Browser(first), colm = site.Browser(second);
        Assert.Contains("Merged into the Prospect of Colm Kelly, who has your notes too", await ReadAsync(aoife, Prospects));
        Assert.Contains("Merged into the Prospect of Colm Kelly", await ReadAsync(aoife, $"{Prospects}/{earlier}"));
        Assert.Contains("Has the notes of another Prospect too", await ReadAsync(colm, Prospects));
        string kept = await ReadAsync(colm, $"{Prospects}/{later}");
        Assert.Contains("Notes: Opens at ten", kept);
        Assert.Contains("<strong>Aoife Byrne, ", kept);
        Assert.Contains("Save details", kept);
    }

    [Fact]
    public async Task Should_RefuseTheRequest_When_ItIsUnusableOrFromAnotherRole()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        int id = await SaveAsync(rep, location, "Murphy Chemist");
        int match = await ReadMatchAsync(id);
        string path = $"/api/v1/staff/head-office/duplicates/{id}", decision = path + "/decision";
        int[] seenMatchIds = [match];
        object isNew = new { outcome = "New", seenMatchIds };
        foreach (string role in new[] { StaffRoles.Rep, StaffRoles.Manager })
        {
            StaffSite.Account caller = site.CreateAccount([role]);
            using HttpClient other = site.Api(caller), browser = site.Browser(caller);
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.GetAsync("/api/v1/staff/head-office/duplicates"));
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.GetAsync(path));
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.PostAsJsonAsync(decision, isNew));
            await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync($"/head-office/duplicates/{id}"));
        }

        using HttpClient office = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        foreach (object unusable in new object[]
        {
            new { seenMatchIds }, new { outcome = "New" }, new { outcome = "New", seenMatchIds = Array.Empty<int>() },
            new { outcome = 9, seenMatchIds }, new { outcome = "New", seenMatchIds, matchId = match },
            new { outcome = "KeptWithRep", seenMatchIds }, new { outcome = "Merged", seenMatchIds, matchId = match },
            new { outcome = "HandedOver", seenMatchIds, matchId = match, keptProspectId = id }
        })
            await AssertStatusAsync(HttpStatusCode.BadRequest, office.PostAsJsonAsync(decision, unusable));
        await AssertStatusAsync(HttpStatusCode.NotFound, office.GetAsync("/api/v1/staff/head-office/duplicates/0"));
        await AssertStatusAsync(HttpStatusCode.NotFound, office.PostAsJsonAsync("/api/v1/staff/head-office/duplicates/0/decision", isNew));
        await AssertStatusAsync(HttpStatusCode.Conflict, office.PostAsJsonAsync(
            decision, new { outcome = "Merged", seenMatchIds, matchId = match, keptProspectId = id }));
        await AssertStatusAsync(HttpStatusCode.OK, office.PostAsJsonAsync(decision, isNew));
    }

    /// <summary>Saves a prospect in the town of a location, through the API as the rep's own page does.</summary>
    private async Task<int> SaveAsync(StaffSite.Account rep, int location, string name, string notes = "Ask for Mary")
    {
        int townId;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            townId = await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Locations
                .Where(l => l.Id == location).Select(l => l.TownId).SingleAsync();
        using HttpClient api = site.Api(rep);
        using HttpResponseMessage saved = await api.PostAsJsonAsync("/api/v1/staff/rep/prospects", new
        {
            submissionId = Guid.NewGuid(), name, townId, susceptibility = "High", notes
        });
        saved.EnsureSuccessStatusCode();
        return (await saved.Content.ReadFromJsonAsync<ProspectSummary>())!.Id;
    }

    private async Task<int> ReadMatchAsync(int prospect)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().DuplicateMatches
            .Where(match => match.ProspectId == prospect).Select(match => match.Id).SingleAsync();
    }
}
