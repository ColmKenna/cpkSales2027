using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Web.Services;

namespace Sales.Platform.IntegrationTests;

public sealed partial class CustomerDirectoryTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Customers = "/api/v1/staff/head-office/customers";
    private const string Towns = "/api/v1/staff/head-office/geography/towns";

    [Fact]
    public async Task Should_CreateCustomerWithLocation_When_FollowingHeadOfficeForms()
    {
        await AddTownsAsync("Leinster", "Rathdrum", "Wicklow");
        StaffSite.Account user = site.CreateAccount([StaffRoles.HeadOffice]);
        using HttpClient browser = site.Browser(user);
        Assert.Contains(@"href=""/head-office/customers""", await browser.GetStringAsync("/head-office/worklist"));

        string customers = await browser.GetStringAsync("/head-office/customers");
        using HttpResponseMessage created = await PostAsync(
            browser, "/head-office/customers", customers, ("Name", " Murphy Group "));
        Assert.Equal(HttpStatusCode.Redirect, created.StatusCode);
        string customerPage = created.Headers.Location!.OriginalString;
        string empty = await ReadAsync(browser, customerPage);
        Assert.Contains("<h1>Murphy Group</h1>", empty);
        Assert.Contains("Added Murphy Group. Now add its locations.", empty);
        Assert.Contains("No locations yet.", empty);

        string search = await browser.GetStringAsync($"{customerPage}?town=rathd");
        using HttpResponseMessage added = await PostAsync(
            browser, LocationFormAction(search), search,
            ("TownId", OptionValue(search, "Rathdrum, Wicklow, Leinster")), ("Name", "Murphy's Pharmacy"));
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        Assert.Equal(customerPage, added.Headers.Location!.OriginalString);
        string saved = await ReadAsync(browser, customerPage);
        Assert.Contains("Added Murphy's Pharmacy in Rathdrum, Wicklow.", saved);
        foreach (string cell in new[] { "Murphy's Pharmacy", "Rathdrum", "Wicklow", "Leinster" })
            Assert.Contains($@"<td class=""cell-wrap"">{cell}</td>", saved);
        Assert.Contains($@"href=""{customerPage}""", await browser.GetStringAsync("/head-office/customers"));

        using HttpClient api = site.Api(user);
        CustomerDetailsDto? details = await api.GetFromJsonAsync<CustomerDetailsDto>(
            $"{Customers}/{customerPage.Split('/')[^1]}");
        LocationDto location = Assert.Single(details!.Locations);
        Assert.Equal(("Rathdrum", "Wicklow", "Leinster"), (location.Town.Name, location.Town.County, location.Town.Region));
    }

    [Fact]
    public async Task Should_KeepInputAndExplain_When_NameIsTakenOrTownIsNotChosen()
    {
        await AddTownsAsync("Munster", "Newtown", "Cork", "Kerry");
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string customers = await browser.GetStringAsync("/head-office/customers");
        using HttpResponseMessage created = await PostAsync(
            browser, "/head-office/customers", customers, ("Name", "Byrne Group"));
        using HttpResponseMessage duplicate = await PostAsync(
            browser, "/head-office/customers", customers, ("Name", "BYRNE GROUP"));
        string duplicateHtml = await duplicate.Content.ReadAsStringAsync();
        Assert.Contains("A customer with this name already exists.", duplicateHtml);
        Assert.Contains(@"value=""BYRNE GROUP""", duplicateHtml);

        string customerPage = created.Headers.Location!.OriginalString;
        string search = await browser.GetStringAsync($"{customerPage}?town=Newtown");
        Assert.Contains("Choose from 2 towns", search);
        string action = LocationFormAction(search);
        string kerry = OptionValue(search, "Newtown, Kerry, Munster");
        using HttpResponseMessage noTown = await PostAsync(browser, action, search, ("TownId", ""), ("Name", "Byrne's"));
        string noTownHtml = WebUtility.HtmlDecode(await noTown.Content.ReadAsStringAsync());
        Assert.Contains("Choose a town.", noTownHtml);
        Assert.Contains(@"value=""Byrne's""", noTownHtml);

        using HttpResponseMessage first = await PostAsync(browser, action, search, ("TownId", kerry), ("Name", "Byrne's"));
        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        using HttpResponseMessage again = await PostAsync(browser, action, search, ("TownId", kerry), ("Name", "BYRNE'S"));
        string againHtml = await again.Content.ReadAsStringAsync();
        Assert.Contains("already has a location with this name in the town.", againHtml);
        Assert.Matches($@"<option[^>]*selected=""selected""[^>]*value=""{kerry}""|<option[^>]*value=""{kerry}""[^>]*selected", againHtml);
    }

    [Fact]
    public async Task Should_PointToGeography_When_NoTownMatches()
    {
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        int customerId = await AddCustomerAsync("Nolan Group");

        string html = await browser.GetStringAsync($"/head-office/customers/{customerId}?town=Atlantis");

        Assert.Contains("No town starts with", html);
        Assert.Contains(@"<a href=""/head-office/geography"">add the town</a>", html);
        Assert.DoesNotContain("Location name", html);
        using HttpResponseMessage unknown = await browser.GetAsync("/head-office/customers/999999");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Theory]
    [InlineData(StaffRoles.Rep)]
    [InlineData(StaffRoles.Manager)]
    [InlineData("SysAdmin")]
    public async Task Should_ReturnAndSaveNothing_When_CallerIsNotHeadOffice(string role)
    {
        string secret = $"Hidden {Guid.NewGuid():N}";
        int customerId = await AddCustomerAsync(secret);
        StaffSite.Account user = site.CreateAccount([role]);
        using HttpClient browser = site.Browser(user);
        using HttpClient api = site.Api(user);

        foreach (string page in new[] { "/head-office/customers", $"/head-office/customers/{customerId}" })
        {
            using HttpResponseMessage response = await browser.GetAsync(page);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.DoesNotContain(secret, await response.Content.ReadAsStringAsync());
        }

        foreach (string path in new[] { Customers, $"{Customers}/{customerId}", $"{Towns}?startsWith=a" })
        {
            using HttpResponseMessage response = await api.GetAsync(path);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        string refusedName = $"Refused {Guid.NewGuid():N}";
        using HttpResponseMessage customer = await api.PostAsJsonAsync(Customers, new { name = refusedName });
        using HttpResponseMessage location = await api.PostAsJsonAsync(
            $"{Customers}/{customerId}/locations", new { name = refusedName, townId = 1 });
        Assert.Equal(HttpStatusCode.Forbidden, customer.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, location.StatusCode);
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        Assert.False(await db.Customers.AnyAsync(c => c.Name == refusedName));
        Assert.False(await db.Locations.AnyAsync(l => l.Name == refusedName));
    }

    [Fact]
    public async Task Should_RefuseInvalidRequests_When_CallingTheApiDirectly()
    {
        int customerId = await AddCustomerAsync("Direct Group");
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        string tooLong = new('a', CustomerDirectory.MaxNameLength + 1);

        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(Customers, new { name = " " }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(Customers, new { name = tooLong }));
        await AssertStatusAsync(HttpStatusCode.Conflict, api.PostAsJsonAsync(Customers, new { name = "direct group" }));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            api.PostAsJsonAsync($"{Customers}/{customerId}/locations", new { name = "Shop", townId = 999999 }));
        await AssertStatusAsync(HttpStatusCode.NotFound,
            api.PostAsJsonAsync($"{Customers}/999999/locations", new { name = "Shop", townId = 1 }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.GetAsync($"{Customers}?after={tooLong}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.GetAsync($"{Customers}/{customerId}?after=999999"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.GetAsync(Towns));
    }

    [Fact]
    public async Task Should_KeepTheCustomerAndShowTheRest_When_FollowingLocationPages()
    {
        int customerId = await AddCustomerAsync("Paging Group");
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            var region = new Region { Name = "Ulster", NormalizedName = "ULSTER" };
            var county = new County { RegionId = 0, Region = region, Name = "Cavan", NormalizedName = "CAVAN" };
            var town = new Town { CountyId = 0, County = county, Name = "Cavan", NormalizedName = "CAVAN" };
            db.Towns.Add(town);
            await db.SaveChangesAsync();
            db.Locations.AddRange(Enumerable.Range(1, 51).Reverse().Select(index => new Location
            {
                CustomerId = customerId,
                TownId = town.Id,
                Name = $"Shop {index:D2}",
                NormalizedName = $"SHOP {index:D2}"
            }));
            await db.SaveChangesAsync();
        }

        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string first = await browser.GetStringAsync($"/head-office/customers/{customerId}");
        Assert.Contains("Shop 50", first);
        Assert.DoesNotContain("Shop 51", first);
        string next = NextPageLink().Match(first).Groups[1].Value;
        Assert.NotEmpty(next);

        string last = await browser.GetStringAsync(WebUtility.HtmlDecode(next));
        Assert.Contains("<h1>Paging Group</h1>", last);
        Assert.Contains("Shop 51", last);
        Assert.DoesNotContain("Shop 50", last);
        Assert.DoesNotContain("Next page", last);
    }

    [GeneratedRegex(@"href=""([^""]+)"">Next page</a>")]
    private static partial Regex NextPageLink();

    [GeneratedRegex(@"<form method=""post""[^>]*action=""(/head-office/customers/[^""]*)""")]
    private static partial Regex LocationForm();

    [GeneratedRegex(@"<option[^>]*value=""(\d+)""[^>]*>([^<]*)</option>")]
    private static partial Regex TownOption();

    [GeneratedRegex(@"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""")]
    private static partial Regex AntiforgeryToken();

    private static string LocationFormAction(string html)
    {
        string action = LocationForm().Match(html).Groups[1].Value;
        Assert.NotEmpty(action);
        return WebUtility.HtmlDecode(action);
    }

    private static string OptionValue(string html, string text) =>
        Assert.Single(TownOption().Matches(html), option => option.Groups[2].Value == text).Groups[1].Value;

    // Apostrophes are encoded in the page, so compare what the reader sees.
    private static async Task<string> ReadAsync(HttpClient browser, string path) =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(path));

    private static async Task<HttpResponseMessage> PostAsync(
        HttpClient browser, string action, string html, params (string Name, string Value)[] fields)
    {
        string token = AntiforgeryToken().Match(html).Groups[1].Value;
        Assert.NotEmpty(token);
        using var form = new FormUrlEncodedContent(fields
            .Append(("__RequestVerificationToken", token))
            .Select(field => KeyValuePair.Create(field.Item1, field.Item2)));
        return await browser.PostAsync(action, form);
    }

    private static async Task AssertStatusAsync(HttpStatusCode expected, Task<HttpResponseMessage> request)
    {
        using HttpResponseMessage response = await request;
        Assert.Equal(expected, response.StatusCode);
    }

    private async Task<int> AddCustomerAsync(string name)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        CustomerSummary? customer = await scope.ServiceProvider.GetRequiredService<CustomerStore>().AddAsync(name);
        return customer!.Id;
    }

    /// <summary>Adds a town with the same name to each county.</summary>
    private async Task AddTownsAsync(string region, string town, params string[] counties)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        GeographyStore geography = scope.ServiceProvider.GetRequiredService<GeographyStore>();
        int regionId = (await geography.AddAsync(region, null, null)).Place!.Id;
        foreach (string county in counties)
        {
            int countyId = (await geography.AddAsync(county, regionId, null)).Place!.Id;
            await geography.AddAsync(town, regionId, countyId);
        }
    }
}
