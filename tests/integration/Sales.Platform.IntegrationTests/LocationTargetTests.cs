using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class LocationTargetTests(StaffSite site) : IClassFixture<StaffSite>
{
    [GeneratedRegex(@"name=""Rows\[\d+\]\.LocationId"" value=""(\d+)""")]
    private static partial Regex LocationTargetFieldPattern();

    private const string ListPage = "/manager/targets/locations";
    private const string Endpoint = "/api/v1/staff/manager/targets/locations";

    [Fact]
    public async Task Should_ShowChainRollUpForTwelveBranches_WithoutCustomerAggregation()
    {
        (int headOfficeId, int[] branchIds, int airportId, int prospectLocId, int countyId) = await SeedChainAsync();
        StaffSite.Account manager = site.CreateAccount([StaffRoles.Manager]);
        using HttpClient browser = site.Browser(manager), api = site.Api(manager);

        await AssertStatusAsync(HttpStatusCode.OK, api.PutAsJsonAsync("/api/v1/staff/manager/area", new
        {
            places = new[] { new { level = "County", id = countyId } }
        }));

        // Linked from Rep targets and Range targets tabs.
        string repTargets = await ReadAsync(browser, "/manager/targets?period=2027-Q2");
        Assert.Contains($@"href=""{ListPage}?period=2027-Q2""", repTargets);

        // Give unrelated Hickey's Airport €50,000 via API first.
        await AssertStatusAsync(HttpStatusCode.OK, api.PutAsJsonAsync($"{Endpoint}/{airportId}", new
        {
            period = "2027-Q2",
            targets = new[] { new { locationId = airportId, valueTarget = 50000m, unitsTarget = (decimal?)null } }
        }));

        // Open Hickey's Head Office on M-12 and set €10,000 on all 12 branches on one screen.
        string hoUrl = $"{ListPage}/{headOfficeId}?period=2027-Q2";
        string hoHtml = Flat(await ReadAsync(browser, hoUrl));
        Assert.Contains("Chain Roll-up", hoHtml);
        Assert.Contains("Unrelated Locations of Hickey's", hoHtml);

        string invalid = await PostPageAsync(browser, hoUrl, await ReadAsync(browser, hoUrl),
            ("Period", "2027-Q2"), ("Rows[0].LocationId", headOfficeId.ToString()),
            ("Rows[0].IsBranch", "false"), ("Rows[0].Units", "-1"));
        Assert.Contains("<details open=", invalid);
        Assert.Contains("Check the highlighted own shop targets.", invalid);
        Assert.Contains("aria-invalid=\"true\"", invalid);

        List<int> orderedIds = ReadLocationIdsOrder(hoHtml);
        Assert.Equal(13, orderedIds.Count); // 12 branches + own shop target
        List<(string, string)> form =
        [
            ("Period", "2027-Q2"),
            ("Everywhere", "false")
        ];
        for (int i = 0; i < orderedIds.Count; i++)
        {
            int id = orderedIds[i];
            bool isBranch = branchIds.Contains(id);
            form.Add(($"Rows[{i}].LocationId", id.ToString()));
            form.Add(($"Rows[{i}].IsBranch", isBranch ? "true" : "false"));
            form.Add(($"Rows[{i}].Value", isBranch ? "10000" : ""));
            form.Add(($"Rows[{i}].Units", ""));
        }

        using HttpResponseMessage savedResponse = await PostAsync(
            browser, hoUrl, await ReadAsync(browser, hoUrl), [.. form]);
        Assert.Equal(HttpStatusCode.Redirect, savedResponse.StatusCode);
        string savedHtml = Flat(await ReadAsync(browser, savedResponse.Headers.Location!.OriginalString));
        Assert.Contains($"{120000m:C}", savedHtml);
        Assert.Contains("12 of 12", savedHtml);
        Assert.DoesNotContain($"{170000m:C}", savedHtml); // Airport MUST NOT be aggregated!

        // List shows Head Office Chain Roll-up and Airport separately, and never shows Prospect.
        string listHtml = Flat(await ReadAsync(browser, $"{ListPage}?period=2027-Q2&search=Hickey"));
        Assert.Contains($"Chain Roll-up: {120000m:C}", listHtml);
        Assert.Contains($"{50000m:C}", listHtml);
        Assert.DoesNotContain("Prospect Pharmacy", listHtml);

        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{ListPage}/{prospectLocId}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.GetAsync($"{Endpoint}/{prospectLocId}"));

        // Carry forward all 12 branches from Q2 2027 to Q3 2027.
        string q3Url = $"{ListPage}/{headOfficeId}?period=2027-Q3";
        string q3Html = await ReadAsync(browser, q3Url);
        using HttpResponseMessage carriedResponse = await PostAsync(
            browser, $"{q3Url}&handler=CarryForward", q3Html,
            ("Period", "2027-Q3"), ("Everywhere", "false"));
        Assert.Equal(HttpStatusCode.Redirect, carriedResponse.StatusCode);
        string carriedHtml = Flat(await ReadAsync(browser, carriedResponse.Headers.Location!.OriginalString));
        Assert.Contains("Carried forward 12 Location targets from Q2 2027 to Q3 2027.", carriedHtml);
        Assert.Contains($"{120000m:C}", carriedHtml);
    }

    [Fact]
    public async Task Should_RejectZeroAndNonManagers()
    {
        (_, _, int airportId, _, _) = await SeedChainAsync();
        StaffSite.Account manager = site.CreateAccount([StaffRoles.Manager]);
        using HttpClient browser = site.Browser(manager);

        string url = $"{ListPage}/{airportId}?period=2027-Q2";
        string html = Flat(await PostPageAsync(browser, url, await ReadAsync(browser, url),
            ("Period", "2027-Q2"),
            ("Everywhere", "false"),
            ("Rows[0].LocationId", airportId.ToString()),
            ("Rows[0].IsBranch", "false"),
            ("Rows[0].Value", "0"),
            ("Rows[0].Units", "-3")));
        Assert.Contains("Enter an amount above zero", html);
        Assert.Contains("Enter a quantity above zero", html);
        Assert.Contains(@"aria-invalid=""true""", html);

        foreach (string role in new[] { StaffRoles.Rep, StaffRoles.HeadOffice })
        {
            StaffSite.Account other = site.CreateAccount([role]);
            using HttpClient api = site.Api(other), otherBrowser = site.Browser(other);
            await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(Endpoint));
            await AssertStatusAsync(HttpStatusCode.Forbidden, otherBrowser.GetAsync(ListPage));
        }
    }

    private static List<int> ReadLocationIdsOrder(string html) =>
    [
        .. LocationTargetFieldPattern().Matches(html)
            .Select(m => int.Parse(m.Groups[1].Value))
    ];

    private async Task<(int HeadOffice, int[] Branches, int Airport, int ProspectLocation, int County)> SeedChainAsync()
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..6];
        var region = new Region { Name = $"ChainRegion {suffix}", NormalizedName = $"CHAINREGION {suffix}" };
        db.Regions.Add(region);
        await db.SaveChangesAsync();
        var county = new County
        {
            RegionId = region.Id, Name = $"ChainCounty {suffix}", NormalizedName = $"CHAINCOUNTY {suffix}"
        };
        db.Counties.Add(county);
        await db.SaveChangesAsync();
        var town = new Town
        {
            CountyId = county.Id, Name = $"ChainTown {suffix}", NormalizedName = $"CHAINTOWN {suffix}"
        };
        db.Towns.Add(town);
        var customer = new Customer { Name = "Hickey's", NormalizedName = $"HICKEY'S {suffix}" };
        var prospect = new Customer
        {
            Name = "Hickey Prospect", NormalizedName = $"HICKEY PROSPECT {suffix}", IsProspect = true
        };
        db.Customers.AddRange(customer, prospect);
        await db.SaveChangesAsync();

        var headOffice = new Location
        {
            CustomerId = customer.Id, TownId = town.Id,
            Name = "Hickey's Head Office", NormalizedName = $"HICKEY'S HEAD OFFICE {suffix}"
        };
        var airport = new Location
        {
            CustomerId = customer.Id, TownId = town.Id,
            Name = "Hickey's Airport", NormalizedName = $"HICKEY'S AIRPORT {suffix}"
        };
        var prospectLoc = new Location
        {
            CustomerId = prospect.Id, TownId = town.Id,
            Name = "Prospect Pharmacy", NormalizedName = $"PROSPECT PHARMACY {suffix}"
        };
        db.Locations.AddRange(headOffice, airport, prospectLoc);
        await db.SaveChangesAsync();

        List<Location> branches = [];
        for (int i = 1; i <= 12; i++)
        {
            branches.Add(new Location
            {
                CustomerId = customer.Id,
                TownId = town.Id,
                MasterLocationId = headOffice.Id,
                Name = $"Hickey's Branch {i:D2}",
                NormalizedName = $"HICKEY'S BRANCH {i:D2} {suffix}"
            });
        }

        db.Locations.AddRange(branches);
        await db.SaveChangesAsync();

        return (headOffice.Id, [.. branches.Select(b => b.Id)], airport.Id, prospectLoc.Id, county.Id);
    }
}
