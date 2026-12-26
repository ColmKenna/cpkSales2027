using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Sales.Api.Auth;
using Sales.Api.Features.Visits;
using Sales.Web.Pages.Staff.Rep;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class LeadTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Page = "/rep/leads";
    private const string Endpoint = "/api/v1/staff/rep/leads";
    private const string Chemist = "New chemist, Main Street Arklow";
    private const string Source = "Mentioned by Murphy's Rathdrum";

    private static readonly DateOnly Today = new BusinessCalendar(TimeProvider.System).Today;

    [GeneratedRegex(@"name=""SubmissionId"" value=""([^""]+)""")]
    private static partial Regex SubmissionId();

    [Fact]
    public async Task Should_SaveTheLeadForTheRepOnce_When_TheyCaptureIt()
    {
        // Nobody has assigned this rep anything yet.
        using HttpClient browser = Rep(), other = Rep();
        Assert.Contains($@"href=""{Page}""", await ReadAsync(browser, "/rep/home"));
        string form = await ReadAsync(browser, Page);
        Assert.Contains("You have no Active Leads.", form);

        await AssertStatusAsync(HttpStatusCode.Redirect, SendAsync(browser, form));
        await AssertStatusAsync(HttpStatusCode.Redirect, SendAsync(browser, form));

        string page = await ReadAsync(browser, Page);
        Assert.Contains($"Saved as an Active Lead: {Chemist}.", page);
        Assert.Contains("Active (1)", page);
        Assert.Contains($"<strong>{Chemist}</strong>", page);
        Assert.Contains($"<div>{Source}</div>", page);
        Assert.DoesNotContain("scheduled-leads", page);
        Assert.NotEqual(SubmissionId().Match(form).Value, SubmissionId().Match(page).Value);
        Assert.Contains("You have no Active Leads.", await ReadAsync(other, Page));
    }

    [Fact]
    public async Task Should_ScheduleTheLead_When_ItIsActionableLater()
    {
        using HttpClient browser = Rep();
        string form = await ReadAsync(browser, Page);
        await AssertStatusAsync(
            HttpStatusCode.Redirect, SendAsync(browser, form, ("ActionableFrom", PlannerModel.Iso(Today.AddDays(30))!)));

        string page = await ReadAsync(browser, Page);
        Assert.Contains($"Saved as a Scheduled Lead: {Chemist}. It becomes Active on ", page);
        Assert.Contains("Active (0)", page);
        Assert.Contains("Scheduled (1)", page);
        Assert.Contains("Actionable from ", page);
    }

    [Fact]
    public async Task Should_AskAgainAndKeepWhatWasEntered_When_SomethingIsWrong()
    {
        using HttpClient browser = Rep();
        string form = await ReadAsync(browser, Page);
        await AssertAskedAsync("Enter what it is and where.", ("Description", " "));
        await AssertAskedAsync("Enter where the Lead came from.", ("Source", ""));
        await AssertAskedAsync("Use at most 200 characters.", ("Description", new string('x', 201)));
        await AssertAskedAsync("The day can't be in the past.", ("ActionableFrom", PlannerModel.Iso(Today.AddDays(-1))!));
        await AssertAskedAsync("within two years", ("ActionableFrom", PlannerModel.Iso(Today.AddYears(3))!));
        await AssertAskedAsync("actionable-error", ("ActionableFrom", "soon"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, SendAsync(browser, form, ("SubmissionId", "")));
        Assert.Contains("You have no Active Leads.", await ReadAsync(browser, Page));

        // Going back to a form that was saved and changing it doesn't lose what the rep typed.
        await AssertStatusAsync(HttpStatusCode.Redirect, SendAsync(browser, form));
        string again = await AssertAskedAsync("You saved a Lead from this form before", ("Source", "Seen from the car"));
        Assert.Contains(@"value=""Seen from the car""", again);
        await AssertStatusAsync(HttpStatusCode.Redirect, SendAsync(browser, again, ("Source", "Seen from the car")));
        Assert.Contains("Active (2)", await ReadAsync(browser, Page));

        async Task<string> AssertAskedAsync(string expected, (string, string) wrong)
        {
            using HttpResponseMessage response = await SendAsync(browser, form, wrong);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            string page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
            Assert.Contains(expected, page);
            return page;
        }
    }

    [Fact]
    public async Task Should_RefuseTheRequest_When_ItIsNotARepsOrIsUnusable()
    {
        var valid = new { submissionId = Guid.NewGuid(), description = Chemist, source = Source, actionableFrom = (DateOnly?)null };
        foreach (string role in new[] { StaffRoles.Manager, StaffRoles.HeadOffice })
        {
            StaffSite.Account caller = site.CreateAccount([role]);
            using HttpClient other = site.Api(caller), browser = site.Browser(caller);
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.GetAsync(Endpoint));
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.PostAsJsonAsync(Endpoint, valid));
            await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(Page));
        }

        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.Rep]));
        foreach (object unusable in new object[]
        {
            valid with { submissionId = Guid.Empty }, valid with { description = " " }, valid with { source = null! },
            valid with { source = new string('x', 201) }, valid with { actionableFrom = Today.AddDays(-1) }
        })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(Endpoint, unusable));
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync(Endpoint, valid));
        await AssertStatusAsync(HttpStatusCode.Conflict, api.PostAsJsonAsync(Endpoint, valid with { source = "Another" }));
    }

    private HttpClient Rep() => site.Browser(site.CreateAccount([StaffRoles.Rep]));

    /// <summary>Sends the form that the page has, with one field changed.</summary>
    private static Task<HttpResponseMessage> SendAsync(
        HttpClient browser, string form, (string Name, string Value)? changed = null)
    {
        var fields = new Dictionary<string, string>
        {
            ["SubmissionId"] = SubmissionId().Match(form).Groups[1].Value,
            ["Description"] = Chemist,
            ["Source"] = Source,
            ["ActionableFrom"] = ""
        };
        if (changed is { } field)
            fields[field.Name] = field.Value;
        return PostAsync(browser, Page, form, [.. fields.Select(f => (f.Key, f.Value))]);
    }
}
