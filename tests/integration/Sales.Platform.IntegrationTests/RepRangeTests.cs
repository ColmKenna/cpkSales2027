extern alias Tablet;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Tablet::Sales.Tablet.Core.Day;
using Tablet::Sales.Tablet.Core.Orders;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

/// <summary>Follows the Ranges that a manager gives a rep to everywhere that the rep finds products.</summary>
public sealed class RepRangeTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Assigned = "/api/v1/staff/manager/assigned-ranges";
    private const string Page = "/manager/rep-ranges";
    private const string Label = "<span>Outside your ranges</span>";
    private const string Hint = "These are the products in your Ranges and those in no Range.";

    [Fact]
    public async Task Should_OpenThePadWithTheRepsRangesAndLabelTheRest_When_AManagerTicksThem()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        rep.Name = "Colm Walsh";
        string word = $"0{Guid.NewGuid():N}";
        Guid[] products = await site.AddProductsAsync($"{word} own", $"{word} other", $"{word} loose");
        int summer = await AddRangeAsync($"{word} summer", products[0]);
        int winter = await AddRangeAsync($"{word} winter", products[1]);
        using HttpClient manager = Manager();
        using HttpClient browser = site.Browser(rep);
        string details = $"{Page}/{rep.Subject}";
        string pad = $"/rep/locations/{location}/orders";

        // Nothing is outside for a rep without Ranges.
        Assert.Contains($@"href=""{Page}""", await manager.GetStringAsync("/manager/visits"));
        string list = await ReadAsync(manager, Page);
        Assert.Contains($@"<a href=""{details}"">Colm Walsh</a>", list);
        Assert.Contains("Every Range", list);
        AssertLists(await ReadAsync(browser, pad), products, [true, true, true]);
        Assert.DoesNotContain(Hint, await ReadAsync(browser, pad));

        using HttpResponseMessage saved = await PostAsync(
            manager, details, await manager.GetStringAsync(details), ("RangeIds", $"{summer}"));
        Assert.Equal(details, saved.Headers.Location!.OriginalString);
        Assert.Contains($"Saved. The Order Pad for Colm Walsh now opens with {word} summer.", await ReadAsync(manager, details));
        Assert.Contains($"{word} summer", await ReadAsync(manager, Page));

        string opened = await ReadAsync(browser, pad);
        AssertLists(opened, products, [true, false, true]);
        Assert.Contains(Hint, opened);
        Assert.DoesNotContain(Label, opened);
        Assert.Matches(
            $"(?s)<optgroup label=\"Your Ranges\">.*{word} summer.*<optgroup label=\"Outside your ranges\">.*{word} winter", opened);

        // A search and a chosen Range reach everything, and only the other product has the label.
        string found = await ReadAsync(browser, $"{pad}?search={word}");
        AssertLists(found, products, [true, true, true]);
        Assert.Single(found.Split(Label).Skip(1));
        Assert.DoesNotContain(Hint, found);
        string winterOnly = await ReadAsync(browser, $"{pad}?rangeId={winter}");
        AssertLists(winterOnly, products, [false, true, false]);
        Assert.Contains(Label, winterOnly);

        // It is only a label: the product can be ordered.
        string popover = await ReadAsync(browser, $"{pad}?search={word}&productId={products[1]}");
        using HttpResponseMessage added = await PostAsync(
            browser, $"{pad}?handler=Set&search={word}&productId={products[1]}", popover,
            ("SubmissionId", Guid.NewGuid().ToString()), ("OrderQuantity", "6"), ("OrderUnit", "Each"),
            ("SeenPrice", "1"), ("WasPending", "false"));
        Assert.Contains("On order (6)", await ReadAsync(browser, added.Headers.Location!.OriginalString));

        RepSnapshot day = await site.DownloadAsync(rep);
        Assert.Equal(
            [products[1]], day.SearchProducts(word, null).Where(product => product.IsOutsideRanges).Select(p => p.Id));
        Assert.Equal([products[1]], new ProductFilter(word, RangeId: winter).Find(day).Select(product => product.Id));

        // Ticking none gives the rep every Range again.
        using HttpResponseMessage cleared = await PostAsync(
            manager, details, await manager.GetStringAsync(details), ("Replaces", $"{summer}"));
        Assert.Equal(HttpStatusCode.Redirect, cleared.StatusCode);
        Assert.Contains("Saved. Colm Walsh has every Range now.", await ReadAsync(manager, details));
        AssertLists(await ReadAsync(browser, pad), products, [true, true, true]);
    }

    [Fact]
    public async Task Should_KeepOutsideProductsCountable_When_ARepRecordsACall()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        string word = $"0{Guid.NewGuid():N}";
        Guid[] products = await site.AddProductsAsync($"{word} own", $"{word} other");
        int own = await AddRangeAsync($"{word} summer", products[0]);
        await AddRangeAsync($"{word} winter", products[1]);
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.Manager]));
        await AssertStatusAsync(HttpStatusCode.OK, SetAsync(api, rep.Subject, [own], []));
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{location}/calls/new";

        string found = await PostPageAsync(browser, $"{page}?handler=Search", await ReadAsync(browser, page),
            ("SubmissionId", Guid.NewGuid().ToString()), ("Channel", "InPerson"), ("ProductSearch", word));
        Assert.Contains($"Add count: {word} other", found);
        Assert.Single(found.Split(Label).Skip(1));

        using HttpClient repApi = site.Api(rep);
        await AssertStatusAsync(HttpStatusCode.OK, repApi.PostAsJsonAsync(
            $"/api/v1/staff/rep/locations/{location}/calls",
            new
            {
                submissionId = Guid.NewGuid(),
                channel = "InPerson",
                stock = new[] { new { productId = products[1], count = 2, isLow = false, unit = "Each" } }
            }));

        // The next Stock Check suggests it, with the label.
        string next = await ReadAsync(browser, $"{page}?channel=InPerson");
        Assert.Contains($"{word} other", next);
        Assert.Contains(Label, next);
    }

    [Fact]
    public async Task Should_SaveNothing_When_TheRangesChangedWhileThePageWasOpen()
    {
        (StaffSite.Account rep, _) = await site.AddRepAsync();
        rep.Name = "Aoife Byrne";
        string word = $"{Guid.NewGuid():N}";
        int core = await AddRangeAsync($"{word} core");
        int summer = await AddRangeAsync($"{word} summer");
        using HttpClient manager = Manager();
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.Manager]));
        string details = $"{Page}/{rep.Subject}";
        string stale = await manager.GetStringAsync(details);
        await AssertStatusAsync(HttpStatusCode.OK, SetAsync(api, rep.Subject, [core], []));

        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(manager, details, stale, ("RangeIds", $"{summer}")));
        string refused = await ReadAsync(manager, details);
        Assert.Contains("so nothing was saved", refused);
        Assert.Matches($@"value=""{core}"" checked=""checked""", refused);
        Assert.DoesNotMatch($@"value=""{summer}"" checked", refused);

        // An archived Range can't be added, but one that the rep has stays and says that it doesn't count.
        await ArchiveAsync(summer);
        await AssertStatusAsync(HttpStatusCode.Conflict, SetAsync(api, rep.Subject, [core, summer], [core]));
        await ArchiveAsync(core);
        string archived = await ReadAsync(manager, details);
        Assert.Contains($"{word} core (archived)", archived);
        Assert.DoesNotContain($"{word} summer", archived);
        Assert.Contains("so Aoife Byrne has every active Range for now", archived);
    }

    [Theory]
    [InlineData(StaffRoles.Rep)]
    [InlineData(StaffRoles.HeadOffice)]
    [InlineData("SysAdmin")]
    public async Task Should_ReturnAndSaveNothing_When_CallerIsNotAManager(string role)
    {
        (StaffSite.Account rep, _) = await site.AddRepAsync();
        int range = await AddRangeAsync($"{Guid.NewGuid():N}");
        StaffSite.Account user = site.CreateAccount([role]);
        using HttpClient browser = site.Browser(user);
        using HttpClient api = site.Api(user);

        await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(Page));
        await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync($"{Page}/{rep.Subject}"));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(Assigned));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync($"{Assigned}/{rep.Subject}"));
        await AssertStatusAsync(HttpStatusCode.Forbidden, SetAsync(api, rep.Subject, [range], []));
        Assert.Equal(0, await site.RunInScopeAsync(services => services.GetRequiredService<OrderingDbContext>()
            .AssignedRanges.CountAsync(assigned => assigned.RepId == rep.Subject)));
    }

    [Fact]
    public async Task Should_RefuseUnknownRepsAndIncompleteRequests_When_CallingTheApiDirectly()
    {
        (StaffSite.Account rep, _) = await site.AddRepAsync();
        StaffSite.Account manager = site.CreateAccount([StaffRoles.Manager]);
        using HttpClient api = site.Api(manager);

        // A manager is staff, but not a rep.
        await AssertStatusAsync(HttpStatusCode.NotFound, api.GetAsync($"{Assigned}/{manager.Subject}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, SetAsync(api, manager.Subject, [], []));
        await AssertStatusAsync(HttpStatusCode.Conflict, SetAsync(api, rep.Subject, [999999], []));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            api.PutAsJsonAsync($"{Assigned}/{rep.Subject}", new { rangeIds = new[] { 1 } }));
    }

    private static void AssertLists(string pad, Guid[] products, bool[] listed) => Assert.Equal(
        listed, products.Select(product => pad.Contains($"id=\"product-{product}\"", StringComparison.Ordinal)));

    private HttpClient Manager() => site.Browser(site.CreateAccount([StaffRoles.Manager]));

    private static Task<HttpResponseMessage> SetAsync(HttpClient api, string repId, int[] rangeIds, int[] replaces) =>
        api.PutAsJsonAsync($"{Assigned}/{repId}", new { rangeIds, replaces });

    private Task<int> AddRangeAsync(string name, params Guid[] products) => site.RunInScopeAsync(async services =>
        (await services.GetRequiredService<ProductRangeStore>().CreateAsync(name, products.ToHashSet())).Range!.Id);

    private Task<int> ArchiveAsync(int range) => site.RunInScopeAsync(services =>
        services.GetRequiredService<OrderingDbContext>().ProductRanges.Where(r => r.Id == range)
            .ExecuteUpdateAsync(r => r.SetProperty(row => row.IsArchived, true)));
}
