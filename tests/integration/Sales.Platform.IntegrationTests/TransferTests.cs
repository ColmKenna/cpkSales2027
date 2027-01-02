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

public sealed partial class TransferTests(StaffSite site) : IClassFixture<StaffSite>
{
    [GeneratedRegex(@"href=""([^""]+)"">Transfer from Colm to Aoife</a>")]
    private static partial Regex TransferLinkPattern();

    private const string Transfers = "/api/v1/staff/manager/territories/transfers";
    private const string Page = "/manager/territories/transfer";

    private sealed record Area(int RegionId, int WicklowId, int KildareId, int RathdrumId, int ArklowId);

    [Fact]
    public async Task Should_ExpandCountiesAndMoveTheRegionWithTheLast_When_TransferringAreas()
    {
        Area area = await AddAreaAsync();
        StaffSite.Account colm = AddRep("Colm");
        StaffSite.Account aoife = AddRep("Aoife");
        await AssignAsync(new PlaceKey(CoverageLevel.Region, area.RegionId), colm);
        using HttpClient browser = Manager();
        Assert.Contains($@"href=""{Page}""", await browser.GetStringAsync("/manager/territories"));

        string form = await browser.GetStringAsync(Address(colm, aoife));
        Assert.Contains("County Wicklow 3 Locations", Text(form));
        Assert.Contains("Town Rathdrum 2 Locations", Text(form));
        Assert.DoesNotContain("Transfer to Aoife?", form);

        // Only a Town: its County stays with Colm.
        string town = await PreviewAsync(browser, form, colm, aoife, $"Town-{area.RathdrumId}");
        Assert.Contains("2 Locations move from Colm to Aoife", Text(town));
        Assert.Contains("Colm keeps 2 Locations", Text(town));
        string saved = await ConfirmAsync(browser, town);
        Assert.Contains("Transferred 2 Locations to Aoife.", Text(saved));
        Assert.Contains("Rathdrum: held by Aoife", Text(saved));

        string counties = await PreviewAsync(
            browser, saved, colm, aoife, $"County-{area.WicklowId}", $"County-{area.KildareId}");
        Assert.Contains("goes too, because Colm has no other County in it", Text(counties));
        string emptied = await ConfirmAsync(browser, counties);
        Assert.Contains("Colm holds no areas.", Text(emptied));
        Assert.Contains("Aoife (assigned directly)", Text(await browser.GetStringAsync(
            $"/manager/territories?regionId={area.RegionId}")));
    }

    [Fact]
    public async Task Should_OfferATransfer_When_AssigningAnAreaThatSomeoneElseHolds()
    {
        Area area = await AddAreaAsync();
        StaffSite.Account colm = AddRep("Colm");
        StaffSite.Account aoife = AddRep("Aoife");
        await AssignAsync(new PlaceKey(CoverageLevel.County, area.WicklowId), colm);
        using HttpClient browser = Manager();

        string held = await browser.GetStringAsync($"/manager/territories/county/{area.WicklowId}?repId={aoife.Subject}");
        Assert.Contains("Colm already holds Wicklow.", Text(held));
        string link = WebUtility.HtmlDecode(TransferLinkPattern().Match(held).Groups[1].Value);
        string preview = await browser.GetStringAsync(link);
        Assert.Contains("3 Locations move from Colm to Aoife", Text(preview));

        // Colm's County inside the Region would stay with him, so the way to get it is offered as well.
        string region = await browser.GetStringAsync($"/manager/territories/region/{area.RegionId}?repId={aoife.Subject}");
        Assert.Contains("3 Locations stay with Colm", Text(region));
        Assert.Contains("Transfer from Colm to Aoife</a>", region);

        // There is nothing to take from oneself or from nobody.
        Assert.DoesNotContain("Transfer from", await browser.GetStringAsync(
            $"/manager/territories/county/{area.WicklowId}?repId={colm.Subject}"));
        Assert.DoesNotContain("Transfer from", await browser.GetStringAsync(
            $"/manager/territories/county/{area.KildareId}?repId={aoife.Subject}"));
    }

    [Fact]
    public async Task Should_TransferNothingAndShowTheNewImpact_When_LocationsChangedAfterThePreview()
    {
        Area area = await AddAreaAsync();
        StaffSite.Account colm = AddRep("Colm");
        StaffSite.Account aoife = AddRep("Aoife");
        await AssignAsync(new PlaceKey(CoverageLevel.County, area.WicklowId), colm);
        using HttpClient browser = Manager();
        string preview = await browser.GetStringAsync($"{Address(colm, aoife)}&places=County-{area.WicklowId}");
        await AddLocationAsync(area.RathdrumId);

        using HttpResponseMessage refused = await PostAsync(browser, Page, preview, Hidden(preview));
        string html = await refused.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains("so nothing was transferred", html);
        Assert.Contains("4 Locations move from Colm to Aoife", Text(html));
        Assert.Contains("Transferred 4 Locations", await ConfirmAsync(browser, html));

        // The same form again, from another tab.
        using HttpResponseMessage late = await PostAsync(browser, Page, html, Hidden(html));
        Assert.Contains("so nothing was transferred", await late.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Should_AskAgain_When_TheChoiceCannotBeUsed()
    {
        Area area = await AddAreaAsync();
        StaffSite.Account colm = AddRep("Colm");
        StaffSite.Account aoife = AddRep("Aoife");
        await AssignAsync(new PlaceKey(CoverageLevel.County, area.WicklowId), colm);
        using HttpClient browser = Manager();
        string preview = await browser.GetStringAsync($"{Address(colm, aoife)}&places=County-{area.WicklowId}");

        string noneTicked = await PreviewAsync(browser, preview, colm, aoife);
        Assert.Contains("Tick at least one area.", noneTicked);
        AssertInvalid("Places", noneTicked);
        Assert.Contains("Choose two different reps.", await browser.GetStringAsync(Address(colm, colm)));
        Assert.Contains("no longer holds everything", await browser.GetStringAsync(
            $"{Address(colm, aoife)}&places=County-{area.KildareId}"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, browser.GetAsync($"{Address(colm, aoife)}&places=Planet-1"));

        aoife.Roles = [];
        using HttpResponseMessage refused = await PostAsync(browser, Page, preview, Hidden(preview));
        Assert.Contains("This person is no longer a rep.", await refused.Content.ReadAsStringAsync());

        // Colm's areas can still be transferred after he leaves.
        colm.Roles = [];
        StaffSite.Account brian = AddRep("Brian");
        string left = await browser.GetStringAsync($"{Address(colm, brian)}&places=County-{area.WicklowId}");
        Assert.Contains("Transferred 3 Locations to Brian.", await ConfirmAsync(browser, left));
    }

    [Fact]
    public async Task Should_MoveOrLeaveEachOpenVisit_When_AreasChangeRep()
    {
        const string finish = "Handover — finish visit";
        Area area = await AddAreaAsync();
        StaffSite.Account colm = AddRep("Colm");
        StaffSite.Account aoife = AddRep("Aoife");
        StaffSite.Account brian = AddRep("Brian");
        await AssignAsync(new PlaceKey(CoverageLevel.County, area.WicklowId), colm);
        int[] shops = await AddVisitsAsync(area.RathdrumId);
        using HttpClient browser = Manager(), colms = site.Browser(colm), aoifes = site.Browser(aoife);

        // Transferring: one visit stays.
        string preview = await browser.GetStringAsync($"{Address(colm, aoife)}&places=Town-{area.RathdrumId}");
        Assert.Contains("What happens to 2 open visits?", Text(preview));
        Assert.Contains("Shop, Rathdrum, Wicklow (Murphy", Text(preview));
        await AssertStatusAsync(
            HttpStatusCode.BadRequest, PostAsync(browser, Page, preview, [.. Hidden(preview), ("Visits", "Lose")]));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, Page, preview, [.. Hidden(preview), ("Visits", "Choose"), ("LeaveVisitsAt", $"{shops[0]}")]));
        string home = Text(await colms.GetStringAsync("/rep/home"));
        Assert.Contains(finish, home);
        Assert.Contains("This Location is Aoife's now.", home);
        Assert.Contains("· Inherited from Colm", Text(await aoifes.GetStringAsync($"/rep/locations/{shops[1]}")));
        await AssertStatusAsync(HttpStatusCode.OK, colms.GetAsync($"/rep/locations/{shops[0]}/calls/new"));

        // Assigning: both stay with who has them now, so Colm finishes his and Aoife hers.
        string assign = $"/manager/territories/town/{area.RathdrumId}";
        string impact = await browser.GetStringAsync($"{assign}?repId={brian.Subject}");
        Assert.Contains("What happens to 2 open visits?", Text(impact));
        Assert.Contains("Colm makes it", Text(impact));
        await AssertStatusAsync(
            HttpStatusCode.Redirect, PostAsync(browser, assign, impact, [.. Hidden(impact), ("Visits", "Leave")]));
        Assert.Equal(
            [colm.Subject, aoife.Subject],
            await site.WithDbAsync(db => db.VisitDues.Where(due => shops.Contains(due.LocationId))
                .OrderBy(due => due.LocationId).Select(due => due.LeftWithId).ToArrayAsync()));

        // Someone who is not a rep any more can't finish anything, and nobody is asked where nothing is open.
        impact = await browser.GetStringAsync($"{assign}?repId={aoife.Subject}");
        string county = await browser.GetStringAsync($"{Address(colm, aoife)}&places=County-{area.WicklowId}");
        Assert.DoesNotContain("What happens to", county);
        await AddVisitsAsync(area.ArklowId);
        county = await browser.GetStringAsync($"{Address(colm, aoife)}&places=County-{area.WicklowId}");
        Assert.Contains("What happens to 1 open visit?", Text(county));
        (brian.Roles, colm.Roles) = ([], []);
        string refused = await PostPageAsync(browser, assign, impact, [.. Hidden(impact), ("Visits", "Leave")]);
        Assert.Contains("Nothing was assigned, because Brian is no longer a rep.", Text(refused));
        Assert.Contains("2 open visits go to Aoife, because Brian is no longer a rep.", Text(refused));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, assign, refused, Hidden(refused)));
        refused = await PostPageAsync(browser, Page, county, [.. Hidden(county), ("Visits", "Leave")]);
        Assert.Contains("Nothing was transferred, because Colm is no longer a rep.", Text(refused));
        Assert.Contains("Transferred 1 Location to Aoife.", Text(await ConfirmAsync(browser, refused)));
        Assert.False(await site.WithDbAsync(db => db.VisitDues.AnyAsync(due =>
            due.LeftWithId != null && shops.Contains(due.LocationId))));
    }

    [Fact]
    public async Task Should_RefuseTheCaller_When_TheyAreNotAManagerOrSendAnUnusableRequest()
    {
        Area area = await AddAreaAsync();
        StaffSite.Account colm = AddRep("Colm");
        StaffSite.Account aoife = AddRep("Aoife");
        await AssignAsync(new PlaceKey(CoverageLevel.County, area.WicklowId), colm);
        object[] places = [new { level = "County", id = area.WicklowId }];
        var valid = new
        {
            fromRepId = colm.Subject,
            toRepId = aoife.Subject,
            places,
            agreed = new { locations = 3, regionIds = Array.Empty<int>() }
        };
        foreach (string role in new[] { "Field Salesperson", "Head Office User", "SysAdmin" })
        {
            StaffSite.Account caller = site.CreateAccount([role]);
            using HttpClient other = site.Api(caller);
            using HttpClient browser = site.Browser(caller);
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.PostAsJsonAsync($"{Transfers}/preview", valid));
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.PostAsJsonAsync(Transfers, valid));
            await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(Page));
        }

        using HttpClient api = site.Api(site.CreateAccount(["Sales Manager"]));
        foreach (object unusable in new object[]
        {
            valid with { toRepId = colm.Subject },
            valid with { toRepId = "nobody" },
            valid with { places = [] },
            valid with { places = [new { level = 7, id = 1 }] },
            new { valid.fromRepId, valid.toRepId, valid.places }
        })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(Transfers, unusable));

        await AssertStatusAsync(
            HttpStatusCode.Conflict, api.PostAsJsonAsync(Transfers, valid with { fromRepId = "nobody" }));
        Assert.Equal(1, await site.WithDbAsync(db => db.TerritoryAssignments.CountAsync(a =>
            a.CountyId == area.WicklowId)));
    }

    private HttpClient Manager() => site.Browser(site.CreateAccount(["Sales Manager"]));

    private StaffSite.Account AddRep(string name)
    {
        StaffSite.Account rep = site.CreateAccount(["Field Salesperson"]);
        rep.Name = name;
        return rep;
    }

    private static string Address(StaffSite.Account from, StaffSite.Account to) =>
        $"{Page}?fromRepId={from.Subject}&toRepId={to.Subject}";

    private static string Text(string html) => VisibleText(html, decode: true);

    private static Task<string> PreviewAsync(
        HttpClient browser, string html, StaffSite.Account from, StaffSite.Account to, params string[] places) =>
        PostPageAsync(browser, $"{Page}?handler=Preview", html,
        [
            ("FromRepId", from.Subject), ("ToRepId", to.Subject), .. places.Select(place => ("Places", place))
        ]);

    private static async Task<string> ConfirmAsync(HttpClient browser, string html)
    {
        using HttpResponseMessage confirmed = await PostAsync(browser, Page, html, Hidden(html));
        Assert.Equal(HttpStatusCode.Redirect, confirmed.StatusCode);
        return await browser.GetStringAsync(confirmed.Headers.Location);
    }

    private async Task AssignAsync(PlaceKey place, StaffSite.Account rep)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        CoverageStore store = scope.ServiceProvider.GetRequiredService<CoverageStore>();
        await store.AssignFromPreviewAsync(place, new StaffMember(rep.Subject, rep.Name!, rep.Email));
    }

    /// <summary>Gives each location in a town an open visit that is planned for tomorrow, and returns the locations.</summary>
    private Task<int[]> AddVisitsAsync(int townId) => site.WithDbAsync(async db =>
    {
        DateOnly today = new BusinessCalendar(TimeProvider.System).Today;
        int[] locations = await db.Locations.Where(l => l.TownId == townId).OrderBy(l => l.Id).Select(l => l.Id).ToArrayAsync();
        db.VisitDues.AddRange(locations.Select(id => new VisitDue
        {
            LocationId = id, StartsOn = today.AddDays(-5), EndsOn = today.AddDays(20), State = VisitDueState.Open,
            ScheduledOn = today.AddDays(1)
        }));
        await db.SaveChangesAsync();
        return locations;
    });

    private Task<bool> AddLocationAsync(int townId) => site.WithDbAsync(async db =>
    {
        var customers = new CustomerStore(db);
        int customer = (await customers.AddAsync($"Murphy {Guid.NewGuid():N}"))!.Id;
        await customers.AddLocationAsync(customer, "Shop", townId);
        return true;
    });

    /// <summary>Wicklow has Rathdrum with 2 locations and Arklow with 1. Kildare has Naas with 1.</summary>
    private async Task<Area> AddAreaAsync()
    {
        (Area area, int naas) = await site.WithDbAsync(async db =>
        {
            var geography = new GeographyStore(db);
            int region = (await geography.AddAsync($"Leinster {Guid.NewGuid():N}", null, null)).Place!.Id;
            int wicklow = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
            int kildare = (await geography.AddAsync("Kildare", region, null)).Place!.Id;
            int rathdrum = (await geography.AddAsync("Rathdrum", region, wicklow)).Place!.Id;
            int arklow = (await geography.AddAsync("Arklow", region, wicklow)).Place!.Id;
            return (
                new Area(region, wicklow, kildare, rathdrum, arklow),
                (await geography.AddAsync("Naas", region, kildare)).Place!.Id);
        });
        foreach (int town in new[] { area.RathdrumId, area.RathdrumId, area.ArklowId, naas })
            await AddLocationAsync(town);
        return area;
    }
}
