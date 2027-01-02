using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class BatchTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Batches = "/api/v1/staff/manager/territories/batches";
    private const string ListPage = "/manager/territories/batches";
    private const string Page = $"{ListPage}/new";

    private sealed record Area(int WicklowId, int RathdrumId, int ArklowId, int[] Rathdrum, int[] Arklow);

    [GeneratedRegex(@"name=""LocationIds"" value=""(\d+)""( checked=""checked"")?")]
    private static partial Regex LocationBox();

    [GeneratedRegex(@"name=""Keys"" value=""([\d-]+)""( checked=""checked"")?")]
    private static partial Regex KeyBox();

    [Fact]
    public async Task Should_ReassignFilteredLocationsAsANamedBatch_When_Confirmed()
    {
        Area area = await AddAreaAsync(inRathdrum: 23, inArklow: 2);
        StaffSite.Account colm = AddRep("Colm");
        StaffSite.Account aoife = AddRep("Aoife");
        await AssignAsync(new PlaceKey(CoverageLevel.County, area.WicklowId), colm);
        using HttpClient browser = Manager();
        Assert.Contains($@"href=""{ListPage}""", await browser.GetStringAsync("/manager/territories"));
        Assert.Contains($@"href=""{Page}""", await browser.GetStringAsync(ListPage));

        Assert.Contains("Colm owns 25 Locations.", Text(await browser.GetStringAsync(Address(colm))));
        string filtered = await browser.GetStringAsync($"{Address(colm)}&area=Town-{area.RathdrumId}");
        Assert.Contains("23 of Colm's 25 Locations match.", Text(filtered));
        Assert.Equal(area.Rathdrum.Order(), Ticked(filtered).Order());

        string preview = await PreviewAsync(browser, filtered, colm, aoife, area, "Paternity cover", area.Rathdrum);
        Assert.Contains(@"4. Reassign to Aoife as ""Paternity cover""?", Text(preview));
        Assert.Contains("23 Locations move from Colm to Aoife", Text(preview));
        Assert.Contains("Colm keeps 2 Locations", Text(preview));

        using HttpResponseMessage confirmed = await PostAsync(browser, Page, preview, Hidden(preview));
        Assert.Equal(HttpStatusCode.Redirect, confirmed.StatusCode);
        string batch = await browser.GetStringAsync(confirmed.Headers.Location);
        Assert.Contains("Reassigned 23 Locations to Aoife.", batch);
        Assert.Contains("23 Locations went from Colm to Aoife", Text(batch));
        Assert.Contains("Paternity cover Colm Aoife 23", Text(await browser.GetStringAsync(ListPage)));

        string coverage = Text(await browser.GetStringAsync(
            $"/manager/territories/location/{area.Rathdrum[0]}/coverage"));
        Assert.Contains("Effective owner: Aoife (assigned directly)", coverage);
        Assert.Contains("This Location, in batch Paternity cover", coverage);
        Assert.Contains("Colm Owner before Wicklow (County)", coverage);

        // The same form again, from another tab.
        using HttpResponseMessage late = await PostAsync(browser, Page, preview, Hidden(preview));
        Assert.Contains("23 Locations that were ticked can no longer be reassigned", await ReadTextAsync(late));
    }

    [Fact]
    public async Task Should_LeaveOutUntickedLocations_When_Previewed()
    {
        Area area = await AddAreaAsync(inRathdrum: 3, inArklow: 0);
        StaffSite.Account colm = AddRep("Colm");
        StaffSite.Account aoife = AddRep("Aoife");
        await AssignAsync(new PlaceKey(CoverageLevel.County, area.WicklowId), colm);
        using HttpClient browser = Manager();
        string form = await browser.GetStringAsync(Address(colm));

        string preview = await PreviewAsync(browser, form, colm, aoife, area, "Cover", area.Rathdrum[..1]);

        Assert.Contains("1 Location moves from Colm to Aoife", Text(preview));
        Assert.Equal(area.Rathdrum[..1], Ticked(preview[..preview.IndexOf(@"id=""impact""", StringComparison.Ordinal)]));
        using HttpResponseMessage confirmed = await PostAsync(browser, Page, preview, Hidden(preview));
        Assert.Equal(HttpStatusCode.Redirect, confirmed.StatusCode);
        Assert.Contains("Colm owns 2 Locations.", Text(await browser.GetStringAsync(Address(colm))));
    }

    [Fact]
    public async Task Should_MoveOrLeaveEachOpenVisit_When_TheManagerDecidesTheHandover()
    {
        const string finish = "Handover — finish visit";
        Area area = await AddAreaAsync(inRathdrum: 9, inArklow: 0);
        StaffSite.Account colm = AddRep("Colm");
        StaffSite.Account aoife = AddRep("Aoife");
        await AssignAsync(new PlaceKey(CoverageLevel.County, area.WicklowId), colm);
        DateOnly today = await AddVisitsAsync(area.Rathdrum);
        using HttpClient browser = Manager(), colms = site.Browser(colm), aoifes = site.Browser(aoife);
        string form = await browser.GetStringAsync(Address(colm));

        // Apply to all: the first shop goes, and its visit stays.
        int first = area.Rathdrum[0], second = area.Rathdrum[1], third = area.Rathdrum[2];
        string one = await PreviewAsync(browser, form, colm, aoife, area, "First", [first]);
        Assert.Contains("What happens to 1 open visit?", Text(one));
        await AssertStatusAsync(
            HttpStatusCode.BadRequest, PostAsync(browser, Page, one, [.. Hidden(one), ("Visits", "Lose")]));
        await AssertStatusAsync(
            HttpStatusCode.Redirect, PostAsync(browser, Page, one, [.. Hidden(one), ("Visits", "Leave")]));

        // Per visit: of two more, one stays.
        string two = await PreviewAsync(browser, form, colm, aoife, area, "Second", [second, third]);
        Assert.Contains("What happens to 2 open visits?", Text(two));
        Assert.Contains("Tick the visits to leave with Colm", Text(two));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, Page, two, [.. Hidden(two), ("Visits", "Choose"), ("LeaveVisitsAt", $"{second}")]));

        // Colm finishes two, and can work there. Aoife inherits the third.
        string home = await colms.GetStringAsync("/rep/home");
        Assert.Contains($"<h2>{finish}</h2>", WebUtility.HtmlDecode(home));
        Assert.Contains("This Location is Aoife's now.", Text(home));
        Assert.Contains($@"href=""/rep/locations/{first}""", home);
        Assert.Contains($@"href=""/rep/locations/{second}""", home);
        Assert.DoesNotContain($@"href=""/rep/locations/{third}""", home);
        string hub = Text(await colms.GetStringAsync($"/rep/locations/{first}"));
        Assert.Contains($"{finish}. This Location is Aoife's now. You can work here until you have made the visit.", hub);
        await AssertStatusAsync(HttpStatusCode.OK, colms.GetAsync($"/rep/locations/{first}/calls/new"));
        Assert.Contains("No longer assigned to you", await colms.GetStringAsync($"/rep/locations/{third}"));
        Assert.Contains($"· {finish}", Text(await colms.GetStringAsync("/rep/locations")));
        Assert.Contains(finish, Text(await colms.GetStringAsync($"/rep/planner?week={today.AddDays(1):yyyy-MM-dd}")));

        Assert.Contains("Inherited from Colm", Text(await aoifes.GetStringAsync("/rep/planner")));
        Assert.Contains("· Inherited from Colm", Text(await aoifes.GetStringAsync($"/rep/locations/{third}")));
        Assert.Contains("· Colm finishes this visit", Text(await aoifes.GetStringAsync($"/rep/locations/{first}")));
        Assert.DoesNotContain(finish, Text(await aoifes.GetStringAsync("/rep/home")));
        Assert.Contains("Open · Colm finishes this visit", Text(await browser.GetStringAsync(
            $"/manager/territories/location/{first}/coverage")));

        // Someone who is not a rep any more can't finish anything.
        string last = await PreviewAsync(browser, form, colm, aoife, area, "Third", area.Rathdrum[3..]);
        colm.Roles = [];
        using HttpResponseMessage refused =
            await PostAsync(browser, Page, last, [.. Hidden(last), ("Visits", "Leave")]);
        string again = await refused.Content.ReadAsStringAsync();
        Assert.Contains("Nothing was reassigned, because Colm is no longer a rep.", Text(again));
        Assert.Contains("6 open visits go to Aoife, because Colm is no longer a rep.", Text(again));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, Page, again, Hidden(again)));
        Assert.Equal(2, await site.WithDbAsync(db => db.VisitDues.CountAsync(due => due.LeftWithId == colm.Subject)));
    }

    [Fact]
    public async Task Should_ReadEveryField_When_AFullBatchLeavesEveryVisit()
    {
        StaffSite.Account colm = AddRep("Colm");
        using HttpClient browser = Manager();
        string form = await browser.GetStringAsync(Page);

        // Not one of these is Colm's, which the page can only say once it has read them all.
        int[] ids = [.. Enumerable.Range(1_000_000, BatchLimits.MaxLocations)];
        string html = await PostPageAsync(browser, Page, form,
        [
            ("FromRepId", colm.Subject), ("ToRepId", AddRep("Aoife").Subject), ("BatchName", "Full"), ("Visits", "Choose"),
            .. ids.Select(id => ("LocationIds", $"{id}")), .. ids.Select(id => ("LeaveVisitsAt", $"{id}"))
        ]);

        Assert.Contains("1000 Locations that were ticked can no longer be reassigned", Text(html));
    }

    [Fact]
    public async Task Should_AskAgainAndChangeNothing_When_TheChoiceCannotBeSaved()
    {
        Area area = await AddAreaAsync(inRathdrum: 2, inArklow: 0);
        StaffSite.Account colm = AddRep("Colm");
        StaffSite.Account aoife = AddRep("Aoife");
        StaffSite.Account brian = AddRep("Brian");
        await AssignAsync(new PlaceKey(CoverageLevel.County, area.WicklowId), colm);
        using HttpClient browser = Manager();
        string form = await browser.GetStringAsync(Address(colm));

        string noneTicked = await PreviewAsync(browser, form, colm, aoife, area, "Cover", []);
        Assert.Contains("Tick at least one Location.", noneTicked);
        AssertInvalid("LocationIds", noneTicked);
        Assert.Contains("Enter a name for the batch", await PreviewAsync(
            browser, form, colm, aoife, area, " ", area.Rathdrum));
        Assert.Contains("Enter a name for the batch", await PreviewAsync(
            browser, form, colm, aoife, area, new string('x', 101), area.Rathdrum));
        Assert.Contains("Choose two different reps.", await PreviewAsync(
            browser, form, colm, colm, area, "Cover", area.Rathdrum));
        await AssertStatusAsync(HttpStatusCode.BadRequest, browser.GetAsync($"{Address(colm)}&area=Region-1"));

        string preview = await PreviewAsync(browser, form, colm, aoife, area, "Cover", area.Rathdrum);
        await AssignAsync(new PlaceKey(CoverageLevel.Location, area.Rathdrum[0]), brian);
        using HttpResponseMessage changed = await PostAsync(browser, Page, preview, Hidden(preview));
        string html = await changed.Content.ReadAsStringAsync();
        Assert.Contains("1 Location that was ticked can no longer be reassigned from Colm", Text(html));
        Assert.Equal(area.Rathdrum[1..], Ticked(html));
        Assert.DoesNotContain(@"id=""impact""", html);

        preview = await PreviewAsync(browser, html, colm, aoife, area, "Cover", area.Rathdrum[1..]);
        aoife.Roles = [];
        using HttpResponseMessage left = await PostAsync(browser, Page, preview, Hidden(preview));
        Assert.Contains("This person is no longer a rep.", await ReadTextAsync(left));
        Assert.False(await site.WithDbAsync(db => db.AssignmentBatches.AnyAsync(b => b.FromRepId == colm.Subject)));
    }

    [Fact]
    public async Task Should_RefuseTheCaller_When_TheyAreNotAManagerOrSendAnUnusableRequest()
    {
        Area area = await AddAreaAsync(inRathdrum: 1, inArklow: 0);
        StaffSite.Account colm = AddRep("Colm");
        StaffSite.Account aoife = AddRep("Aoife");
        await AssignAsync(new PlaceKey(CoverageLevel.County, area.WicklowId), colm);
        var valid = new
        {
            name = "Cover", fromRepId = colm.Subject, toRepId = aoife.Subject, locationIds = area.Rathdrum
        };
        foreach (string role in new[] { "Field Salesperson", "Head Office User", "SysAdmin" })
        {
            StaffSite.Account caller = site.CreateAccount([role]);
            using HttpClient other = site.Api(caller);
            using HttpClient browser = site.Browser(caller);
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.PostAsJsonAsync(Batches, valid));
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.PostAsJsonAsync(
                $"{Batches}/1/reversal", new { keys = new[] { "1-1-1" } }));
            foreach (string path in new[] { Batches, $"{Batches}/new", $"{Batches}/1", $"{Batches}/1/reversal" })
                await AssertStatusAsync(HttpStatusCode.Forbidden, other.GetAsync(path));
            foreach (string path in new[] { ListPage, Page, $"{ListPage}/1", $"{ListPage}/1/reverse" })
                await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(path));
        }

        using HttpClient api = site.Api(site.CreateAccount(["Sales Manager"]));
        foreach (object unusable in new object[]
        {
            valid with { name = " " },
            valid with { name = new string('x', 101) },
            valid with { toRepId = colm.Subject },
            valid with { toRepId = "nobody" },
            valid with { locationIds = [] },
            valid with { locationIds = [.. Enumerable.Range(1, 1001)] },
            new { valid.name, valid.fromRepId, valid.toRepId }
        })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(Batches, unusable));

        await AssertStatusAsync(
            HttpStatusCode.Conflict, api.PostAsJsonAsync(Batches, valid with { fromRepId = "nobody" }));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.GetAsync($"{Batches}/999999"));

        const string reversal = $"{Batches}/999999/reversal";
        await AssertStatusAsync(HttpStatusCode.NotFound, api.GetAsync(reversal));
        await AssertStatusAsync(
            HttpStatusCode.Conflict, api.PostAsJsonAsync(reversal, new { keys = new[] { "1-1-1" } }));
        foreach (object unusable in new object[]
        {
            new { },
            new { keys = Array.Empty<string>() },
            new { keys = new string?[] { null } },
            new { keys = Enumerable.Range(1, 1001).Select(i => $"{i}") }
        })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(reversal, unusable));
        using HttpClient manager = Manager();
        await AssertStatusAsync(HttpStatusCode.NotFound, manager.GetAsync($"{ListPage}/999999/reverse"));
    }

    [Fact]
    public async Task Should_ReturnTheUnchangedLocationsAndFlagTheOthers_When_Reversed()
    {
        Area area = await AddAreaAsync(inRathdrum: 23, inArklow: 0);
        StaffSite.Account colm = AddRep("Colm");
        StaffSite.Account aoife = AddRep("Aoife");
        StaffSite.Account brian = AddRep("Brian");
        await AssignAsync(new PlaceKey(CoverageLevel.County, area.WicklowId), colm);
        int batch = await ReassignAsync(colm, aoife, area.Rathdrum);
        foreach (int id in area.Rathdrum[..2])
            await AssignAsync(new PlaceKey(CoverageLevel.Location, id), brian);
        using HttpClient browser = Manager();
        string address = $"{ListPage}/{batch}/reverse";
        Assert.Contains($@"href=""{address}""", await browser.GetStringAsync($"{ListPage}/{batch}"));

        string form = await browser.GetStringAsync(address);

        Assert.Contains("Unchanged since the batch (21)", Text(form));
        Assert.Contains("Changed since the batch (2)", Text(form));
        Assert.Contains("Returns to Colm (via Wicklow)", Text(form));
        Assert.Contains(
            "Reassigned since. Now with Brian (assigned directly). Would go to Colm (via Wicklow).", Text(form));
        string[] ticked = TickedKeys(form);
        Assert.Equal(
            area.Rathdrum[2..].Order(),
            ticked.Select(key => int.Parse(key[..key.IndexOf('-', StringComparison.Ordinal)])).Order());

        using HttpResponseMessage reversed = await PostKeysAsync(browser, address, form, ticked);
        Assert.Equal(HttpStatusCode.Redirect, reversed.StatusCode);
        string details = Text(await browser.GetStringAsync(reversed.Headers.Location));
        Assert.Contains("Returned 21 Locations to Colm.", details);
        Assert.Contains("21 Locations were returned on", details);
        Assert.Contains("Effective owner: Colm (via Wicklow)", Text(await browser.GetStringAsync(
            $"/manager/territories/location/{area.Rathdrum[2]}/coverage")));
        Assert.Contains("Effective owner: Brian (assigned directly)", Text(await browser.GetStringAsync(
            $"/manager/territories/location/{area.Rathdrum[0]}/coverage")));

        // The same form again, from another tab.
        using HttpResponseMessage late = await PostKeysAsync(browser, address, form, ticked);
        string after = await ReadTextAsync(late);
        Assert.Contains("Nothing was returned, because 21 Locations that were ticked changed in the meantime.", after);
        Assert.Contains("already with Colm (via Wicklow)", after);
    }

    [Fact]
    public async Task Should_KeepTheTicksAndChangeNothing_When_TheReversalCannotBeSaved()
    {
        Area area = await AddAreaAsync(inRathdrum: 3, inArklow: 0);
        StaffSite.Account colm = AddRep("Colm");
        StaffSite.Account aoife = AddRep("Aoife");
        StaffSite.Account brian = AddRep("Brian");
        await AssignAsync(new PlaceKey(CoverageLevel.County, area.WicklowId), colm);
        int batch = await ReassignAsync(colm, aoife, area.Rathdrum);
        using HttpClient browser = Manager();
        string address = $"{ListPage}/{batch}/reverse";
        string form = await browser.GetStringAsync(address);
        string[] keys = TickedKeys(form);

        using HttpResponseMessage none = await PostKeysAsync(browser, address, form, []);
        string empty = await none.Content.ReadAsStringAsync();
        Assert.Contains("Tick at least one Location.", Text(empty));
        AssertInvalid("Keys", empty);
        Assert.Empty(TickedKeys(empty));

        await AssignAsync(new PlaceKey(CoverageLevel.Location, area.Rathdrum[0]), brian);
        using HttpResponseMessage changed = await PostKeysAsync(browser, address, form, keys[..2]);
        string html = await changed.Content.ReadAsStringAsync();
        Assert.Contains("because 1 Location that was ticked changed in the meantime.", Text(html));
        Assert.Equal(keys[1..2], TickedKeys(html));

        // Nobody can be given locations once they stop being a rep.
        colm.Roles = [];
        string left = Text(await browser.GetStringAsync(address));
        Assert.Contains("There is nothing to return.", left);
        Assert.Contains("would go to Colm (via Wicklow), who is no longer a rep. Assign it to someone else", left);
        Assert.False(await site.WithDbAsync(db => db.BatchReversals.AnyAsync(r => r.BatchId == batch)));
    }

    [Fact]
    public async Task Should_AskAboutOpenVisitsFirst_When_ABatchIsReversed()
    {
        Area area = await AddAreaAsync(inRathdrum: 4, inArklow: 0);
        StaffSite.Account colm = AddRep("Colm");
        StaffSite.Account aoife = AddRep("Aoife");
        await AssignAsync(new PlaceKey(CoverageLevel.County, area.WicklowId), colm);
        int batch = await ReassignAsync(colm, aoife, area.Rathdrum);
        int first = area.Rathdrum[0], second = area.Rathdrum[1], third = area.Rathdrum[2];
        await AddVisitsAsync([first, second, third]);
        using HttpClient browser = Manager(), colms = site.Browser(colm), aoifes = site.Browser(aoife);
        string address = $"{ListPage}/{batch}/reverse";
        string form = await browser.GetStringAsync(address);
        string[] keys = TickedKeys(form);

        // Nothing is returned before the answer.
        using HttpResponseMessage asked = await PostKeysAsync(browser, address, form, [KeyOf(first), KeyOf(second)]);
        string question = await asked.Content.ReadAsStringAsync();
        Assert.Contains("Return 2 Locations?", Text(question));
        Assert.Contains("What happens to 2 open visits?", Text(question));
        Assert.Contains("Move all to Colm", Text(question));
        Assert.Contains("Leave all with Aoife", Text(question));
        Assert.False(await IsReversedAsync());
        await AssertStatusAsync(
            HttpStatusCode.BadRequest, PostAsync(browser, address, question, [.. Hidden(question), ("Visits", "Lose")]));

        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, address, question, [.. Hidden(question), ("Visits", "Choose"), ("LeaveVisitsAt", $"{first}")]));
        Assert.Contains("This Location is Colm's now.", Text(await aoifes.GetStringAsync("/rep/home")));
        Assert.Contains("· Aoife finishes this visit", Text(await colms.GetStringAsync($"/rep/locations/{first}")));
        Assert.Contains("· Inherited from Aoife", Text(await colms.GetStringAsync($"/rep/locations/{second}")));

        // Someone who stops being a rep before the answer can't keep a visit.
        using HttpResponseMessage askedAgain = await PostKeysAsync(browser, address, form, [KeyOf(third)]);
        question = await askedAgain.Content.ReadAsStringAsync();
        aoife.Roles = [];
        using HttpResponseMessage refused =
            await PostAsync(browser, address, question, [.. Hidden(question), ("Visits", "Leave")]);
        string again = await refused.Content.ReadAsStringAsync();
        Assert.Contains("because visits can't stay with someone who is no longer a rep.", Text(again));
        Assert.Equal([KeyOf(third)], TickedKeys(again));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostKeysAsync(browser, address, again, TickedKeys(again)));

        // There is nothing to ask at a Location without an open visit.
        await AssertStatusAsync(
            HttpStatusCode.Redirect, PostKeysAsync(browser, address, form, [KeyOf(area.Rathdrum[3])]));
        Assert.Equal([first], await site.WithDbAsync(db =>
            db.VisitDues.Where(due => due.LeftWithId == aoife.Subject).Select(due => due.LocationId).ToArrayAsync()));

        string KeyOf(int location) => keys.Single(key => key.StartsWith($"{location}-", StringComparison.Ordinal));
        Task<bool> IsReversedAsync() => site.WithDbAsync(db => db.BatchReversals.AnyAsync(r => r.BatchId == batch));
    }

    private HttpClient Manager() => site.Browser(site.CreateAccount(["Sales Manager"]));

    private StaffSite.Account AddRep(string name)
    {
        StaffSite.Account rep = site.CreateAccount(["Field Salesperson"]);
        rep.Name = name;
        return rep;
    }

    private static string Address(StaffSite.Account from) => $"{Page}?fromRepId={from.Subject}";

    private static string Text(string html) => VisibleText(html, decode: true);

    private static async Task<string> ReadTextAsync(HttpResponseMessage response) =>
        Text(await response.Content.ReadAsStringAsync());

    private static int[] Ticked(string html) =>
    [
        .. LocationBox().Matches(html).Where(box => box.Groups[2].Success).Select(box => int.Parse(box.Groups[1].Value))
    ];

    private static string[] TickedKeys(string html) =>
        [.. KeyBox().Matches(html).Where(box => box.Groups[2].Success).Select(box => box.Groups[1].Value)];

    private static Task<HttpResponseMessage> PostKeysAsync(
        HttpClient browser, string address, string html, string[] keys) =>
        PostAsync(browser, address, html, [.. keys.Select(key => ("Keys", key))]);

    private async Task<int> ReassignAsync(StaffSite.Account from, StaffSite.Account to, int[] locations)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<BatchStore>().ReassignAsync(
            "Paternity cover", from.Subject, new StaffMember(to.Subject, to.Name!, to.Email), locations, "manager"))!.Value;
    }

    private static Task<string> PreviewAsync(
        HttpClient browser,
        string html,
        StaffSite.Account from,
        StaffSite.Account to,
        Area area,
        string name,
        int[] locations) =>
        PostPageAsync(browser, $"{Page}?handler=Preview", html,
        [
            ("FromRepId", from.Subject), ("Area", $"Town-{area.RathdrumId}"), ("ToRepId", to.Subject), ("BatchName", name),
            .. locations.Select(id => ("LocationIds", $"{id}"))
        ]);

    /// <summary>Adds an open visit at each location, planned for tomorrow.</summary>
    /// <returns>Today in Ireland.</returns>
    private async Task<DateOnly> AddVisitsAsync(int[] locations)
    {
        DateOnly today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(
            DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Dublin")).DateTime);
        await site.WithDbAsync(async db =>
        {
            db.VisitDues.AddRange(locations.Select(id => new VisitDue
            {
                LocationId = id, StartsOn = today.AddDays(-5), EndsOn = today.AddDays(20), State = VisitDueState.Open,
                ScheduledOn = today.AddDays(1)
            }));
            return await db.SaveChangesAsync();
        });
        return today;
    }

    private async Task AssignAsync(PlaceKey place, StaffSite.Account rep)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        CoverageStore store = scope.ServiceProvider.GetRequiredService<CoverageStore>();
        await store.AssignFromPreviewAsync(place, new StaffMember(rep.Subject, rep.Name!, rep.Email));
    }

    private Task<Area> AddAreaAsync(int inRathdrum, int inArklow) => site.WithDbAsync(async db =>
    {
        var geography = new GeographyStore(db);
        var customers = new CustomerStore(db);
        string unique = Guid.NewGuid().ToString("N");
        int region = (await geography.AddAsync($"Leinster {unique}", null, null)).Place!.Id;
        int wicklow = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int rathdrum = (await geography.AddAsync("Rathdrum", region, wicklow)).Place!.Id;
        int arklow = (await geography.AddAsync("Arklow", region, wicklow)).Place!.Id;
        int customer = (await customers.AddAsync($"Murphy {unique}"))!.Id;
        return new Area(
            wicklow, rathdrum, arklow, await AddShopsAsync(rathdrum, inRathdrum), await AddShopsAsync(arklow, inArklow));

        async Task<int[]> AddShopsAsync(int town, int count)
        {
            var ids = new int[count];
            for (int i = 0; i < count; i++)
                ids[i] = (await customers.AddLocationAsync(customer, $"Shop {i:D2}", town)).Location!.Id;
            return ids;
        }
    });
}
