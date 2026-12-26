using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class CampaignTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Endpoint = "/api/v1/staff/manager/campaigns";
    private const string ListPage = "/manager/campaigns";
    private const string Page = $"{ListPage}/new";

    private static readonly DateOnly Today = new BusinessCalendar(TimeProvider.System).Today;

    /// <summary>A county with one shop that Colm owns and one that nobody does.</summary>
    private sealed record Area(int County, int Owned, int Unassigned, StaffSite.Account Colm);

    [GeneratedRegex(@"<input type=""hidden"" name=""([^""]+)"" value=""([^""]*)""")]
    private static partial Regex HiddenField();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tags();

    [Fact]
    public async Task Should_GiveTheRepsTheirVisitsAtOnce_When_TheManagerConfirms()
    {
        Area area = await AddAreaAsync();
        using HttpClient browser = Manager();
        Assert.Contains($@"href=""{Page}""", await ReadAsync(browser, "/manager/visits"));
        Assert.Contains("There are no campaigns", await ReadAsync(browser, $"{ListPage}?after=1"));
        string form = await ReadAsync(browser, Address(area));
        Assert.Contains("2 Locations match.", Text(form));
        Assert.Contains("Without a rep (1)", form);
        Assert.Contains("Visited by the Primary Rep (1)", form);

        string preview = await PreviewAsync(browser, form, area,
        [
            ("LocationIds", $"{area.Owned}"), ($"RepIds[{area.Unassigned}]", area.Colm.Subject)
        ]);
        string impact = Text(preview[preview.IndexOf(@"id=""impact""", StringComparison.Ordinal)..]);
        Assert.Contains(@"4. Create ""Autumn range launch""?", impact);
        Assert.Contains("Colm makes 2 visits", impact);
        Assert.Contains("Colm becomes the Primary Rep of 1 Location for good", impact);
        Assert.Contains("Range launch: New sun care", impact);
        Assert.Contains("Accepted (completes the visit); Closed (the visit stays due).", impact);
        Assert.Equal(0, await CountVisitsAsync(area));

        using HttpResponseMessage confirmed = await PostAsync(browser, Page, preview, Hidden(preview));
        Assert.Equal(HttpStatusCode.Redirect, confirmed.StatusCode);
        string address = confirmed.Headers.Location!.ToString();
        string details = await ReadAsync(browser, address);
        Assert.Contains("Created 2 visits. The reps can see them now.", details);
        Assert.Contains("Accepted: completes the visit", Text(details));
        Assert.Contains($@"href=""{address}""", await ReadAsync(browser, ListPage));

        // Sending the same form twice leads to the same campaign.
        using HttpResponseMessage again = await PostAsync(browser, Page, preview, Hidden(preview));
        Assert.Equal(address, again.Headers.Location?.ToString());
        Assert.Equal(2, await CountVisitsAsync(area));

        using HttpClient rep = site.Browser(area.Colm);
        foreach (string path in new[] { "/rep/home", "/rep/planner", $"/rep/locations/{area.Unassigned}" })
        {
            string page = await ReadAsync(rep, path);
            Assert.Contains("Campaign: <strong>Autumn range launch</strong>", page);
            Assert.Contains("Range launch: New sun care", page);
            Assert.Contains(@"data-reason=""Star""", page);
        }

        Assert.Contains(
            "Campaign: <strong>Autumn range launch</strong>",
            await ReadAsync(browser, $"/manager/visits/details?repId={area.Colm.Subject}"));
    }

    [Fact]
    public async Task Should_AskWhoVisits_When_SeveralSpecialistsMatch()
    {
        Area area = await AddAreaAsync();
        StaffSite.Account aoife = await AddSpecialistAsync(area, "Aoife");
        using HttpClient browser = Manager();
        string one = await ReadAsync(browser, Address(area));
        Assert.Contains("Visited by a Specialist (2)", one);
        Assert.DoesNotContain("Without a rep", one);
        StaffSite.Account brian = await AddSpecialistAsync(area, "Brian");
        string form = await ReadAsync(browser, Address(area));
        Assert.Contains("Several Specialists (2)", form);
        (string, string)[] both = [("LocationIds", $"{area.Owned}"), ("LocationIds", $"{area.Unassigned}")];

        string undecided = await PreviewAsync(
            browser, form, area, [.. both, ($"RepIds[{area.Owned}]", area.Colm.Subject)]);
        Assert.Contains("Choose who visits 1 Location, or untick them.", undecided);
        Assert.DoesNotContain(@"id=""impact""", undecided);

        // One choice fills in for all that have none.
        string preview = await PreviewAsync(browser, form, area,
            [.. both, ($"RepIds[{area.Owned}]", area.Colm.Subject), ("RestSpecialistId", brian.Subject)]);
        string impact = Text(preview[preview.IndexOf(@"id=""impact""", StringComparison.Ordinal)..]);
        Assert.Contains("Brian makes 1 visit", impact);
        Assert.Contains("Colm makes 1 visit", impact);
        Assert.DoesNotContain("Primary Rep of", impact);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, Page, preview, Hidden(preview)));

        using HttpClient specialist = site.Browser(brian), other = site.Browser(aoife), owner = site.Browser(area.Colm);
        Assert.Contains("Autumn range launch", await ReadAsync(specialist, "/rep/home"));
        Assert.DoesNotContain("Autumn range launch", await ReadAsync(other, "/rep/home"));
        Assert.Contains("Autumn range launch", await ReadAsync(owner, "/rep/home"));
    }

    [Fact]
    public async Task Should_AskAgainAndKeepWhatWasEntered_When_SomethingIsWrong()
    {
        Area area = await AddAreaAsync();
        using HttpClient browser = Manager();
        string form = await ReadAsync(browser, Address(area));
        (string, string) ticked = ("LocationIds", $"{area.Owned}");

        Assert.Contains("Tick at least one Location.", await PreviewAsync(browser, form, area, []));
        await AssertAskedAsync("Enter a name for the campaign", ("CampaignName", " "));
        await AssertAskedAsync("The first day can't be in the past.", ("StartsOn", Iso(Today.AddDays(-1))));
        await AssertAskedAsync("The last day can't be before the first.", ("StartsOn", Iso(Today.AddDays(30))));
        await AssertAskedAsync("Enter the last day of the Due Window.", ("EndsOn", ""));
        await AssertAskedAsync("Choose a type from the list.", ("ReasonTypeId", "99"));
        await AssertAskedAsync("Enter at least one outcome that completes the visit.", ("Outcomes[0].Completes", "false"));
        await AssertAskedAsync("Enter a name for each outcome that completes the visit.", ("Outcomes[0].Name", ""));
        await AssertAskedAsync("Enter each outcome once.", ("Outcomes[1].Name", "accepted"));

        // The location goes to somebody else between the preview and the confirmation.
        string preview = await PreviewAsync(browser, form, area, [ticked]);
        await AssignAsync(area.Owned, AddRep("Aoife"));
        string changed = await PostPageAsync(browser, Page, preview, Hidden(preview));
        Assert.Contains("Nothing was created, because the Locations or their reps have changed.", changed);
        Assert.Contains("Aoife makes 1 visit", Text(changed));
        Assert.Contains(@"name=""CampaignName"" value=""Autumn range launch""", changed);
        Assert.Equal(0, await CountVisitsAsync(area));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, Page, changed, Hidden(changed)));

        async Task AssertAskedAsync(string expected, (string Name, string Value) wrong)
        {
            string html = await PreviewAsync(browser, form, area, [ticked], wrong);
            Assert.Contains(expected, html);
            Assert.DoesNotContain(@"id=""impact""", html);
            Assert.Matches($@"value=""{area.Owned}"" checked", html);
        }
    }

    [Fact]
    public async Task Should_ReadEveryField_When_AFullCampaignAssignsEveryLocation()
    {
        Area area = await AddAreaAsync();
        using HttpClient browser = Manager();
        string form = await ReadAsync(browser, Address(area));
        int[] ids = [.. Enumerable.Range(1_000_000, CampaignRules.MaxLocations)];

        // None of these exists, which the page can only say once it has read them all.
        string html = await PostPageAsync(browser, Page, form,
        [
            .. Fields(area), ("Key", $"{Guid.NewGuid()}"),
            .. ids.Select(id => ("LocationIds", $"{id}")), .. ids.Select(id => ("AssignIds", $"{id}")),
            .. ids.Select(id => ($"RepIds[{id}]", area.Colm.Subject))
        ]);

        Assert.Contains("Nothing was created", html);
    }

    [Fact]
    public async Task Should_RefuseTheRequest_When_ItIsNotAManagersOrIsUnusable()
    {
        Area area = await AddAreaAsync();
        var valid = new
        {
            key = Guid.NewGuid(), name = "Launch", startsOn = Today, endsOn = Today.AddDays(5),
            outcomes = new[] { new { name = "Accepted", completesVisit = true } },
            visits = new[] { new { locationId = area.Owned, repId = area.Colm.Subject, assignsLocation = false } }
        };
        foreach (string role in new[] { StaffRoles.Rep, StaffRoles.HeadOffice, "SysAdmin" })
        {
            StaffSite.Account caller = site.CreateAccount([role]);
            using HttpClient other = site.Api(caller), browser = site.Browser(caller);
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.PostAsJsonAsync(Endpoint, valid));
            foreach (string path in new[] { Endpoint, $"{Endpoint}/new", $"{Endpoint}/1" })
                await AssertStatusAsync(HttpStatusCode.Forbidden, other.GetAsync(path));
            foreach (string path in new[] { ListPage, Page, $"{ListPage}/1" })
                await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(path));
        }

        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.Manager])), manager = Manager();
        foreach (object unusable in new object[]
        {
            valid with { key = Guid.Empty },
            valid with { name = " " },
            valid with { startsOn = Today.AddDays(-1) },
            valid with { endsOn = Today.AddDays(400) },
            valid with { outcomes = [] },
            valid with { visits = [] },
            valid with { visits = [valid.visits[0], valid.visits[0]] },
            valid with { visits = [new { locationId = area.Unassigned, repId = "nobody", assignsLocation = true }] },
            new { valid.key, valid.name, valid.startsOn, valid.endsOn, valid.outcomes }
        })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(Endpoint, unusable));

        await AssertStatusAsync(HttpStatusCode.Conflict, api.PostAsJsonAsync(
            Endpoint,
            valid with { visits = [new { locationId = area.Owned, repId = "nobody", assignsLocation = false }] }));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.GetAsync($"{Endpoint}/999999"));
        await AssertStatusAsync(HttpStatusCode.NotFound, manager.GetAsync($"{ListPage}/999999"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, manager.GetAsync($"{Page}?area=Town-1"));
        Assert.Equal(0, await CountVisitsAsync(area));
    }

    private HttpClient Manager() => site.Browser(site.CreateAccount([StaffRoles.Manager]));

    private StaffSite.Account AddRep(string name)
    {
        StaffSite.Account rep = site.CreateAccount([StaffRoles.Rep]);
        rep.Name = name;
        return rep;
    }

    private static string Address(Area area) => $"{Page}?area=County-{area.County}";

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Text(string html) => Regex.Replace(Tags().Replace(html, " "), @"\s+", " ");

    private static (string Name, string Value)[] Fields(Area area) =>
    [
        ("Area", $"County-{area.County}"), ("CampaignName", "Autumn range launch"), ("StartsOn", Iso(Today)),
        ("EndsOn", Iso(Today.AddDays(10))), ("ReasonTypeId", "2"), ("Reason", "New sun care"),
        ("Outcomes[0].Name", "Accepted"), ("Outcomes[0].Completes", "true"), ("Outcomes[1].Name", "Closed")
    ];

    /// <param name="changed">The field to send instead of the usual one.</param>
    private static Task<string> PreviewAsync(
        HttpClient browser,
        string html,
        Area area,
        (string, string)[] visits,
        (string Name, string Value)? changed = null) =>
        PostPageAsync(browser, $"{Page}?handler=Preview", html,
        [
            .. Fields(area).Where(field => field.Name != changed?.Name), ("Key", $"{Guid.NewGuid()}"), .. visits,
            .. changed is { } field ? [field] : Array.Empty<(string, string)>()
        ]);

    /// <summary>The hidden fields of the form that confirms the campaign, which comes last.</summary>
    private static (string, string)[] Hidden(string html) =>
    [
        .. HiddenField().Matches(html[html.IndexOf(@"id=""impact""", StringComparison.Ordinal)..])
            .Where(field => !field.Groups[1].Value.StartsWith("__", StringComparison.Ordinal))
            .Select(field => (field.Groups[1].Value, field.Groups[2].Value))
    ];

    private Task<int> CountVisitsAsync(Area area) => WithDbAsync(db =>
        db.VisitDues.CountAsync(due => due.LocationId == area.Owned || due.LocationId == area.Unassigned));

    private async Task<T> WithDbAsync<T>(Func<OrderingDbContext, Task<T>> action)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<OrderingDbContext>());
    }

    private async Task AssignAsync(int shop, StaffSite.Account rep)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        CoverageStore store = scope.ServiceProvider.GetRequiredService<CoverageStore>();
        var place = new PlaceKey(CoverageLevel.Location, shop);
        AssignmentImpact impact = (await store.PreviewAsync(place, rep.Subject))!;
        Assert.Equal(AssignStatus.Assigned, await store.AssignAsync(
            place, new StaffMember(rep.Subject, rep.Name!, rep.Email), "manager",
            [.. impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count))]));
    }

    private async Task<StaffSite.Account> AddSpecialistAsync(Area area, string name)
    {
        StaffSite.Account rep = AddRep(name);
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        SpecialistStore store = scope.ServiceProvider.GetRequiredService<SpecialistStore>();
        (IReadOnlyList<ScopeGroup> groups, IReadOnlyList<ScopeProblem> problems) = await store.ResolveAsync(
            [new ScopeGroupEntry(null, new PlaceKey(CoverageLevel.County, area.County), null, null, [])]);
        Assert.Empty(problems);
        await store.AssignAsync(new StaffMember(rep.Subject, name, rep.Email), groups, "manager");
        return rep;
    }

    private async Task<Area> AddAreaAsync()
    {
        StaffSite.Account colm = AddRep("Colm");
        Area area = await WithDbAsync(async db =>
        {
            var geography = new GeographyStore(db);
            var customers = new CustomerStore(db);
            string unique = Guid.NewGuid().ToString("N");
            int region = (await geography.AddAsync($"Leinster {unique}", null, null)).Place!.Id;
            int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
            int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
            int customer = (await customers.AddAsync($"Murphy {unique}"))!.Id;
            return new Area(
                county,
                (await customers.AddLocationAsync(customer, "Murphy's", town)).Location!.Id,
                (await customers.AddLocationAsync(customer, "Byrne's", town)).Location!.Id,
                colm);
        });
        await AssignAsync(area.Owned, colm);
        return area;
    }
}
