using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class RepTargetTests(StaffSite site) : IClassFixture<StaffSite>
{
    [GeneratedRegex(@"name=""Rows\[\d+\]\.RepId"" value=""([^""]+)""")]
    private static partial Regex RepTargetFieldPattern();

    private const string Page = "/manager/targets";
    private const string Endpoint = "/api/v1/staff/manager/targets/reps";

    [Fact]
    public async Task Should_SaveSingleScreenTargetsAndCarryForward_When_ManagerPlansPeriods()
    {
        (StaffSite.Account rep1, int shop1) = await site.AddRepAsync();
        (StaffSite.Account rep2, int shop2) = await site.AddRepAsync();
        rep1.Name = "Aoife Target";
        rep2.Name = "Colm Target";

        StaffSite.Account manager = site.CreateAccount([StaffRoles.Manager]);
        using HttpClient browser = site.Browser(manager), api = site.Api(manager);

        int county1 = await ReadCountyAsync(shop1);
        int county2 = await ReadCountyAsync(shop2);
        await AssertStatusAsync(HttpStatusCode.OK, api.PutAsJsonAsync("/api/v1/staff/manager/area", new
        {
            places = new[]
            {
                new { level = "County", id = county1 },
                new { level = "County", id = county2 }
            }
        }));

        // Linked from Manager overview (Visits).
        string overview = await ReadAsync(browser, "/manager/visits");
        Assert.Contains($@"href=""{Page}""", overview);

        string q4Url = $"{Page}?period=2026-Q4";
        string q4Html = Flat(await ReadAsync(browser, q4Url));
        Assert.Contains("<h2>Q4 2026</h2>", q4Html);
        Assert.Contains("Aoife Target", q4Html);
        Assert.Contains("Colm Target", q4Html);
        Assert.Contains("Feedback only — no team target is stored.", q4Html);

        // Save Aoife with value + units, leave Colm blank (Blank != Zero).
        var ordered = await ReadRepIdsOrderAsync(q4Html);
        List<(string, string)> values =
        [
            ("Period", "2026-Q4"),
            ("Everywhere", "false")
        ];
        for (int i = 0; i < ordered.Count; i++)
        {
            string id = ordered[i];
            values.Add(($"Rows[{i}].RepId", id));
            values.Add(($"Rows[{i}].Value", id == rep1.Subject ? "40000" : ""));
            values.Add(($"Rows[{i}].Units", id == rep1.Subject ? "250.5" : ""));
        }

        using HttpResponseMessage savedResponse = await PostAsync(
            browser, q4Url, await ReadAsync(browser, q4Url), [.. values]);
        Assert.Equal(HttpStatusCode.Redirect, savedResponse.StatusCode);
        string savedHtml = Flat(await ReadAsync(browser, savedResponse.Headers.Location!.OriginalString));
        Assert.Contains("Saved 1 rep target for Q4 2026.", savedHtml);
        Assert.Contains($"{40000m:C}", savedHtml);
        Assert.Contains("1 of 2", savedHtml);
        Assert.Contains("250.5", savedHtml);

        // Confirm Blank != Zero in the database and empty value in HTML.
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            Assert.False(await db.RepTargets.AnyAsync(t => t.RepId == rep2.Subject));
            Assert.True(await db.RepTargets.AnyAsync(t => t.RepId == rep1.Subject && t.ValueTarget == 40000m));
        }

        // Navigate to next quarter (2027-Q1) and confirm carry-forward from Q4 2026.
        string q1Url = $"{Page}?period=2027-Q1";
        string q1Html = Flat(await ReadAsync(browser, q1Url));
        Assert.Contains("Confirm carry forward from Q4 2026", q1Html);
        List<(string, string)> carryValues =
        [
            ("Period", "2027-Q1"),
            ("Everywhere", "false")
        ];
        foreach (string id in ordered)
            carryValues.Add(("CarryForwardRepIds", id));

        using HttpResponseMessage carriedResponse = await PostAsync(
            browser, $"{q1Url}&handler=CarryForward", await ReadAsync(browser, q1Url), [.. carryValues]);
        Assert.Equal(HttpStatusCode.Redirect, carriedResponse.StatusCode);
        string carriedHtml = Flat(await ReadAsync(browser, carriedResponse.Headers.Location!.OriginalString));
        Assert.Contains("Carried forward targets for 1 rep from Q4 2026 to Q1 2027.", carriedHtml);
        Assert.Contains($"{40000m:C}", carriedHtml);

        // Monthly period works cleanly too.
        string octHtml = Flat(await ReadAsync(browser, $"{Page}?period=2026-10"));
        Assert.Contains("<h2>October 2026</h2>", octHtml);
    }

    [Fact]
    public async Task Should_RejectZeroAndInvalidValues_AndPreserveTypedInput()
    {
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        rep.Name = "Validation Rep";
        StaffSite.Account manager = site.CreateAccount([StaffRoles.Manager]);
        using HttpClient browser = site.Browser(manager), api = site.Api(manager);

        int county = await ReadCountyAsync(shop);
        await AssertStatusAsync(HttpStatusCode.OK, api.PutAsJsonAsync("/api/v1/staff/manager/area", new
        {
            places = new[] { new { level = "County", id = county } }
        }));

        string url = $"{Page}?period=2026-Q4";
        string formPage = await ReadAsync(browser, url);
        (string, string)[] invalid =
        [
            ("Period", "2026-Q4"),
            ("Everywhere", "false"),
            ("Rows[0].RepId", rep.Subject),
            ("Rows[0].Value", "0"),
            ("Rows[0].Units", "-5")
        ];

        string html = Flat(await PostPageAsync(browser, url, formPage, invalid));
        Assert.Contains("Enter an amount above zero", html);
        Assert.Contains("Enter a quantity above zero", html);
        Assert.Contains(@"aria-invalid=""true""", html);
        Assert.Contains(@"value=""0""", html);
        Assert.Contains(@"value=""-5""", html);
    }

    [Fact]
    public async Task Should_RefuseNonManagersAndInvalidPeriods()
    {
        StaffSite.Account manager = site.CreateAccount([StaffRoles.Manager]);
        using HttpClient managerApi = site.Api(manager), managerBrowser = site.Browser(manager);
        await AssertStatusAsync(HttpStatusCode.BadRequest, managerApi.GetAsync($"{Endpoint}?period=2026-Q9"));
        await AssertStatusAsync(HttpStatusCode.NotFound, managerBrowser.GetAsync($"{Page}?period=2026-Q9"));

        foreach (string role in new[] { StaffRoles.Rep, StaffRoles.HeadOffice })
        {
            StaffSite.Account other = site.CreateAccount([role]);
            using HttpClient api = site.Api(other), browser = site.Browser(other);
            await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(Endpoint));
            await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(Page));
        }
    }

    private static Task<List<string>> ReadRepIdsOrderAsync(string html)
    {
        List<string> ids =
        [
            .. RepTargetFieldPattern().Matches(html)
                .Select(m => m.Groups[1].Value)
        ];
        return Task.FromResult(ids);
    }

    private async Task<int> ReadCountyAsync(int shop)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Locations
            .Where(l => l.Id == shop)
            .Select(l => l.Town.CountyId)
            .SingleAsync();
    }
}
