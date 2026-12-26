using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Data;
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

    [GeneratedRegex(@"id=""lead-(\d+)""")]
    private static partial Regex LeadItem();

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
        Assert.Contains("Scheduled (0)", page);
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

        string page = await ReadAsync(browser, Page + "?show=scheduled");
        Assert.Contains($"Saved as a Scheduled Lead: {Chemist}. It becomes Active on ", page);
        Assert.Contains("Active and Stale (0)", page);
        Assert.Contains("Scheduled (1)", page);
        Assert.Contains("Actionable from ", page);
        Assert.DoesNotContain("Followed up today", page);
        Assert.DoesNotContain($"<strong>{Chemist}</strong>", await ReadAsync(browser, Page));

        await AssertStatusAsync(HttpStatusCode.Redirect, CloseAsync(browser, page, "It will be a bank", "scheduled"));
        Assert.Contains("You have no Scheduled Leads.", await ReadAsync(browser, Page + "?show=scheduled"));
    }

    [Fact]
    public async Task Should_FlagTheLeadUntilItIsFollowedUp_When_NothingHappenedForTheStalePeriod()
    {
        StaffSite.Account account = site.CreateAccount([StaffRoles.Rep]);
        using HttpClient browser = site.Browser(account);
        await AssertStatusAsync(HttpStatusCode.Redirect, SendAsync(browser, await ReadAsync(browser, Page)));
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            DateTimeOffset nineWeeksAgo = BusinessCalendar.At(Today.AddDays(-9 * 7), new TimeOnly(12, 0));
            await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Leads
                .Where(lead => lead.RepId == account.Subject)
                .ExecuteUpdateAsync(lead => lead.SetProperty(l => l.CapturedAtUtc, nineWeeksAgo));
        }

        string stale = await ReadAsync(browser, Page);
        Assert.Contains("Active and Stale (1)", stale);
        Assert.Contains("Stale (1)</h2>", stale);
        Assert.Contains("No activity for 9 weeks — follow up or archive", stale);

        await AssertStatusAsync(
            HttpStatusCode.Redirect, PostAsync(browser, Page + "?handler=FollowUp", stale, ("id", LeadId(stale))));
        string page = await ReadAsync(browser, Page);
        Assert.Contains($"Followed up today: {Chemist}.", page);
        Assert.Contains("Active (1)</h2>", page);
        Assert.Contains("· Followed up ", page);
        Assert.DoesNotContain("No activity for", page);
        Assert.DoesNotContain("stale-leads", page);
    }

    [Fact]
    public async Task Should_MoveTheLeadToDead_When_TheRepClosesItWithAReason()
    {
        using HttpClient browser = Rep();
        await AssertStatusAsync(HttpStatusCode.Redirect, SendAsync(browser, await ReadAsync(browser, Page)));
        string form = await ReadAsync(browser, Page);

        foreach ((string reason, string problem) in new[]
        {
            (" ", "Enter why you are closing this Lead."), (new string('x', 201), "Use at most 200 characters.")
        })
        {
            using HttpResponseMessage response = await CloseAsync(browser, form, reason);
            string asked = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
            Assert.Contains(problem, asked);
            Assert.Contains(reason.Trim(), asked);
            Assert.Contains("Active (1)</h2>", asked);
        }

        await AssertStatusAsync(HttpStatusCode.Redirect, CloseAsync(browser, form, "Unit never opened"));
        string page = await ReadAsync(browser, Page);
        Assert.Contains($"Marked as Dead: {Chemist}.", page);
        Assert.Contains("You have no Active Leads.", page);
        Assert.DoesNotContain("Unit never opened</div>", page);
        string dead = await ReadAsync(browser, Page + "?show=dead");
        Assert.Contains("Dead (1)</h2>", dead);
        Assert.Contains("</strong> Unit never opened</div>", dead);
        Assert.DoesNotContain("Mark as Dead", dead);

        // A page that was open before still has the buttons.
        await AssertStatusAsync(HttpStatusCode.Redirect, CloseAsync(browser, form, "Unit never opened"));
        Assert.Contains("That Lead is not open any more.", await PostPageAsync(
            browser, Page + "?handler=Close", form, ("id", LeadId(form)), ("reason", "Now a bank")));
        Assert.Contains("can't be followed up now", await PostPageAsync(
            browser, Page + "?handler=FollowUp", form, ("id", LeadId(form))));
    }

    [Fact]
    public async Task Should_NotFindTheLead_When_ItIsAnotherReps()
    {
        using HttpClient browser = Rep(), other = Rep();
        await AssertStatusAsync(HttpStatusCode.Redirect, SendAsync(browser, await ReadAsync(browser, Page)));
        string mine = await ReadAsync(browser, Page), theirs = await ReadAsync(other, Page);

        await AssertStatusAsync(
            HttpStatusCode.NotFound, PostAsync(other, Page + "?handler=FollowUp", theirs, ("id", LeadId(mine))));
        await AssertStatusAsync(HttpStatusCode.NotFound, PostAsync(
            other, Page + "?handler=Close", theirs, ("id", LeadId(mine)), ("reason", "Not mine")));
        Assert.Contains("Active (1)</h2>", await ReadAsync(browser, Page));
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
            await AssertStatusAsync(HttpStatusCode.Forbidden, other.PostAsync(Endpoint + "/1/follow-up", null));
            await AssertStatusAsync(
                HttpStatusCode.Forbidden, other.PostAsJsonAsync(Endpoint + "/1/closure", new { reason = "Closed" }));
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
        await AssertStatusAsync(
            HttpStatusCode.BadRequest, api.PostAsJsonAsync(Endpoint + "/1/closure", new { reason = " " }));
    }

    private HttpClient Rep() => site.Browser(site.CreateAccount([StaffRoles.Rep]));

    /// <summary>The first lead on a page.</summary>
    private static string LeadId(string page) => LeadItem().Match(page).Groups[1].Value;

    private static Task<HttpResponseMessage> CloseAsync(
        HttpClient browser, string page, string reason, string show = "") =>
        PostAsync(browser, $"{Page}?handler=Close&show={show}", page, ("id", LeadId(page)), ("reason", reason));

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
