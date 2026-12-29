using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Web.Services;

namespace Sales.Platform.IntegrationTests;

public sealed partial class StaffAccessTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Geography = "/api/v1/staff/head-office/geography";

    [Fact]
    public async Task Should_RouteSignInThroughStaffAndKeepTheCatalogueForNonStaff()
    {
        using HttpClient anonymous = site.Browser();
        using HttpResponseMessage login = await anonymous.GetAsync("/Account/Login");
        Assert.Equal("/staff", site.ReturnUrl(login.Headers.Location!));

        using HttpClient customer = site.Browser(site.CreateAccount([]));
        using HttpResponseMessage home = await customer.GetAsync("/staff");
        Assert.Equal("/", home.Headers.Location?.OriginalString);
        using HttpResponseMessage staffOnly = await customer.GetAsync("/rep/home");
        Assert.Equal(HttpStatusCode.Forbidden, staffOnly.StatusCode);
    }

    [Theory]
    [InlineData("Field Salesperson", "/rep/home", "Rep home")]
    [InlineData("Sales Manager", "/manager/visits", "Visit planning overview")]
    [InlineData("Head Office User", "/head-office/worklist", "Worklist")]
    public async Task Should_OpenOnlyAssignedArea_When_SigningIn(string role, string landing, string title)
    {
        using HttpClient browser = site.Browser(site.CreateAccount([role]));
        using HttpResponseMessage response = await browser.GetAsync("/staff");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(landing, response.Headers.Location?.OriginalString);
        using HttpResponseMessage page = await browser.GetAsync(response.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.True(page.Headers.CacheControl?.NoStore);
        string html = await page.Content.ReadAsStringAsync();
        Assert.Contains($"<h1>{title}</h1>", html);
        Assert.Contains("Sign out", html);
        foreach (string other in new[] { "/rep/home", "/manager/visits", "/head-office/worklist" }.Except([landing]))
        {
            Assert.DoesNotContain(other, html);
            using HttpResponseMessage denied = await browser.GetAsync(other);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            string message = await denied.Content.ReadAsStringAsync();
            Assert.Contains("Access denied", message);
            Assert.DoesNotContain("Manage geography", message);
            Assert.DoesNotContain("Team visits", message);
        }
    }

    [Theory]
    [InlineData("/css/site.css")]
    [InlineData("/css/staff.css")]
    public async Task Should_KeepVisualOrderSameAsFocusOrder_When_StylingTheHeader(string stylesheet)
    {
        using HttpClient browser = site.Browser();

        string css = await browser.GetStringAsync(stylesheet);

        Assert.DoesNotMatch(VisualReordering(), css);
    }

    [GeneratedRegex(@"(?<![-\w])order\s*:|(row|column)-reverse")]
    private static partial Regex VisualReordering();

    [Fact]
    public async Task Should_AllowPlacesMetadataSpansToShrinkAndWrap_When_StylingNarrowViewports()
    {
        using HttpClient browser = site.Browser();

        string css = await browser.GetStringAsync("/css/staff.css");

        Assert.DoesNotMatch(UnguardedPlacesSpanSiblingNoShrink(), css);
        Assert.Matches(NonSpanPlacesSiblingNoShrink(), css);

        Match narrowRule = NarrowViewportPlacesSiblingRule().Match(css);
        Assert.True(narrowRule.Success, "Expected @media (max-width: 46rem) to style .places div > span + *.");
        string declarations = narrowRule.Groups["declarations"].Value;
        Assert.Matches(@"flex-shrink\s*:\s*1\b", declarations);
        Assert.Matches(@"min-width\s*:\s*0\b", declarations);
        Assert.Matches(@"max-width\s*:\s*100%", declarations);
    }

    [GeneratedRegex(@"\.places\s+div\s*>\s*span\s*\+\s*\*\s*\{[^}]*flex-shrink\s*:\s*0")]
    private static partial Regex UnguardedPlacesSpanSiblingNoShrink();

    [GeneratedRegex(@"\.places\s+div\s*>\s*span\s*\+\s*:not\(span\)\s*\{[^}]*flex-shrink\s*:\s*0")]
    private static partial Regex NonSpanPlacesSiblingNoShrink();

    [GeneratedRegex(@"@media\s*\(\s*max-width\s*:\s*46rem\s*\)\s*\{[\s\S]*?\.places\s+div\s*>\s*span\s*\+\s*\*[^\{]*\{(?<declarations>[^}]*)\}")]
    private static partial Regex NarrowViewportPlacesSiblingRule();

    [GeneratedRegex(@"href=""([^""]+)"">Next page</a>")]
    private static partial Regex NextPageLink();

    [GeneratedRegex(@"action=""(/head-office/geography[^""]*)""")]
    private static partial Regex GeographyFormAction();

    [GeneratedRegex(@"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""")]
    private static partial Regex AntiforgeryToken();

    [Fact]
    public async Task Should_OpenAStaffArea_When_HoldingAnyOneStaffRole()
    {
        foreach (string role in StaffRoles.All)
        {
            using HttpClient browser = site.Browser(site.CreateAccount([role]));
            using HttpResponseMessage response = await browser.GetAsync("/staff");
            string? landing = response.Headers.Location?.OriginalString;
            Assert.True(landing is not (null or "/"), $"'{role}' has no area in Sales.Web.");
        }
    }

    [Fact]
    public async Task Should_SwitchAreasAndEnforceRemoval_When_CookieAndTokenStillHaveBothRoles()
    {
        StaffSite.Account user = site.CreateAccount(["Head Office User", "Sales Manager"]);
        using HttpClient browser = site.Browser(user);
        using HttpResponseMessage landing = await browser.GetAsync("/staff");
        Assert.Equal("/manager/visits", landing.Headers.Location?.OriginalString);
        string manager = await browser.GetStringAsync(landing.Headers.Location);
        Assert.Contains(@"href=""/head-office/worklist""", manager);
        string office = await browser.GetStringAsync("/head-office/worklist");
        Assert.Contains(@"href=""/manager/visits""", office);

        user.Roles = ["Head Office User"];
        using HttpResponseMessage denied = await browser.GetAsync("/manager/visits");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.DoesNotContain("/manager/visits", await browser.GetStringAsync("/head-office/worklist"));
    }

    [Fact]
    public async Task Should_ChallengeAndPreserveLocalPage_When_SessionExpiresOrUserSignsOut()
    {
        const string target = "/head-office/geography?regionId=12";
        StaffSite.Account user = site.CreateAccount(["Head Office User"]);
        using HttpClient expired = site.Browser(user, expired: true);
        using HttpResponseMessage get = await expired.GetAsync(target);
        using HttpResponseMessage post = await expired.PostAsync(target, null);
        Assert.Equal(HttpStatusCode.Redirect, get.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        Assert.Equal(target, site.ReturnUrl(get.Headers.Location!));
        Assert.Equal(target, site.ReturnUrl(post.Headers.Location!));

        using HttpClient browser = site.Browser(user);
        string html = await browser.GetStringAsync("/head-office/worklist");
        using var form = Form(html);
        using HttpResponseMessage logout = await browser.PostAsync("/Account/Logout", form);
        Assert.Equal("/connect/endsession", logout.Headers.Location?.AbsolutePath);
        using HttpResponseMessage after = await browser.GetAsync("/head-office/worklist");
        Assert.Equal("/connect/authorize", after.Headers.Location?.AbsolutePath);
        Assert.Equal("/head-office/worklist", site.ReturnUrl(after.Headers.Location!));
    }

    [Fact]
    public async Task Should_DenyDirectApiReadsAndWrites_When_TokenIsMissingOrScopeOrAssignmentIsWrong()
    {
        using HttpClient anonymous = site.Api();
        using HttpResponseMessage unauthenticated = await anonymous.GetAsync(Geography);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);

        using HttpClient unscoped = site.Api(site.CreateAccount(["Head Office User"], "profile"));
        using HttpResponseMessage missingScope = await unscoped.GetAsync(Geography);
        Assert.Equal(HttpStatusCode.Forbidden, missingScope.StatusCode);

        StaffSite.Account user = site.CreateAccount(["Head Office User"]);
        using HttpClient api = site.Api(user);
        using HttpClient browser = site.Browser(user);
        string html = await browser.GetStringAsync("/head-office/geography");
        using var form = Form(html, "Forbidden region");
        user.Roles = ["SysAdmin", "Field Salesperson"];

        using HttpResponseMessage refusedPost = await browser.PostAsync("/head-office/geography", form);
        using HttpResponseMessage read = await api.GetAsync(Geography);
        using HttpResponseMessage write = await api.PostAsJsonAsync($"{Geography}/regions", new { name = "Forbidden region" });
        Assert.Equal(HttpStatusCode.Forbidden, refusedPost.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        Assert.DoesNotContain("items", await read.Content.ReadAsStringAsync());
        user.Roles = ["Head Office User"];
        Assert.DoesNotContain("Forbidden region", await browser.GetStringAsync("/head-office/geography"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.Unauthorized, HttpStatusCode.Redirect)]
    public async Task Should_NotUseCachedRoles_When_IdentityServerRefusesRequest(HttpStatusCode failure, HttpStatusCode status)
    {
        // Repeated 503s can open the web client's circuit breaker. Keep them out of the shared site.
        await using var failureSite = new StaffSite();
        StaffSite.Account user = failureSite.CreateAccount(["Sales Manager"]);
        using HttpClient browser = failureSite.Browser(user);
        Assert.Contains("Team visits", await browser.GetStringAsync("/manager/visits"));
        user.Status = failure;
        using HttpResponseMessage response = await browser.GetAsync("/manager/visits");
        Assert.Equal(status, response.StatusCode);
        Assert.DoesNotContain("Team visits", await response.Content.ReadAsStringAsync());
    }

    public static TheoryData<string, Func<HttpResponseMessage>> UnusableRoleReplies => new()
    {
        { "server error", () => new HttpResponseMessage(HttpStatusCode.InternalServerError) },
        { "not found", () => new HttpResponseMessage(HttpStatusCode.NotFound) },
        { "redirect", () => new HttpResponseMessage(HttpStatusCode.Redirect) },
        { "malformed", () => Json("{") },
        { "null", () => Json("null") },
        { "someone else's roles", () => Json(@"{""sub"":""another-user"",""roles"":[""Head Office User""]}") },
        { "unreachable", () => throw new HttpRequestException("Unreachable.") },
        { "timeout", () => throw new TaskCanceledException("Timed out.") }
    };

    [Theory]
    [MemberData(nameof(UnusableRoleReplies), DisableDiscoveryEnumeration = true)]
    public async Task Should_ReportUnavailableAndGrantNothing_When_RolesCannotBeConfirmed(
        string reason, Func<HttpResponseMessage> reply)
    {
        StaffSite.Account user = site.CreateAccount(["Head Office User"]);
        user.Reply = reply;
        using HttpClient api = site.Api(user);

        using HttpResponseMessage access = await api.GetAsync("/api/v1/staff/access");
        using HttpResponseMessage geography = await api.GetAsync(Geography);

        Assert.True(access.StatusCode == HttpStatusCode.ServiceUnavailable, reason);
        Assert.True(geography.StatusCode == HttpStatusCode.ServiceUnavailable, reason);
        Assert.True(access.Headers.CacheControl?.NoStore);
        Assert.True(geography.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task Should_ReturnOnlyStaffRoles_When_ReadingAccess()
    {
        using HttpClient api = site.Api(site.CreateAccount(["SysAdmin", "Head Office User", "Field Salesperson"]));

        using HttpResponseMessage response = await api.GetAsync("/api/v1/staff/access");

        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(["Head Office User", "Field Salesperson"], (await response.Content.ReadFromJsonAsync<string[]>())!);
    }

    [Fact]
    public async Task Should_CreateAndBrowseGeography_When_FollowingHeadOfficeForms()
    {
        StaffSite.Account user = site.CreateAccount(["Head Office User"]);
        using HttpClient browser = site.Browser(user);
        string office = await browser.GetStringAsync("/head-office/worklist");
        Assert.Contains(@"href=""/head-office/geography""", office);
        string regions = await browser.GetStringAsync("/head-office/geography");
        using HttpResponseMessage noToken = await browser.PostAsync("/head-office/geography", null);
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);

        string counties = await AddPlaceAsync(browser, regions, "Leinster");
        Assert.Contains("Counties in Leinster", counties);
        string towns = await AddPlaceAsync(browser, counties, "Wicklow");
        Assert.Contains("Towns in Wicklow", towns);
        string saved = await AddPlaceAsync(browser, towns, " Rathdrum ");
        Assert.Contains("Added Rathdrum.", saved);
        Assert.Contains(">Rathdrum <span>", saved);
        using HttpResponseMessage duplicate = await PostPlaceAsync(browser, saved, "RATHDRUM");
        Assert.Contains("already exists here", await duplicate.Content.ReadAsStringAsync());

        using HttpClient api = site.Api(user);
        GeographyDto? root = await api.GetFromJsonAsync<GeographyDto>(Geography);
        int region = root!.Items.Single(r => r.Name == "Leinster").Id;
        GeographyDto? children = await api.GetFromJsonAsync<GeographyDto>($"{Geography}?regionId={region}");
        int county = Assert.Single(children!.Items).Id;
        GeographyDto? leaves = await api.GetFromJsonAsync<GeographyDto>($"{Geography}?regionId={region}&countyId={county}");
        Assert.Equal("Rathdrum", Assert.Single(leaves!.Items).Name);
        using HttpResponseMessage wrongRegion = await api.PostAsJsonAsync($"{Geography}/towns",
            new { name = "Arklow", regionId = region + 100, countyId = county });
        Assert.Equal(HttpStatusCode.NotFound, wrongRegion.StatusCode);
        using HttpResponseMessage orphan = await api.PostAsJsonAsync($"{Geography}/towns", new { name = "Arklow" });
        Assert.Equal(HttpStatusCode.BadRequest, orphan.StatusCode);
        using HttpResponseMessage blank = await api.PostAsJsonAsync($"{Geography}/regions", new { name = "  " });
        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);
    }

    [Fact]
    public async Task Should_KeepTheParentAndStableOrdering_When_FollowingGeographyPages()
    {
        using HttpClient browser = site.Browser(site.CreateAccount(["Head Office User"]));
        int regionId;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            var region = new Region { Name = "Paging region", NormalizedName = "PAGING REGION" };
            db.Regions.Add(region);
            await db.SaveChangesAsync();
            regionId = region.Id;
            db.Counties.AddRange(Enumerable.Range(1, 51).Reverse().Select(index => new County
            {
                RegionId = regionId,
                Name = $"County {index:D2}",
                NormalizedName = $"COUNTY {index:D2}"
            }));
            await db.SaveChangesAsync();
        }

        string first = await browser.GetStringAsync($"/head-office/geography?regionId={regionId}");
        Assert.Contains("County 01", first);
        Assert.Contains("County 50", first);
        Assert.DoesNotContain("County 51", first);
        string next = NextPageLink().Match(first).Groups[1].Value;
        Assert.NotEmpty(next);
        string last = await browser.GetStringAsync(WebUtility.HtmlDecode(next));
        Assert.Contains("Counties in Paging region", last);
        Assert.Contains("County 51", last);
        Assert.DoesNotContain("County 50", last);
        Assert.DoesNotContain("Next page", last);
    }

    [Fact]
    public async Task Should_CheckRolesOncePerApiCall_When_PageLoadsOrSavesData()
    {
        StaffSite.Account user = site.CreateAccount(["Head Office User"]);
        using HttpClient browser = site.Browser(user);

        string regions = await browser.GetStringAsync("/head-office/geography");
        Assert.Equal(1, user.RoleChecks);

        string name = $"Region {Guid.NewGuid():N}";
        using HttpResponseMessage added = await PostPlaceAsync(browser, regions, name);
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        Assert.Equal(2, user.RoleChecks);

        // A refused save is one call, and reloading the list to show the message is another.
        using HttpResponseMessage duplicate = await PostPlaceAsync(browser, regions, name);
        Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
        Assert.Equal(4, user.RoleChecks);
    }

    [Fact]
    public async Task Should_LinkEveryAssignedAreaAndMarkTheCurrentOne_When_PageLoadsData()
    {
        using HttpClient browser = site.Browser(site.CreateAccount(["Head Office User", "Sales Manager"]));

        string html = await browser.GetStringAsync("/head-office/geography");

        Assert.Contains(@"href=""/manager/visits"">Manager</a>", html);
        Assert.Matches(@"<a[^>]*aria-current=""true""[^>]*>Head Office</a>", html);
        Assert.DoesNotContain("/rep/home", html);
    }

    [Theory]
    [InlineData("Sales Manager", @"href=""/manager/visits""")]
    [InlineData("SysAdmin", @"href=""/staff""")]
    public async Task Should_DenyDataPageAndKeepOwnNavigation_When_RoleIsNotAssigned(string role, string link)
    {
        using HttpClient browser = site.Browser(site.CreateAccount([role]));

        using HttpResponseMessage response = await browser.GetAsync("/head-office/geography");
        string html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Contains("Access denied", html);
        Assert.Contains(link, html);
        Assert.DoesNotContain("New region name", html);
        Assert.DoesNotContain("/head-office/worklist", html);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.Unauthorized, HttpStatusCode.Redirect)]
    public async Task Should_NotShowDataPage_When_RolesCannotBeConfirmed(HttpStatusCode failure, HttpStatusCode status)
    {
        await using var failureSite = new StaffSite();
        StaffSite.Account user = failureSite.CreateAccount(["Head Office User"]);
        user.Status = failure;
        using HttpClient browser = failureSite.Browser(user);

        using HttpResponseMessage response = await browser.GetAsync("/head-office/geography");

        Assert.Equal(status, response.StatusCode);
        Assert.DoesNotContain("New region name", await response.Content.ReadAsStringAsync());
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static async Task<string> AddPlaceAsync(HttpClient browser, string html, string name)
    {
        using HttpResponseMessage response = await PostPlaceAsync(browser, html, name);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return await browser.GetStringAsync(response.Headers.Location);
    }

    private static async Task<HttpResponseMessage> PostPlaceAsync(HttpClient browser, string html, string name)
    {
        string action = GeographyFormAction().Match(html).Groups[1].Value;
        Assert.NotEmpty(action);
        using var form = Form(html, name);
        return await browser.PostAsync(WebUtility.HtmlDecode(action), form);
    }

    private static FormUrlEncodedContent Form(string html, string name = "")
    {
        string token = AntiforgeryToken().Match(html).Groups[1].Value;
        Assert.NotEmpty(token);
        return new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token, ["Name"] = name });
    }
}
