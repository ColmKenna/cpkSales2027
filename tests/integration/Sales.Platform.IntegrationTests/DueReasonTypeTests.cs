using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class DueReasonTypeTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Endpoint = "/api/v1/staff/manager/due-reason-types";
    private const string Page = "/manager/due-reason-types";

    [Fact]
    public async Task Should_SaveEveryIconAndColourOnOffer_When_AddingTypes()
    {
        using HttpClient browser = Manager();
        Assert.Contains($@"href=""{Page}""", await ReadAsync(browser, "/manager/campaigns"));
        string html = await ReadAsync(browser, Page);
        Assert.Contains("Order deadline · Not used", html);
        string[] icons = Enum.GetNames<DueReasonIcon>(), colours = Enum.GetNames<DueReasonColour>();
        Assert.All(icons, icon => Assert.Contains($@"name=""Icon"" value=""{icon}""", html));
        Assert.All(colours, colour => Assert.Contains($@"name=""Colour"" value=""{colour}""", html));

        for (int i = 0; i < icons.Length; i++)
        {
            string name = $"Every {icons[i]}", colour = colours[i % colours.Length];
            await AssertStatusAsync(HttpStatusCode.Redirect, SaveAsync(browser, html, name, icons[i], colour));
            string saved = await ReadAsync(browser, Page);
            Assert.Contains($"Added {name}.", saved);
            Assert.Matches(
                $@"reason-{colour.ToLowerInvariant()}""[^>]*data-reason=""{icons[i]}""(?:(?!</svg>)[\s\S])*</svg>\s*<span>{name} · Not used", saved);
        }

        Assert.Contains("Enter a name of up to 50 characters.", await AskedAsync(" ", "Star", "Red"));
        string noIcon = await AskedAsync("Other", "Skull", "Red"), noColour = await AskedAsync("Other", "Star", "");
        Assert.Contains("Choose an icon.", noIcon);
        AssertInvalid("Icon", noIcon);
        Assert.Contains("Choose a colour.", noColour);
        AssertInvalid("Colour", noColour);
        string taken = await AskedAsync("every STAR", "Star", "Red");
        Assert.Contains("Another type already has this name. It may be archived.", taken);
        Assert.Contains(@"value=""every STAR""", taken);

        async Task<string> AskedAsync(string name, string icon, string colour)
        {
            using HttpResponseMessage response = await SaveAsync(browser, html, name, icon, colour);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task Should_KeepTheTypeOnlyWhereItIs_When_ItIsArchived()
    {
        int type = await AddTypeAsync("Stock take");
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        rep.Name = "Aoife";
        using HttpClient browser = Manager(), home = site.Browser(rep);
        string oneOff = $"/manager/territories/location/{shop}/one-offs/new";
        string form = await ReadAsync(browser, oneOff);
        await AssertStatusAsync(HttpStatusCode.Redirect, AskForVisitAsync());
        Assert.Contains("Stock take: Count it all", await ReadAsync(home, "/rep/home"));

        // Changing it shows at once on the visit that has it.
        string list = await ReadAsync(browser, $"{Page}?changeId={type}");
        Assert.Contains("Change Stock take", list);
        Assert.Contains("Used by 1 one-off visit. The change shows wherever", list);
        Assert.Matches(@"name=""Icon"" value=""Box"" required checked", list);
        await AssertStatusAsync(HttpStatusCode.Redirect, SaveAsync(browser, list, "Full count", "Speech", "Grey", type));
        Assert.Contains("Saved Full count.", await ReadAsync(browser, Page));

        // Opening the question changes nothing.
        Assert.Contains("Archive Full count?", await ReadAsync(browser, $"{Page}?archiveId={type}"));
        Assert.Contains(">Full count</option>", await ReadAsync(browser, oneOff));
        await SendAsync("Archive");
        string archived = await ReadAsync(browser, Page);
        Assert.Contains("Archived Full count.", archived);
        Assert.Contains(@"Un-archive<span class=""sr-only"">: Full count</span>", archived);
        Assert.DoesNotContain("Archive Full count?", await ReadAsync(browser, $"{Page}?archiveId={type}"));

        Assert.DoesNotContain(">Full count</option>", await ReadAsync(browser, oneOff));
        Assert.DoesNotContain(">Full count</option>", await ReadAsync(browser, "/manager/campaigns/new"));
        string visit = await ReadAsync(home, "/rep/home");
        Assert.Contains("Full count: Count it all", visit);
        Assert.Contains(@"data-reason=""Speech""", visit);

        // The form for a visit was still open when the type was archived.
        using (HttpResponseMessage late = await AskForVisitAsync())
            Assert.Contains("Choose a type from the list.", await late.Content.ReadAsStringAsync());

        await SendAsync("Unarchive");
        Assert.Contains("Full count is active again.", await ReadAsync(browser, Page));
        Assert.Contains(">Full count</option>", await ReadAsync(browser, oneOff));

        Task SendAsync(string handler) => AssertStatusAsync(
            HttpStatusCode.Redirect, PostAsync(browser, $"{Page}?handler={handler}", list, ("typeId", $"{type}")));

        Task<HttpResponseMessage> AskForVisitAsync()
        {
            DateOnly today = new BusinessCalendar(TimeProvider.System).Today;
            return PostAsync(browser, oneOff, form,
                ("Key", $"{Guid.NewGuid()}"), ("RepId", rep.Subject), ("SeenOwnerId", rep.Subject),
                ("StartsOn", Iso(today)), ("EndsOn", Iso(today.AddDays(5))), ("ReasonTypeId", $"{type}"),
                ("Reason", "Count it all"));
        }
    }

    [Fact]
    public async Task Should_RefuseTheRequest_When_ItIsNotAManagersOrIsUnusable()
    {
        var valid = new { name = "Refused", icon = "Star", colour = "Red" };
        foreach (string role in new[] { StaffRoles.Rep, StaffRoles.HeadOffice, "SysAdmin" })
        {
            StaffSite.Account caller = site.CreateAccount([role]);
            using HttpClient other = site.Api(caller), browser = site.Browser(caller);
            await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(Page));
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.GetAsync(Endpoint));
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.PostAsJsonAsync(Endpoint, valid));
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.PutAsJsonAsync($"{Endpoint}/1", valid));
            await AssertStatusAsync(
                HttpStatusCode.Forbidden, other.PutAsJsonAsync($"{Endpoint}/1/archived", new { isArchived = true }));
        }

        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.Manager])), manager = Manager();
        foreach (object unusable in new object[]
        {
            valid with { name = " " }, valid with { name = new string('x', 51) }, valid with { icon = "Skull" },
            valid with { colour = "Pink" }, new { valid.name, valid.icon }, new { valid.name, icon = 99, valid.colour }
        })
        {
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(Endpoint, unusable));
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PutAsJsonAsync($"{Endpoint}/1", unusable));
        }

        await AssertStatusAsync(HttpStatusCode.NotFound, api.PutAsJsonAsync($"{Endpoint}/9999", valid));
        await AssertStatusAsync(
            HttpStatusCode.NotFound, api.PutAsJsonAsync($"{Endpoint}/9999/archived", new { isArchived = true }));
        await AssertStatusAsync(HttpStatusCode.NotFound, manager.GetAsync($"{Page}?changeId=9999"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, manager.GetAsync($"{Page}?changeId=many"));

        // There is no way to delete one.
        await AssertStatusAsync(HttpStatusCode.MethodNotAllowed, api.DeleteAsync($"{Endpoint}/1"));
    }

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static Task<HttpResponseMessage> SaveAsync(
        HttpClient browser, string html, string name, string icon, string colour, int? id = null) =>
        PostAsync(browser, $"{Page}?handler=Save", html,
            ("Name", name), ("Icon", icon), ("Colour", colour), ("ChangeId", $"{id}"));

    private HttpClient Manager() => site.Browser(site.CreateAccount([StaffRoles.Manager]));

    private async Task<int> AddTypeAsync(string name)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<DueReasonTypeStore>()
            .AddAsync(name, DueReasonIcon.Box, DueReasonColour.Blue))!.Type.Id;
    }
}
