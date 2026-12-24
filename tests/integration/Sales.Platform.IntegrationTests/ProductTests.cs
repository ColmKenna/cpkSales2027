using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class ProductTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Categories = "/api/v1/staff/head-office/categories";

    [Fact]
    public async Task Should_ShowProductInItsCategoryAndTheLiveCatalogue_When_HeadOfficeAddsIt()
    {
        int category = await AddCategoryAsync("Suncare");
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string categoryPage = $"/head-office/categories/{category}";
        string addPage = AddProductLink().Match(await browser.GetStringAsync(categoryPage)).Groups[1].Value;
        string form = await browser.GetStringAsync(addPage);
        Assert.Contains("<h1>Add a product to Suncare</h1>", form);

        using HttpResponseMessage added = await PostProductAsync(
            browser, form, " sun-200 ", " SPF30 Sun Lotion 200ml ", "12.00");

        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        Assert.Equal(categoryPage, added.Headers.Location!.OriginalString);
        string html = await ReadAsync(browser, categoryPage);
        Assert.Contains("Added SPF30 Sun Lotion 200ml (SUN-200).", html);
        Assert.Contains("<p>1 product beneath · 1 here</p>", html);
        foreach (string cell in new[] { ">SUN-200</a></td>", ">SPF30 Sun Lotion 200ml</td>", $">{12m:C}</td>" })
            Assert.Contains(cell, html);

        using HttpClient anyone = site.Api();
        CatalogItemSummary[]? live = await anyone.GetFromJsonAsync<CatalogItemSummary[]>("/api/v1/catalog/items?limit=200");
        CatalogItemSummary product = Assert.Single(live!, item => item.Sku == "SUN-200");
        Assert.Equal(("SPF30 Sun Lotion 200ml", 12m), (product.Name, product.UnitPrice));
    }

    [Fact]
    public async Task Should_KeepInputAndExplain_When_CodeIsTakenInAnotherCategory()
    {
        int first = await AddCategoryAsync("First");
        int second = await AddCategoryAsync("Second");
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpResponseMessage added = await PostProductAsync(
            browser, await browser.GetStringAsync(AddPage(first)), "TAKEN-1", "Original", "5");
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);

        using HttpResponseMessage duplicate = await PostProductAsync(
            browser, await browser.GetStringAsync(AddPage(second)), "taken-1", "Copy", "7.50");

        Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
        string html = await duplicate.Content.ReadAsStringAsync();
        Assert.Contains("Another product already has this code.", html);
        Assert.Contains("<h1>Add a product to Second</h1>", html);
        foreach (string value in new[] { "taken-1", "Copy", "7.50" })
            Assert.Contains($@"value=""{value}""", html);
        Assert.Equal("Original", (await FindProductAsync("TAKEN-1"))!.Name);
    }

    [Theory]
    [InlineData("", "Name", "1", "Enter a code.")]
    [InlineData("BAD-1", " ", "1", "Enter a name.")]
    [InlineData("BAD-1", "Name", "", "Enter a base price.")]
    [InlineData("BAD-1", "Name", "0", "Enter a price above zero")]
    [InlineData("BAD-1", "Name", "-1", "Enter a price above zero")]
    [InlineData("BAD-1", "Name", "1.005", "Enter a price above zero")]
    [InlineData("BAD-1", "Name", "1000000.01", "Enter a price above zero")]
    [InlineData("BAD-1", "Name", "twelve", "is not valid for Base price.")]
    public async Task Should_SaveNothingAndExplain_When_AFieldIsWrong(
        string code, string name, string price, string message)
    {
        int category = await AddCategoryAsync($"Checked {Guid.NewGuid():N}");
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        using HttpResponseMessage refused = await PostProductAsync(
            browser, await browser.GetStringAsync(AddPage(category)), code, name, price);

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains(message, WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync()));
        Assert.Null(await FindProductAsync("BAD-1"));
    }

    [Theory]
    [InlineData(StaffRoles.Rep)]
    [InlineData(StaffRoles.Manager)]
    [InlineData("SysAdmin")]
    public async Task Should_ReturnAndSaveNothing_When_CallerIsNotHeadOffice(string role)
    {
        string secret = $"Hidden {Guid.NewGuid():N}";
        int category = await AddCategoryAsync(secret);
        StaffSite.Account user = site.CreateAccount([role]);
        using HttpClient browser = site.Browser(user);
        using HttpClient api = site.Api(user);

        using HttpResponseMessage page = await browser.GetAsync(AddPage(category));
        Assert.Equal(HttpStatusCode.Forbidden, page.StatusCode);
        Assert.DoesNotContain(secret, await page.Content.ReadAsStringAsync());
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PostAsJsonAsync(
            $"{Categories}/{category}/products", new { sku = "REFUSED-1", name = "Refused", unitPrice = 1m }));
        Assert.Null(await FindProductAsync("REFUSED-1"));
    }

    [Fact]
    public async Task Should_RefuseInvalidRequests_When_CallingTheApiDirectly()
    {
        int category = await AddCategoryAsync("Direct");
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        await AssertStatusAsync(HttpStatusCode.NotFound, api.PostAsJsonAsync(
            $"{Categories}/999999/products", new { sku = "DIRECT-1", name = "Item", unitPrice = 1m }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(
            $"{Categories}/{category}/products", new { sku = "DIRECT-1", name = "Item", unitPrice = 1.005m }));
        Assert.Null(await FindProductAsync("DIRECT-1"));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync(AddPage(999999)));
    }

    [GeneratedRegex(@"href=""([^""]+/products/new)"">Add product</a>")]
    private static partial Regex AddProductLink();

    [GeneratedRegex(@"<form method=""post""[^>]*action=""([^""]+/products/new)""")]
    private static partial Regex AddProductForm();

    [GeneratedRegex(@"<input name=""__Invariant"" type=""hidden"" value=""BasePrice"" />")]
    private static partial Regex InvariantPrice();

    private static string AddPage(int category) => $"/head-office/categories/{category}/products/new";

    /// <summary>Sends the form on the page, with the field that says the price does not follow the site's culture.</summary>
    private static Task<HttpResponseMessage> PostProductAsync(
        HttpClient browser, string html, string code, string name, string price)
    {
        Assert.Matches(InvariantPrice(), html);
        return PostAsync(
            browser, AddProductForm().Match(html).Groups[1].Value, html,
            ("Code", code), ("Name", name), ("BasePrice", price), ("__Invariant", "BasePrice"));
    }

    private async Task<int> AddCategoryAsync(string name)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<CategoryStore>().AddAsync(name, null)).Category!.Id;
    }

    private async Task<CatalogItem?> FindProductAsync(string sku)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().CatalogItems.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Sku == sku);
    }
}
