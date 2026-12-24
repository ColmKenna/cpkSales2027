using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Features.Catalog;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class RestrictionGroupTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Groups = "/api/v1/staff/head-office/restriction-groups";
    private const string Page = "/head-office/restriction-groups";

    [Fact]
    public async Task Should_OfferDeleteOnlyForTheUnusedGroup_When_OneIsUsed()
    {
        RestrictionGroupSummary used = await AddGroupAsync(productCount: 14);
        RestrictionGroupSummary unused = await AddGroupAsync();
        using HttpClient browser = HeadOffice();
        Assert.Contains($@"href=""{Page}""", await browser.GetStringAsync("/head-office/worklist"));

        string html = await ReadAsync(browser, Page);

        Assert.Contains($"{used.Name} · Used by 14 products", html);
        Assert.Contains($"{unused.Name} · Not used", html);
        Assert.Equal("Archive", ActionFor(html, used));
        Assert.Equal("Delete", ActionFor(html, unused));
    }

    [Fact]
    public async Task Should_DeleteOnlyAfterTheAnswer_When_TheGroupIsUnused()
    {
        RestrictionGroupSummary group = await AddGroupAsync();
        using HttpClient browser = HeadOffice();

        string question = await browser.GetStringAsync($"{Page}?confirmId={group.Id}");
        Assert.Contains($"Delete {group.Name}?", question);
        Assert.NotNull(await FindGroupAsync(group.Id));
        using HttpResponseMessage deleted = await PostGroupAsync(browser, question, "Delete", group);

        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
        Assert.Equal(Page, deleted.Headers.Location!.OriginalString);
        Assert.Contains($"Deleted {group.Name}.", await ReadAsync(browser, Page));
        Assert.Null(await FindGroupAsync(group.Id));
    }

    [Fact]
    public async Task Should_WarnAboutPermissionsThenArchiveAndRestore_When_TheGroupIsUsed()
    {
        RestrictionGroupSummary group = await AddGroupAsync(productCount: 1);
        using HttpClient browser = HeadOffice();

        string question = await browser.GetStringAsync($"{Page}?confirmId={group.Id}");
        string text = Regex.Replace(WebUtility.HtmlDecode(question), @"\s+", " ");
        Assert.Contains($"Archive {group.Name}?", text);
        Assert.Contains("Used by 1 product.", text);
        Assert.Contains("Reps' permissions for this group are kept but become inactive, so its products are hidden from every rep.", text);
        Assert.Contains("They stay inactive if you un-archive the group later, until a manager grants them again.", text);
        Assert.False((await FindGroupAsync(group.Id))!.IsArchived);

        using HttpResponseMessage archived = await PostGroupAsync(browser, question, "Archive", group);
        Assert.Equal(Page, archived.Headers.Location!.OriginalString);
        string html = await ReadAsync(browser, Page);
        Assert.Contains($"Archived {group.Name}.", html);
        Assert.True((await FindGroupAsync(group.Id))!.IsArchived);

        using HttpResponseMessage restored = await PostGroupAsync(browser, html, "Unarchive", group);
        Assert.Equal(HttpStatusCode.Redirect, restored.StatusCode);
        Assert.Contains($"{group.Name} is active again.", await ReadAsync(browser, Page));
        Assert.False((await FindGroupAsync(group.Id))!.IsArchived);
    }

    [Fact]
    public async Task Should_KeepTheGroupAndExplain_When_AProductJoinedAfterTheQuestion()
    {
        RestrictionGroupSummary group = await AddGroupAsync();
        using HttpClient browser = HeadOffice();
        string question = await browser.GetStringAsync($"{Page}?confirmId={group.Id}");
        await AddProductAsync(group.Id);

        using HttpResponseMessage refused = await PostGroupAsync(browser, question, "Delete", group);

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains("so it was not deleted", await refused.Content.ReadAsStringAsync());
        Assert.Equal(1, (await FindGroupAsync(group.Id))!.ProductCount);
    }

    [Fact]
    public async Task Should_AddTheGroupAndExplainRefusals_When_FollowingTheForm()
    {
        using HttpClient browser = HeadOffice();
        string html = await browser.GetStringAsync(Page);
        string name = $"Pharmacy {Guid.NewGuid():N}";

        using HttpResponseMessage added = await PostAsync(browser, $"{Page}?handler=Add", html, ("Name", $" {name} "));
        Assert.Contains($"Added {name}.", await ReadAsync(browser, Page));
        using HttpResponseMessage duplicate = await PostAsync(
            browser, $"{Page}?handler=Add", html, ("Name", name.ToUpperInvariant()));
        using HttpResponseMessage blank = await PostAsync(browser, $"{Page}?handler=Add", html, ("Name", " "));

        Assert.Equal(Page, added.Headers.Location!.OriginalString);
        string duplicateHtml = await duplicate.Content.ReadAsStringAsync();
        Assert.Contains("An active or archived group already has this name.", duplicateHtml);
        Assert.Contains($@"value=""{name.ToUpperInvariant()}""", duplicateHtml);
        Assert.Contains("Enter a name.", await blank.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Should_SaveTheChosenGroup_When_FollowingTheProductForm()
    {
        RestrictionGroupSummary group = await AddGroupAsync();
        RestrictionGroupSummary archived = await AddGroupAsync(isArchived: true);
        CatalogItemSummary product = await AddProductAsync();
        using HttpClient browser = HeadOffice();
        string page = $"/head-office/products/{product.Id}";
        string html = await browser.GetStringAsync(page);
        Assert.DoesNotContain(archived.Name, html);

        using HttpResponseMessage saved = await PostChoiceAsync(browser, page, html, $"{group.Id}");
        Assert.Equal(page, saved.Headers.Location!.OriginalString);
        string after = await browser.GetStringAsync(page);
        Assert.Contains("The restriction group is saved.", after);
        Assert.Matches($@"<option (value=""{group.Id}"" selected=""selected""|selected=""selected"" value=""{group.Id}"")>", after);

        using HttpResponseMessage refused = await PostChoiceAsync(browser, page, html, $"{archived.Id}");
        string refusal = await refused.Content.ReadAsStringAsync();
        Assert.Contains("so nothing was saved", refusal);
        Assert.DoesNotContain(">Enter a base price.", refusal);
        await AssertStatusAsync(HttpStatusCode.BadRequest, PostChoiceAsync(browser, page, html, "wrong"));
        Assert.Equal(1, (await FindGroupAsync(group.Id))!.ProductCount);

        using HttpResponseMessage cleared = await PostChoiceAsync(browser, page, html, "");
        Assert.Equal(HttpStatusCode.Redirect, cleared.StatusCode);
        Assert.Equal(0, (await FindGroupAsync(group.Id))!.ProductCount);
    }

    [Theory]
    [InlineData(StaffRoles.Rep)]
    [InlineData(StaffRoles.Manager)]
    [InlineData("SysAdmin")]
    public async Task Should_ReturnAndSaveNothing_When_CallerIsNotHeadOffice(string role)
    {
        RestrictionGroupSummary group = await AddGroupAsync();
        CatalogItemSummary product = await AddProductAsync();
        StaffSite.Account user = site.CreateAccount([role]);
        using HttpClient browser = site.Browser(user);
        using HttpClient api = site.Api(user);

        using HttpResponseMessage page = await browser.GetAsync(Page);
        Assert.Equal(HttpStatusCode.Forbidden, page.StatusCode);
        Assert.DoesNotContain(group.Name, await page.Content.ReadAsStringAsync());
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(Groups));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PostAsJsonAsync(Groups, new { name = "Refused" }));
        await AssertStatusAsync(HttpStatusCode.Forbidden, ArchiveAsync(api, group.Id));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.DeleteAsync($"{Groups}/{group.Id}"));
        await AssertStatusAsync(HttpStatusCode.Forbidden, ChooseAsync(api, product.Id, group.Id));
        Assert.Equal(group, await FindGroupAsync(group.Id));
    }

    [Fact]
    public async Task Should_RefuseInvalidRequests_When_CallingTheApiDirectly()
    {
        RestrictionGroupSummary used = await AddGroupAsync(productCount: 1);
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        string tooLong = new('a', CatalogLimits.MaxRestrictionGroupNameLength + 1);

        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(Groups, new { name = " " }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(Groups, new { name = tooLong }));
        await AssertStatusAsync(HttpStatusCode.Conflict, api.PostAsJsonAsync(Groups, new { name = used.Name }));
        await AssertStatusAsync(HttpStatusCode.Conflict, api.DeleteAsync($"{Groups}/{used.Id}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.DeleteAsync($"{Groups}/999999"));
        await AssertStatusAsync(HttpStatusCode.NotFound, ArchiveAsync(api, 999999));
        await AssertStatusAsync(HttpStatusCode.NotFound, ChooseAsync(api, Guid.NewGuid(), used.Id));
    }

    private HttpClient HeadOffice() => site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

    private static string ActionFor(string html, RestrictionGroupSummary group) =>
        Assert.Single(Regex.Matches(html, $@"confirmId={group.Id}"">(\w+)<")).Groups[1].Value;

    private static Task<HttpResponseMessage> PostGroupAsync(
        HttpClient browser, string html, string handler, RestrictionGroupSummary group)
    {
        Assert.Matches($@"action=""{Page}\?handler={handler}""[^>]*>\s*<input type=""hidden"" name=""groupId"" value=""{group.Id}""", html);
        return PostAsync(browser, $"{Page}?handler={handler}", html, ("groupId", $"{group.Id}"));
    }

    private static Task<HttpResponseMessage> PostChoiceAsync(
        HttpClient browser, string page, string html, string group)
    {
        Assert.Contains($@"action=""{page}?handler=RestrictionGroup""", html);
        return PostAsync(browser, $"{page}?handler=RestrictionGroup", html, ("RestrictionGroupId", group));
    }

    private static Task<HttpResponseMessage> ArchiveAsync(HttpClient api, int group) =>
        api.PutAsJsonAsync($"{Groups}/{group}/archived", new { isArchived = true });

    private static Task<HttpResponseMessage> ChooseAsync(HttpClient api, Guid product, int group) =>
        api.PutAsJsonAsync(
            $"/api/v1/staff/head-office/products/{product}/restriction-group", new { restrictionGroupId = group });

    private async Task<RestrictionGroupSummary> AddGroupAsync(int productCount = 0, bool isArchived = false)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<RestrictionGroupStore>();
        int id = (await store.AddAsync($"Group {Guid.NewGuid():N}"))!.Id;
        for (int i = 0; i < productCount; i++)
            await AddProductAsync(id);
        return (await store.SetArchivedAsync(id, isArchived))!;
    }

    private async Task<CatalogItemSummary> AddProductAsync(int? groupId = null)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        CatalogItemSummary product = (await scope.ServiceProvider.GetRequiredService<CatalogStore>()
            .TryAddAsync($"R-{Guid.NewGuid().ToString("N")[..12]}", "SPF30", 12m)).Item!;
        await scope.ServiceProvider.GetRequiredService<ProductStore>().SetRestrictionGroupAsync(product.Id, groupId);
        return product;
    }

    private async Task<RestrictionGroupSummary?> FindGroupAsync(int id)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<RestrictionGroupStore>().ListAsync())
            .SingleOrDefault(group => group.Id == id);
    }
}
