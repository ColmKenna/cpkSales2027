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
        Assert.Contains("Accepted Completes the visit 0", Text(details));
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

        // The Due Reason Type is archived between the preview and the confirmation.
        string typed = await PreviewAsync(browser, form, area, [ticked]);
        await SetTypeArchivedAsync(true);
        string untyped = await PostPageAsync(browser, Page, typed, Hidden(typed));
        await SetTypeArchivedAsync(false);
        Assert.Contains("because the Due Reason Type can't be chosen any more.", untyped);
        Assert.Contains("Choose a type from the list.", untyped);
        Assert.DoesNotContain(@"id=""impact""", untyped);

        // The location goes to somebody else between the preview and the confirmation.
        string preview = await PreviewAsync(browser, form, area, [ticked]);
        await AssignAsync(area.Owned, AddRep("Aoife"));
        string changed = await PostPageAsync(browser, Page, preview, Hidden(preview));
        Assert.Contains("Nothing was created, because the Locations or their reps have changed.", changed);
        Assert.Contains("Aoife makes 1 visit", Text(changed));
        Assert.Contains(@"name=""CampaignName"" value=""Autumn range launch""", changed);
        Assert.Equal(0, await CountVisitsAsync(area));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, Page, changed, Hidden(changed)));

        Task SetTypeArchivedAsync(bool isArchived) =>
            WithDbAsync(db => new DueReasonTypeStore(db).SetArchivedAsync(2, isArchived));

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
    public async Task Should_ShowHowFarItIsAndChangeIt_When_TheManagerFollowsACampaign()
    {
        Area area = await AddAreaAsync();
        StaffSite.Account aoife = await AddSpecialistAsync(area, "Aoife");
        using HttpClient browser = Manager(), specialist = site.Browser(aoife);
        string address = await CreateAsync(browser, area, [(area.Owned, area.Colm), (area.Unassigned, aoife)]);
        using (HttpClient colm = site.Api(area.Colm))
            await AssertStatusAsync(HttpStatusCode.OK, colm.PostAsJsonAsync(
                $"/api/v1/staff/rep/locations/{area.Owned}/calls",
                new
                {
                    submissionId = Guid.NewGuid(), channel = "InPerson",
                    outcomeIds = new[] { await OutcomeAsync(area.Owned, "Accepted") }
                }));
        int open = await VisitIdAsync(area.Unassigned), done = await VisitIdAsync(area.Owned);

        string page = await ReadAsync(browser, address);
        string text = Text(page);
        Assert.Contains("1 of 2 done · 1 to do", text);
        Assert.Contains("Accepted Completes the visit 1", text);
        Assert.Contains("Closed The visit stays due 0", text);
        Assert.Contains("No outcome yet 1", text);
        Assert.Contains("Aoife : 0 of 1 done · 1 to do", text);
        Assert.Contains("Colm : 1 of 1 done", text);
        Assert.Contains("Outcome: Accepted", text);
        Assert.Contains($@"name=""VisitIds"" value=""{open}""", page);
        Assert.DoesNotContain($@"name=""VisitIds"" value=""{done}""", page);
        Assert.Contains("1 of 2 done", await ReadAsync(browser, ListPage));

        // A later due date.
        string longer = Iso(Today.AddDays(20));
        Assert.Contains("must be later than the one now", await PostPageAsync(
            browser, $"{address}?handler=PreviewExtend", page, ("EndsOn", Iso(Today.AddDays(10)))));
        Assert.Contains("Enter the new due date.", await PostPageAsync(
            browser, $"{address}?handler=PreviewExtend", page, ("EndsOn", "soon")));
        string extend = await PostPageAsync(browser, $"{address}?handler=PreviewExtend", page, ("EndsOn", longer));
        Assert.Contains("1 open visit gets until then", Text(extend));
        Assert.Equal(Today.AddDays(10), await DueByAsync());
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, $"{address}?handler=Extend", extend, ("seen", Iso(Today.AddDays(10))), ("EndsOn", longer)));
        Assert.Equal(Today.AddDays(20), await DueByAsync());
        Assert.Contains("Extended the due date to", await ReadAsync(browser, address));
        Assert.Contains("this campaign has changed", await PostPageAsync(
            browser, $"{address}?handler=Extend", page, ("seen", Iso(Today.AddDays(10))), ("EndsOn", Iso(Today.AddDays(30)))));

        // Cancelling a visit.
        Assert.Contains("Tick at least one visit.", await PostPageAsync(browser, $"{address}?handler=PreviewCancel", page));
        Assert.Contains("there is nothing to cancel", await PostPageAsync(
            browser, $"{address}?handler=PreviewCancel", page, ("VisitIds", $"{done}")));
        string cancel = await PostPageAsync(browser, $"{address}?handler=PreviewCancel", page, ("VisitIds", $"{open}"));
        Assert.Contains("Cancel 1 visit?", cancel);
        Assert.Contains("Autumn range launch", await ReadAsync(specialist, "/rep/planner"));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, $"{address}?handler=Cancel", cancel, ("VisitIds", $"{open}"), ("VisitIds", $"{done}")));
        string after = await ReadAsync(browser, address);
        Assert.Contains("Cancelled 1 visit. The reps don't have to make it any more. 1 visit left unchanged", after);
        Assert.Contains("1 of 1 done · 1 cancelled", Text(after));
        Assert.Contains("Cancelled by a manager", after);
        Assert.DoesNotContain("Extend the due date</h3>", after);
        Assert.DoesNotContain("Autumn range launch", await ReadAsync(specialist, "/rep/planner"));

        Task<int> VisitIdAsync(int shop) => WithDbAsync(db =>
            db.VisitDues.Where(due => due.LocationId == shop).Select(due => due.Id).SingleAsync());

        Task<DateOnly> DueByAsync() => WithDbAsync(db =>
            db.VisitDues.Where(due => due.Id == open).Select(due => due.EndsOn).SingleAsync());
    }

    [Fact]
    public async Task Should_AskForTheOutcome_When_TheRepRecordsACall()
    {
        Area area = await AddAreaAsync();
        using HttpClient browser = Manager(), rep = site.Browser(area.Colm), api = site.Api(area.Colm);
        string address = await CreateAsync(browser, area, [(area.Owned, area.Colm)]);
        int campaign = int.Parse(address.Split('/')[^1], CultureInfo.InvariantCulture);
        int accepted = await OutcomeAsync(area.Owned, "Accepted"), closed = await OutcomeAsync(area.Owned, "Closed");
        string location = $"/rep/locations/{area.Owned}", page = $"{location}/calls/new", field = $"Outcomes[{campaign}]";
        string form = await ReadAsync(rep, page);
        Assert.Contains(@"What was the outcome of ""Autumn range launch""?", form);
        Assert.Contains("Range launch: New sun care", form);
        Assert.Contains($@"name=""{field}"" value="""" checked", form);
        Assert.Contains("Accepted Completes the visit", Text(form));
        Assert.Contains("Closed The visit stays due", Text(form));

        // Without an outcome the summary says what that means, and with one it is enough to save.
        string[] ids = [$"{Guid.NewGuid()}", $"{Guid.NewGuid()}"];
        Assert.Contains("A campaign outcome is enough too.", await PostPageAsync(rep, page, form, Call(ids[0], "InPerson", "")));
        Assert.Contains("Autumn range launch: No outcome The visit stays due", Text(await PostPageAsync(
            rep, page, form, [.. Call(ids[0], "InPerson", ""), ("PitchNotes", "Pitched")])));
        string summary = await PostPageAsync(rep, page, form, Call(ids[0], "InPerson", $"{closed}"));
        Assert.Contains("Autumn range launch: Closed The visit stays due", Text(summary));
        Assert.Contains($@"name=""{field}"" value=""{closed}""", summary);
        string changing = await PostPageAsync(rep, $"{page}?handler=Edit", summary, Call(ids[0], "InPerson", $"{closed}"));
        Assert.Contains($@"name=""{field}"" value=""{closed}"" checked", changing);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            rep, page, summary, [.. Call(ids[0], "InPerson", $"{closed}"), ("confirmed", "true")]));
        Assert.Contains("0 of 1 done", await ReadAsync(browser, address));
        Assert.Contains("Outcome: Closed", Text(await ReadAsync(browser, address)));

        // The rep corrects it, which completes the visit while another form is still open.
        string saved = $"{location}/calls/{await WithDbAsync(db => db.Calls.Where(call => call.LocationId == area.Owned).Select(call => call.Id).SingleAsync())}";
        Assert.Contains("Closed", await ReadAsync(rep, saved));
        Assert.Contains("This Call did not complete the visit.", await ReadAsync(rep, saved));
        string edit = await ReadAsync(rep, $"{saved}/edit");
        Assert.Contains($@"name=""{field}"" value=""{closed}"" checked", edit);
        Assert.Contains("A saved Call cannot be deleted", await PostPageAsync(
            rep, $"{saved}/edit", edit, ("Revision", "0"), ("Channel", "InPerson"), (field, "")));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            rep, $"{saved}/edit", edit, ("Revision", "0"), ("Channel", "InPerson"), (field, $"{accepted}")));
        Assert.Contains("This Call completed the visit.", await ReadAsync(rep, saved));
        Assert.Contains("It stays done, whatever you choose here.", await ReadAsync(rep, $"{saved}/edit"));
        Assert.Contains("1 of 1 done", await ReadAsync(browser, address));

        string refused = await PostPageAsync(
            rep, page, summary, [.. Call(ids[1], "InPerson", $"{accepted}"), ("confirmed", "true"), ("PitchNotes", "Pitched")]);
        Assert.Contains(@"The visit for ""Autumn range launch"" was made or cancelled since", refused);
        Assert.DoesNotContain(field, refused);
        Assert.Contains("Pitched</textarea>", refused);
        Assert.DoesNotContain("What was the outcome of", await ReadAsync(rep, page));

        // The API holds to the same rules.
        string calls = $"/api/v1/staff{location}/calls";
        await AssertStatusAsync(HttpStatusCode.PreconditionFailed, api.PostAsJsonAsync(
            calls, new { submissionId = Guid.NewGuid(), channel = "Phone", outcomeIds = new[] { accepted } }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(
            calls, new { submissionId = Guid.NewGuid(), channel = "Phone", outcomeIds = new[] { accepted, accepted } }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PutAsJsonAsync($"/api/v1/staff{saved}", new
        {
            revision = 1, channel = "InPerson", pitchNotes = (string?)null, stock = Array.Empty<object>(),
            competitorNotes = Array.Empty<object>()
        }));
        using HttpClient other = site.Api(AddRep("Aoife"));
        await AssertStatusAsync(HttpStatusCode.NotFound, other.GetAsync($"/api/v1/staff{location}/campaigns"));

        (string, string)[] Call(string id, string channel, string outcome) =>
            [("SubmissionId", id), ("Channel", channel), (field, outcome)];
    }

    [Fact]
    public async Task Should_ReadEveryTick_When_AllVisitsOfAFullCampaignAreTicked()
    {
        Area area = await AddAreaAsync();
        using HttpClient browser = Manager();
        string address = await CreateAsync(browser, area, [(area.Owned, area.Colm)]);

        // None of these is the campaign's, which the page can only say once it has read them all.
        string html = await PostPageAsync(
            browser, $"{address}?handler=PreviewCancel", await ReadAsync(browser, address),
            [.. Enumerable.Range(1_000_000, CampaignRules.MaxLocations).Select(id => ("VisitIds", $"{id}"))]);

        Assert.Contains("there is nothing to cancel", html);
    }

    [Fact]
    public async Task Should_RefuseTheChange_When_ItIsNotAManagersOrIsUnusable()
    {
        Area area = await AddAreaAsync();
        StaffSite.Account fiona = site.CreateAccount([StaffRoles.Manager]);
        using HttpClient browser = Manager(), api = site.Api(fiona), rep = site.Api(area.Colm);
        string address = await CreateAsync(browser, area, [(area.Owned, area.Colm)]);
        string campaign = $"{Endpoint}/{address.Split('/')[^1]}", unknown = $"{Endpoint}/999999";
        var valid = new { seen = Today.AddDays(10), endsOn = Today.AddDays(12) };

        await AssertStatusAsync(HttpStatusCode.Forbidden, rep.PutAsJsonAsync($"{campaign}/deadline", valid));
        await AssertStatusAsync(
            HttpStatusCode.Forbidden, rep.PostAsJsonAsync($"{campaign}/cancelled-visits", new { visitIds = new[] { 1 } }));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.PutAsJsonAsync($"{unknown}/deadline", valid));
        await AssertStatusAsync(
            HttpStatusCode.NotFound, api.PostAsJsonAsync($"{unknown}/cancelled-visits", new { visitIds = new[] { 1 } }));
        foreach (object unusable in new object[]
                     { new { valid.endsOn }, new { valid.seen }, new { valid.seen, endsOn = Today.AddDays(400) } })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PutAsJsonAsync($"{campaign}/deadline", unusable));
        await AssertStatusAsync(
            HttpStatusCode.Conflict, api.PutAsJsonAsync($"{campaign}/deadline", valid with { seen = Today.AddDays(9) }));
        foreach (object unusable in new object[] { new { }, new { visitIds = Array.Empty<int>() } })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync($"{campaign}/cancelled-visits", unusable));
        Assert.Equal(1, await CountVisitsAsync(area));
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

    /// <summary>Creates a campaign for visits by specialists or owners, and returns the address of its page.</summary>
    private static async Task<string> CreateAsync(
        HttpClient browser, Area area, (int Shop, StaffSite.Account Rep)[] visits)
    {
        string form = await ReadAsync(browser, Address(area));
        string preview = await PreviewAsync(browser, form, area,
        [
            .. visits.Select(visit => ("LocationIds", $"{visit.Shop}")),
            .. visits.Select(visit => ($"RepIds[{visit.Shop}]", visit.Rep.Subject))
        ]);
        using HttpResponseMessage created = await PostAsync(browser, Page, preview, Hidden(preview));
        Assert.Equal(HttpStatusCode.Redirect, created.StatusCode);
        return created.Headers.Location!.ToString();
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

    private Task<int> OutcomeAsync(int shop, string name) => WithDbAsync(db => db.CampaignOutcomes
        .Where(outcome => outcome.Name == name &&
            db.VisitDues.Any(due => due.LocationId == shop && due.CampaignId == outcome.CampaignId))
        .Select(outcome => outcome.Id)
        .SingleAsync());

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
