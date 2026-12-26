using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Features.Catalog;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class RestrictionPermissionTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Permissions = "/api/v1/staff/manager/restriction-permissions";
    private const string Page = "/manager/rep-permissions";

    [GeneratedRegex(@"<nav class=""path"" aria-label=""Breadcrumb"">([\s\S]*?)</nav>")]
    private static partial Regex BreadcrumbNav();

    [Fact]
    public async Task Should_GrantThenRemoveOnlyAfterTheWarning_When_FollowingThePages()
    {
        RestrictionGroupSummary group = await AddGroupAsync();
        StaffSite.Account rep = CreateRep("Colm Walsh");
        using HttpClient browser = Manager();
        string page = $"{Page}/{rep.Subject}";
        Assert.Contains($@"href=""{Page}""", await browser.GetStringAsync("/manager/visits"));
        string list = await ReadAsync(browser, Page);
        Assert.Contains($@"<a href=""{page}"">Colm Walsh</a>", list);
        Assert.DoesNotContain(group.Name, list);

        string html = await browser.GetStringAsync(page);
        using HttpResponseMessage granted = await PostAsync(
            browser, $"{page}?handler=Grant", html, ("groupId", $"{group.Id}"));
        Assert.Equal(page, granted.Headers.Location!.OriginalString);
        Assert.Contains($"Colm Walsh now has permission for {group.Name}.", await ReadAsync(browser, page));
        Assert.Contains(group.Name, await ReadAsync(browser, Page));

        string question = await ReadAsync(browser, $"{page}?removeId={group.Id}");
        Assert.Contains($"Remove permission for {group.Name}?", question);
        Assert.Contains(
            $"Colm Walsh will lose {group.Name} immediately. Submitted Pending orders are unaffected.", Regex.Replace(question, @"\s+", " "));
        Assert.Contains($"{group.Name} · Active", question);

        using HttpResponseMessage removed = await PostAsync(
            browser, $"{page}?handler=Remove", question, ("groupId", $"{group.Id}"));
        Assert.Equal(page, removed.Headers.Location!.OriginalString);
        string after = await ReadAsync(browser, page);
        Assert.Contains($"Colm Walsh no longer has permission for {group.Name}.", after);
        Assert.DoesNotContain($"{group.Name} · Active", after);
        Assert.DoesNotContain(group.Name, await ReadAsync(browser, Page));
    }

    [Fact]
    public async Task Should_OfferToGrantAgain_When_TheGroupWasArchivedForATime()
    {
        RestrictionGroupSummary group = await AddGroupAsync();
        StaffSite.Account rep = CreateRep("Aoife Byrne");
        using HttpClient browser = Manager();
        string page = $"{Page}/{rep.Subject}";
        string html = await browser.GetStringAsync(page);
        await AssertStatusAsync(HttpStatusCode.Redirect,
            PostAsync(browser, $"{page}?handler=Grant", html, ("groupId", $"{group.Id}")));

        await SetArchivedAsync(group.Id, true);
        string archived = await ReadAsync(browser, page);
        Assert.Contains($"{group.Name} · Inactive, because the group is archived", archived);
        Assert.DoesNotContain($"Grant again<span class=\"sr-only\">: {group.Name}", archived);
        using HttpResponseMessage refused = await PostAsync(
            browser, $"{page}?handler=Grant", html, ("groupId", $"{group.Id}"));
        Assert.Contains("so the permission was not granted", await refused.Content.ReadAsStringAsync());
        Assert.Contains("changes nothing that Aoife Byrne can sell now",
            await ReadAsync(browser, $"{page}?removeId={group.Id}"));

        await SetArchivedAsync(group.Id, false);
        string restored = await ReadAsync(browser, page);
        Assert.Contains($"{group.Name} · Inactive, because the group was archived for a time", restored);
        Assert.Contains($"Grant again<span class=\"sr-only\">: {group.Name}", restored);
        await AssertStatusAsync(HttpStatusCode.Redirect,
            PostAsync(browser, $"{page}?handler=Grant", html, ("groupId", $"{group.Id}")));
        Assert.Contains($"{group.Name} · Active", await ReadAsync(browser, page));
    }

    [Fact]
    public async Task Should_ShowTheRepAndOfferOnlyToArchive_When_AGroupHasAPermissionButNoProducts()
    {
        RestrictionGroupSummary group = await AddGroupAsync();
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.Manager]));
        await AssertStatusAsync(HttpStatusCode.OK, GrantAsync(api, CreateRep("Colm").Subject, group.Id));
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        string html = await ReadAsync(headOffice, "/head-office/restriction-groups");
        string question = await ReadAsync(headOffice, $"/head-office/restriction-groups?confirmId={group.Id}");

        Assert.Contains($"{group.Name} · Used by 1 rep", html);
        Assert.Matches($@"confirmId={group.Id}"">Archive<", html);
        Assert.Contains($"Archive {group.Name}?", question);
    }

    [Theory]
    [InlineData(StaffRoles.Rep)]
    [InlineData(StaffRoles.HeadOffice)]
    [InlineData("SysAdmin")]
    public async Task Should_ReturnAndSaveNothing_When_CallerIsNotAManager(string role)
    {
        RestrictionGroupSummary group = await AddGroupAsync();
        StaffSite.Account rep = CreateRep("Colm");
        StaffSite.Account user = site.CreateAccount([role]);
        using HttpClient browser = site.Browser(user);
        using HttpClient api = site.Api(user);
        string path = $"{Permissions}/{rep.Subject}";

        foreach (string page in new[] { Page, $"{Page}/{rep.Subject}" })
        {
            using HttpResponseMessage denied = await browser.GetAsync(page);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            Assert.DoesNotContain(group.Name, await denied.Content.ReadAsStringAsync());
        }

        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(Permissions));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(path));
        await AssertStatusAsync(HttpStatusCode.Forbidden, GrantAsync(api, rep.Subject, group.Id));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.DeleteAsync($"{path}/{group.Id}"));
        Assert.Equal(0, (await FindGroupAsync(group.Id)).RepCount);
    }

    [Fact]
    public async Task Should_RefuseUnknownRepsAndGroups_When_CallingTheApiDirectly()
    {
        RestrictionGroupSummary group = await AddGroupAsync();
        string rep = CreateRep("Colm").Subject;
        StaffSite.Account manager = site.CreateAccount([StaffRoles.Manager]);
        using HttpClient api = site.Api(manager);

        // A manager is staff, but not a rep.
        await AssertStatusAsync(HttpStatusCode.NotFound, api.GetAsync($"{Permissions}/{manager.Subject}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, GrantAsync(api, manager.Subject, group.Id));
        await AssertStatusAsync(HttpStatusCode.NotFound, GrantAsync(api, rep, 999999));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.DeleteAsync($"{Permissions}/{rep}/999999"));
        await SetArchivedAsync(group.Id, true);
        await AssertStatusAsync(HttpStatusCode.Conflict, GrantAsync(api, rep, group.Id));
        Assert.Equal(0, (await FindGroupAsync(group.Id)).RepCount);
    }

    [Fact]
    public async Task Should_LabelTheVisitsBreadcrumbConsistently_When_ViewingRepPermissionPages()
    {
        StaffSite.Account rep = CreateRep("Colm Walsh");
        using HttpClient browser = Manager();

        string list = await browser.GetStringAsync(Page);
        string details = await browser.GetStringAsync($"{Page}/{rep.Subject}");

        foreach (string html in new[] { list, details })
        {
            Match breadcrumb = BreadcrumbNav().Match(html);
            Assert.True(breadcrumb.Success);
            Assert.Contains(@"<a href=""/manager/visits"">Visit planning</a>", breadcrumb.Groups[1].Value);
        }
    }

    private HttpClient Manager() => site.Browser(site.CreateAccount([StaffRoles.Manager]));

    private StaffSite.Account CreateRep(string name)
    {
        StaffSite.Account rep = site.CreateAccount([StaffRoles.Rep]);
        rep.Name = name;
        return rep;
    }

    private static Task<HttpResponseMessage> GrantAsync(HttpClient api, string repId, int groupId) =>
        api.PutAsync($"{Permissions}/{repId}/{groupId}", null);

    private async Task<RestrictionGroupSummary> AddGroupAsync()
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<RestrictionGroupStore>()
            .AddAsync($"Group {Guid.NewGuid():N}"))!;
    }

    private async Task SetArchivedAsync(int groupId, bool isArchived)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<RestrictionGroupStore>().SetArchivedAsync(groupId, isArchived);
    }

    private async Task<RestrictionGroupSummary> FindGroupAsync(int groupId)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<RestrictionGroupStore>().ListAsync())
            .Single(group => group.Id == groupId);
    }
}
