using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class RepRangeTargetTests(StaffSite site) : IClassFixture<StaffSite>
{
    [GeneratedRegex(@"name=""Rows\[\d+\]\.RepId"" value=""([^""]+)""")]
    private static partial Regex RepTargetFieldPattern();

    private const string Page = "/manager/targets/ranges";
    private const string Endpoint = "/api/v1/staff/manager/targets/ranges";

    [Fact]
    public async Task Should_SetSummerRangeForFourOfSixReps_AndKeepTwoBlank()
    {
        (int summerId, int autumnId, int archivedId) = await AddRangesAsync();
        (StaffSite.Account rep, int shop)[] created = new (StaffSite.Account, int)[6];
        for (int i = 0; i < 6; i++)
        {
            created[i] = await site.AddRepAsync();
            created[i].rep.Name = $"Range Rep {i + 1}";
        }

        StaffSite.Account manager = site.CreateAccount([StaffRoles.Manager]);
        using HttpClient browser = site.Browser(manager), api = site.Api(manager);

        int[] countyIds = [.. (await ReadCountiesAsync(created.Select(c => c.shop))).Distinct()];
        await AssertStatusAsync(HttpStatusCode.OK, api.PutAsJsonAsync("/api/v1/staff/manager/area", new
        {
            places = countyIds.Select(id => new { level = "County", id }).ToArray()
        }));

        // Linked from Rep targets tab on M-12.
        string repTargetsPage = await ReadAsync(browser, "/manager/targets?period=2027-Q2");
        Assert.Contains($@"href=""{Page}?period=2027-Q2""", repTargetsPage);

        string summerUrl = $"{Page}?rangeId={summerId}&period=2027-Q2";
        string pageHtml = Flat(await ReadAsync(browser, summerUrl));
        Assert.Contains("Summer 2027", pageHtml);
        Assert.Contains("Autumn 2027", pageHtml);

        List<string> ordered = ReadRepIdsOrder(pageHtml);
        Assert.Equal(6, ordered.Count);
        HashSet<string> targeted = [created[0].rep.Subject, created[1].rep.Subject, created[2].rep.Subject, created[3].rep.Subject];
        List<(string, string)> form =
        [
            ("RangeId", summerId.ToString()),
            ("Period", "2027-Q2"),
            ("Everywhere", "false")
        ];
        for (int i = 0; i < ordered.Count; i++)
        {
            string id = ordered[i];
            form.Add(($"Rows[{i}].RepId", id));
            form.Add(($"Rows[{i}].Value", targeted.Contains(id) ? "5000" : ""));
            form.Add(($"Rows[{i}].Units", ""));
        }

        using HttpResponseMessage savedResponse = await PostAsync(
            browser, summerUrl, await ReadAsync(browser, summerUrl), [.. form]);
        Assert.Equal(HttpStatusCode.Redirect, savedResponse.StatusCode);
        string savedHtml = Flat(await ReadAsync(browser, savedResponse.Headers.Location!.OriginalString));
        Assert.Contains("Saved 4 rep targets for Summer 2027 (Q2 2027).", savedHtml);
        Assert.Contains($"{20000m:C}", savedHtml);
        Assert.Contains("4 of 6", savedHtml);
        Assert.Contains("No target", savedHtml);
        Assert.DoesNotContain($"{0m:C}", savedHtml);

        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            Assert.Equal(4, await db.RepRangeTargets.CountAsync(t => t.RangeId == summerId));
            Assert.Equal(0, await db.RepRangeTargets.CountAsync(t => t.RangeId == autumnId));
        }

        // Carry forward Summer 2027 from Q2 2027 to Q3 2027.
        string q3Url = $"{Page}?rangeId={summerId}&period=2027-Q3";
        string q3Html = Flat(await ReadAsync(browser, q3Url));
        Assert.Contains("Confirm carry forward from Q2 2027", q3Html);
        List<(string, string)> carry =
        [
            ("RangeId", summerId.ToString()),
            ("Period", "2027-Q3"),
            ("Everywhere", "false")
        ];
        foreach (string id in ordered)
            carry.Add(("CarryForwardRepIds", id));

        using HttpResponseMessage carriedResponse = await PostAsync(
            browser, $"{q3Url}&handler=CarryForward", await ReadAsync(browser, q3Url), [.. carry]);
        Assert.Equal(HttpStatusCode.Redirect, carriedResponse.StatusCode);
        string carriedHtml = Flat(await ReadAsync(browser, carriedResponse.Headers.Location!.OriginalString));
        Assert.Contains("Carried forward Range targets for 4 reps from Q2 2027 to Q3 2027.", carriedHtml);
        Assert.Contains("4 of 6", carriedHtml);

        // Archived Range is read-only and refuses PUT with 409.
        string archivedHtml = Flat(await ReadAsync(browser, $"{Page}?rangeId={archivedId}&period=2027-Q2"));
        Assert.Contains("This Range is archived, so its targets are read-only.", archivedHtml);
        await AssertStatusAsync(HttpStatusCode.Conflict, api.PutAsJsonAsync($"{Endpoint}/{archivedId}", new
        {
            period = "2027-Q2",
            targets = new[] { new { repId = created[0].rep.Subject, valueTarget = 1000m, unitsTarget = (decimal?)null } }
        }));
    }

    [Fact]
    public async Task Should_RejectZeroValuesUnknownRangesAndNonManagers()
    {
        (int summerId, _, _) = await AddRangesAsync();
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        StaffSite.Account manager = site.CreateAccount([StaffRoles.Manager]);
        using HttpClient managerApi = site.Api(manager), managerBrowser = site.Browser(manager);

        int county = (await ReadCountiesAsync([shop]))[0];
        await AssertStatusAsync(HttpStatusCode.OK, managerApi.PutAsJsonAsync("/api/v1/staff/manager/area", new
        {
            places = new[] { new { level = "County", id = county } }
        }));

        await AssertStatusAsync(HttpStatusCode.NotFound, managerApi.GetAsync($"{Endpoint}?rangeId=999999"));
        await AssertStatusAsync(HttpStatusCode.NotFound, managerBrowser.GetAsync($"{Page}?rangeId=999999"));

        string url = $"{Page}?rangeId={summerId}&period=2027-Q2";
        string invalidHtml = Flat(await PostPageAsync(managerBrowser, url, await ReadAsync(managerBrowser, url),
            ("RangeId", summerId.ToString()),
            ("Period", "2027-Q2"),
            ("Everywhere", "false"),
            ("Rows[0].RepId", rep.Subject),
            ("Rows[0].Value", "0"),
            ("Rows[0].Units", "-2")));
        Assert.Contains("Enter an amount above zero", invalidHtml);
        Assert.Contains("Enter a quantity above zero", invalidHtml);
        Assert.Contains(@"aria-invalid=""true""", invalidHtml);

        foreach (string role in new[] { StaffRoles.Rep, StaffRoles.HeadOffice })
        {
            StaffSite.Account other = site.CreateAccount([role]);
            using HttpClient api = site.Api(other), browser = site.Browser(other);
            await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(Endpoint));
            await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(Page));
        }
    }

    private static List<string> ReadRepIdsOrder(string html) =>
    [
        .. RepTargetFieldPattern().Matches(html)
            .Select(m => m.Groups[1].Value)
    ];

    private async Task<(int Summer, int Autumn, int Archived)> AddRangesAsync()
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..6];
        var summer = new ProductRange { Name = "Summer 2027", NormalizedName = $"SUMMER 2027 {suffix}" };
        var autumn = new ProductRange { Name = "Autumn 2027", NormalizedName = $"AUTUMN 2027 {suffix}" };
        var archived = new ProductRange
        {
            Name = "Old Range", NormalizedName = $"OLD RANGE {suffix}", IsArchived = true
        };
        db.ProductRanges.AddRange(summer, autumn, archived);
        await db.SaveChangesAsync();
        return (summer.Id, autumn.Id, archived.Id);
    }

    private async Task<List<int>> ReadCountiesAsync(IEnumerable<int> shops)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        int[] ids = [.. shops];
        return await db.Locations
            .Where(l => ids.Contains(l.Id))
            .Select(l => l.Town.CountyId)
            .ToListAsync();
    }
}
