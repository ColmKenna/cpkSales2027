using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

/// <summary>The Low Stock Thresholds that Head Office gives one Location, and what its rep sees of them.</summary>
public sealed class LocationThresholdTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_DecideTheRepsHint_When_HeadOfficeSetsAndRemovesOne()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = (await site.AddProductsAsync("Local balm"))[0];
        await AddProfileAsync(location, "Local pharmacy", product, 6m);
        string page = await PageOfAsync(location), form = $"{page}/thresholds/{product}";
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient tablet = site.Api(rep);

        // It is found by name, and is on the list already because of the Location Profile.
        Assert.Equal(2, Regex.Count(await ReadAsync(browser, $"{page}?find=local+balm"), $@"href=""{form}"""));
        AssertListed(await ReadAsync(browser, page), "Local balm", "6", "Local pharmacy");
        string html = await ReadAsync(browser, form);
        Assert.Contains("<dd>6 (from Local pharmacy)</dd>", html);
        Assert.DoesNotContain("Follow the Location Profiles again", html);

        Assert.Equal(page, await RedirectAsync(
            PostAsync(browser, form, html, [.. Seen(html), ("Threshold", "2")])));
        string saved = await ReadAsync(browser, page);
        Assert.Contains("The Low Stock Threshold for Local balm here is 2.", saved);
        AssertListed(saved, "Local balm", "2", "This Location");
        Assert.Equal(2m, await ReadLevelAsync());

        html = await ReadAsync(browser, form);
        Assert.Contains(@"name=""Threshold"" value=""2""", html);
        Assert.Contains("<dd>6 (from Local pharmacy)</dd>", html);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, $"{form}?handler=Remove", html, [.. Seen(html), ("Threshold", "2")]));
        saved = await ReadAsync(browser, page);
        Assert.Contains("Local balm follows the Location Profiles again: 6 (from Local pharmacy).", saved);
        AssertListed(saved, "Local balm", "6", "Local pharmacy");
        Assert.Equal(6m, await ReadLevelAsync());

        async Task<decimal> ReadLevelAsync() => Assert.Single((await tablet.GetFromJsonAsync<Level[]>(
            $"/api/v1/staff/rep/locations/{location}/low-stock-levels?id={product}"))!).Value;
    }

    [Fact]
    public async Task Should_KeepInputAndExplain_When_TheFormIsRefused()
    {
        (_, int location) = await site.AddRepAsync();
        Guid product = (await site.AddProductsAsync("Refused balm"))[0];
        string page = await PageOfAsync(location), form = $"{page}/thresholds/{product}";
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        Assert.Contains("No thresholds yet. Find a product to set one for this Location.", await ReadAsync(browser, page));
        string first = await ReadAsync(browser, form);
        Assert.Contains("<dd>Not set</dd>", first);

        foreach (string wrong in new[] { "", "0", "2.5", "-1", "many" })
        {
            string refused = await PostPageAsync(browser, form, first, [.. Seen(first), ("Threshold", wrong)]);
            Assert.Contains("Enter a whole number from 1 to 99999.", refused);
            if (wrong.Length > 0)
                Assert.Contains($@"name=""Threshold"" value=""{wrong}""", refused);
        }

        await AssertStatusAsync(HttpStatusCode.Redirect,
            PostAsync(browser, form, first, [.. Seen(first), ("Threshold", "4")]));

        // The form was opened before that. A mistake in between doesn't make the reader have seen the 4.
        string typo = await PostPageAsync(browser, form, first, [.. Seen(first), ("Threshold", "many")]);
        string late = await PostPageAsync(browser, form, typo, [.. Seen(typo), ("Threshold", "9")]);
        Assert.Contains("Someone else changed this threshold while you had the page open, so nothing was saved. " +
            "For this Location it is now: 4.", late);
        Assert.Contains(@"name=""Threshold"" value=""9""", late);
        AssertListed(await ReadAsync(browser, page), "Refused balm", "4", "This Location");

        // Now they have.
        await AssertStatusAsync(HttpStatusCode.Redirect,
            PostAsync(browser, form, late, [.. Seen(late), ("Threshold", "9")]));
        AssertListed(await ReadAsync(browser, page), "Refused balm", "9", "This Location");
    }

    [Fact]
    public async Task Should_AskForItAgain_When_TheProductChangedUnit()
    {
        (_, int location) = await site.AddRepAsync();
        Guid product = (await site.AddProductsAsync("Loose local tea"))[0];
        string page = await PageOfAsync(location), form = $"{page}/thresholds/{product}";
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string html = await ReadAsync(browser, form);
        await AssertStatusAsync(HttpStatusCode.Redirect,
            PostAsync(browser, form, html, [.. Seen(html), ("Threshold", "4")]));
        string open = await ReadAsync(browser, form);
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().CatalogItems
                .Where(item => item.Id == product)
                .ExecuteUpdateAsync(item => item.SetProperty(i => i.Unit, UnitOfMeasure.Kilogram));

        AssertListed(await ReadAsync(browser, page), "Loose local tea", "Not set",
            "Its own, 4, is not in use: the product's unit has changed, so set it again");
        string late = await PostPageAsync(browser, form, open, [.. Seen(open), ("Threshold", "5")]);
        Assert.Contains("Someone else changed the unit of this product", late);
        Assert.Contains("Low Stock Threshold (kg)", late);
        await AssertStatusAsync(HttpStatusCode.Redirect,
            PostAsync(browser, form, late, [.. Seen(late), ("Threshold", "2.5")]));
        AssertListed(await ReadAsync(browser, page), "Loose local tea", "2.5 kg", "This Location");
    }

    [Theory]
    [InlineData(StaffRoles.Rep)]
    [InlineData(StaffRoles.Manager)]
    [InlineData("SysAdmin")]
    public async Task Should_RefuseEveryRequest_When_CallerIsNotHeadOffice(string role)
    {
        StaffSite.Account account = site.CreateAccount([role]);
        using HttpClient browser = site.Browser(account), api = site.Api(account);
        string threshold = $"/head-office/customers/1/locations/1/thresholds/{Guid.NewGuid()}";

        await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(threshold));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync($"/api/v1/staff{threshold}"));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PutAsJsonAsync($"/api/v1/staff{threshold}", new { }));
    }

    [Fact]
    public async Task Should_RefuseInvalidValues_When_CallingTheApiDirectly()
    {
        (_, int location) = await site.AddRepAsync();
        Guid product = (await site.AddProductsAsync("Direct local soap"))[0];
        string page = await PageOfAsync(location), thresholds = $"/api/v1/staff{page}/thresholds";
        StaffSite.Account account = site.CreateAccount([StaffRoles.HeadOffice]);
        using HttpClient api = site.Api(account), browser = site.Browser(account);

        foreach (decimal threshold in new[] { 0m, -1m, 1.5m, 100_000m })
            await AssertStatusAsync(HttpStatusCode.BadRequest,
                api.PutAsJsonAsync($"{thresholds}/{product}", new { threshold, unit = "Each" }));
        await AssertStatusAsync(HttpStatusCode.PreconditionFailed,
            api.PutAsJsonAsync($"{thresholds}/{product}", new { threshold = 1.5m, unit = "Kilogram" }));
        await AssertStatusAsync(HttpStatusCode.Conflict, api.PutAsJsonAsync($"{thresholds}/{product}",
            new { threshold = 1, unit = "Each", replaces = new { threshold = 2, unit = "Each" } }));
        await AssertStatusAsync(HttpStatusCode.NotFound,
            api.PutAsJsonAsync($"{thresholds}/{Guid.NewGuid()}", new { threshold = 1, unit = "Each" }));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{page}/thresholds/{Guid.NewGuid()}"));
    }

    private sealed record Level([property: System.Text.Json.Serialization.JsonPropertyName("level")] decimal Value);

    /// <summary>What the form sends besides the threshold: its unit, and the one that the reader saw.</summary>
    private static (string, string)[] Seen(string html) =>
    [
        .. Regex.Matches(html, @"name=""(Unit|SeenThreshold|SeenUnit)""(?: value=""([^""]*)"")?")
            .Select(field => (field.Groups[1].Value, field.Groups[2].Value))
    ];

    private static void AssertListed(string html, string product, string threshold, string source) =>
        Assert.Matches(
            $@"{product}</a></td>\s*<td[^>]*>[^<]+</td>\s*<td>{Regex.Escape(threshold)}</td>\s*<td[^>]*>{Regex.Escape(source)}</td>",
            WebUtility.HtmlDecode(html));

    private async Task<string> PageOfAsync(int location)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        int customer = await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Locations
            .Where(l => l.Id == location)
            .Select(l => l.CustomerId)
            .SingleAsync();
        return $"/head-office/customers/{customer}/locations/{location}";
    }

    private async Task AddProfileAsync(int location, string name, Guid product, decimal threshold)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        var profiles = new LocationProfileStore(db);
        int profile = (await profiles.AddAsync(name))!.Id;
        await profiles.SetThresholdAsync(profile, product, threshold, UnitOfMeasure.Each, new LocationProfileImpact(0, 0));
        db.LocationProfileLinks.Add(new LocationProfileLink { LocationId = location, ProfileId = profile });
        await db.SaveChangesAsync();
    }
}
