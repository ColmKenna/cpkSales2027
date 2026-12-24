using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Orders;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class BasePriceTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Products = "/api/v1/staff/head-office/products";

    [Fact]
    public async Task Should_PriceNewOrdersAtTheNewPriceAndKeepOldOnes_When_HeadOfficeChangesIt()
    {
        (int category, CatalogItemSummary product) = await AddProductAsync("SPF30 Sun Lotion 200ml", 12m);
        using HttpClient customer = site.Api(site.CreateAccount([]));
        OrderSummary before = await PlaceOrderAsync(customer, product);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string categoryPage = await browser.GetStringAsync($"/head-office/categories/{category}");
        string page = Regex.Match(categoryPage, $@"<a href=""([^""]+)"">{product.Sku}</a>").Groups[1].Value;
        string form = await browser.GetStringAsync(page);
        Assert.Contains($@"href=""/head-office/categories/{category}"">", form);

        using HttpResponseMessage saved = await PostPriceAsync(browser, form, "12.50");

        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(page, saved.Headers.Location!.OriginalString);
        string html = await ReadAsync(browser, page);
        Assert.Contains($"The base price is now {12.5m:C}.", html);
        Assert.Contains($"<p>{product.Sku} · Base price {12.5m:C} without tax</p>", html);
        Assert.Equal([$"{12.5m:C}", $"{12m:C}"], PriceCells().Matches(html).Select(match => match.Groups[1].Value));

        OrderSummary after = await PlaceOrderAsync(customer, product);
        Assert.Equal((12.50m, 25m), (after.UnitPrice, after.TotalPrice));
        OrderSummary[]? orders = await customer.GetFromJsonAsync<OrderSummary[]>("/api/v1/orders");
        Assert.Equal([after, before], orders!);
        Assert.Equal((12m, 24m), (before.UnitPrice, before.TotalPrice));
    }

    [Fact]
    public async Task Should_ExplainAndShowTheCurrentPrice_When_SomeoneElseChangedItFirst()
    {
        (_, CatalogItemSummary product) = await AddProductAsync("Contested", 12m);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string stale = await browser.GetStringAsync(PageFor(product));
        using (HttpClient colleague = site.Browser(site.CreateAccount([StaffRoles.HeadOffice])))
        using (HttpResponseMessage first = await PostPriceAsync(
                   colleague, await colleague.GetStringAsync(PageFor(product)), "12.50"))
            Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);

        using HttpResponseMessage refused = await PostPriceAsync(browser, stale, "11");

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        string html = await refused.Content.ReadAsStringAsync();
        Assert.Contains("Someone else changed this price while you had the page open", html);
        Assert.Contains($"Base price {12.5m:C} without tax", WebUtility.HtmlDecode(html));
        Assert.Contains(@"value=""11""", html);
        Assert.Equal([12.50m, 12m], await ReadPricesAsync(product));

        // The page now shows the new price, so sending the form again is a decision made with it in view.
        using HttpResponseMessage again = await PostPriceAsync(browser, html, "11");
        Assert.Equal(HttpStatusCode.Redirect, again.StatusCode);
        Assert.Equal([11m, 12.50m, 12m], await ReadPricesAsync(product));
    }

    [Theory]
    [InlineData("", "Enter a base price.")]
    [InlineData("0", "Enter a price above zero and up to")]
    [InlineData("1.005", "Enter a price above zero and up to")]
    [InlineData("1000000.01", "Enter a price above zero and up to")]
    [InlineData("twelve", "is not valid for Base price.")]
    public async Task Should_SaveNothingAndExplain_When_ThePriceIsWrong(string price, string message)
    {
        (_, CatalogItemSummary product) = await AddProductAsync("Checked", 12m);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        using HttpResponseMessage refused = await PostPriceAsync(
            browser, await browser.GetStringAsync(PageFor(product)), price);

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains(message, WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync()));
        Assert.Equal([12m], await ReadPricesAsync(product));
    }

    [Theory]
    [InlineData(StaffRoles.Rep)]
    [InlineData(StaffRoles.Manager)]
    [InlineData("SysAdmin")]
    public async Task Should_ReturnAndSaveNothing_When_CallerIsNotHeadOffice(string role)
    {
        string secret = $"Hidden {Guid.NewGuid():N}";
        (_, CatalogItemSummary product) = await AddProductAsync(secret, 12m);
        StaffSite.Account user = site.CreateAccount([role]);
        using HttpClient browser = site.Browser(user);
        using HttpClient api = site.Api(user);

        using HttpResponseMessage page = await browser.GetAsync(PageFor(product));
        Assert.Equal(HttpStatusCode.Forbidden, page.StatusCode);
        Assert.DoesNotContain(secret, await page.Content.ReadAsStringAsync());
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync($"{Products}/{product.Id}"));
        await AssertStatusAsync(HttpStatusCode.Forbidden, ChangeAsync(api, product.Id, 1m, 12m));
        await AssertStatusAsync(HttpStatusCode.Forbidden, ScheduleAsync(api, product.Id, 1m, "2099-11-01"));
        await AssertStatusAsync(
            HttpStatusCode.Forbidden, api.DeleteAsync($"{Products}/{product.Id}/scheduled-prices/2099-11-01"));
        Assert.Equal([12m], await ReadPricesAsync(product));
    }

    [Fact]
    public async Task Should_RefuseInvalidRequests_When_CallingTheApiDirectly()
    {
        (_, CatalogItemSummary product) = await AddProductAsync("Direct", 12m);
        StaffSite.Account headOffice = site.CreateAccount([StaffRoles.HeadOffice]);
        using HttpClient api = site.Api(headOffice);
        using HttpClient browser = site.Browser(headOffice);

        await AssertStatusAsync(HttpStatusCode.BadRequest, ChangeAsync(api, product.Id, 1.005m, 12m));
        await AssertStatusAsync(HttpStatusCode.Conflict, ChangeAsync(api, product.Id, 11m, 10m));
        await AssertStatusAsync(HttpStatusCode.NotFound, ChangeAsync(api, Guid.NewGuid(), 11m, 12m));
        await AssertStatusAsync(HttpStatusCode.BadRequest, ScheduleAsync(api, product.Id, 1.005m, "2099-11-01"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, ScheduleAsync(api, product.Id, 11m, "2020-01-01"));
        await AssertStatusAsync(HttpStatusCode.NotFound, ScheduleAsync(api, Guid.NewGuid(), 11m, "2099-11-01"));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"/head-office/products/{Guid.NewGuid()}"));
        Assert.Equal([12m], await ReadPricesAsync(product));
    }

    [Fact]
    public async Task Should_ListAndCancelScheduledPrices_When_HeadOfficeSchedulesThem()
    {
        (_, CatalogItemSummary product) = await AddProductAsync("Planned", 12m);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string form = await browser.GetStringAsync(PageFor(product));
        Assert.DoesNotContain("Scheduled prices", form);

        using (HttpResponseMessage saved = await PostPriceAsync(browser, form, "13", "2099-11-01"))
            Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        string html = await ReadAsync(browser, PageFor(product));
        Assert.Contains($"The base price changes to {13m:C} on 1 Nov 2099.", html);
        Assert.Contains($"Base price {12m:C} without tax", html);
        Assert.Contains($@"{13m:C} from <time datetime=""2099-11-01"">1 Nov 2099</time>", html);
        Assert.Equal([$"{12m:C}"], PriceCells().Matches(html).Select(match => match.Groups[1].Value));

        using HttpResponseMessage duplicate = await PostPriceAsync(browser, form, "14", "2099-11-01");
        Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
        string refused = await duplicate.Content.ReadAsStringAsync();
        Assert.Contains("Another price already starts on 1 Nov 2099", refused);
        Assert.Contains(@"value=""14""", refused);
        Assert.Contains(@"value=""2099-11-01""", refused);

        string cancel = CancelForm().Match(html).Groups[1].Value;
        foreach (string message in new[]
                 {
                     "The price from 1 Nov 2099 is cancelled.",
                     "The price from 1 Nov 2099 has already started or been cancelled."
                 })
        {
            using HttpResponseMessage response = await PostAsync(browser, cancel, form, ("scheduledFor", "2099-11-01"));
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            string page = await ReadAsync(browser, PageFor(product));
            Assert.Contains(message, page);
            Assert.DoesNotContain("Scheduled prices", page);
        }

        Assert.Equal([12m], await ReadPricesAsync(product));
    }

    [Theory]
    [InlineData("2020-01-01", "Choose a day after today")]
    [InlineData("soon", "is not valid for Start date.")]
    public async Task Should_SaveNothingAndExplain_When_TheStartDateIsWrong(string startsOn, string message)
    {
        (_, CatalogItemSummary product) = await AddProductAsync("Dated", 12m);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        using HttpResponseMessage refused = await PostPriceAsync(
            browser, await browser.GetStringAsync(PageFor(product)), "13", startsOn);

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains(message, WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync()));
        Assert.Equal([12m], await ReadPricesAsync(product));
    }

    [Fact]
    public async Task Should_ShowPricesPerUnit_When_TheProductIsSoldByMeasure()
    {
        (_, CatalogItemSummary product) = await AddProductAsync("Loose tea", 4.80m);
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().CatalogItems
                .Where(item => item.Id == product.Id)
                .ExecuteUpdateAsync(item => item.SetProperty(i => i.Unit, UnitOfMeasure.Kilogram));
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        using (HttpResponseMessage saved = await PostPriceAsync(
                   browser, await browser.GetStringAsync(PageFor(product)), "5.10", "2099-11-01"))
            Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);

        string html = await ReadAsync(browser, PageFor(product));

        Assert.Contains($"Base price {4.8m:C} per kg without tax", html);
        Assert.Contains("New base price per kg without tax", html);
        Assert.Contains($"{5.1m:C} per kg from <time", html);
        Assert.Equal([$"{4.8m:C} per kg"], PriceCells().Matches(html).Select(match => match.Groups[1].Value));
    }

    [GeneratedRegex(@"action=""([^""]+handler=CancelScheduled)""")]
    private static partial Regex CancelForm();

    [GeneratedRegex(@"<form method=""post""[^>]*action=""([^""]+/products/[^""]+)""")]
    private static partial Regex PriceForm();

    [GeneratedRegex(@"name=""ReplacesPrice"" value=""([^""]+)""")]
    private static partial Regex ReplacedPrice();

    [GeneratedRegex(@"<tr>\s*<td[^>]*>([^<]+)</td>")]
    private static partial Regex PriceCells();

    private static string PageFor(CatalogItemSummary product) => $"/head-office/products/{product.Id}";

    private static Task<HttpResponseMessage> PostPriceAsync(HttpClient browser, string html, string price, string startsOn = "") =>
        PostAsync(
            browser, PriceForm().Match(html).Groups[1].Value, html,
            ("ReplacesPrice", ReplacedPrice().Match(html).Groups[1].Value),
            ("BasePrice", price),
            ("StartsOn", startsOn),
            ("__Invariant", "BasePrice"));

    private static Task<HttpResponseMessage> ChangeAsync(
        HttpClient api, Guid product, decimal price, decimal replacesPrice) =>
        api.PutAsJsonAsync($"{Products}/{product}/base-price", new { price, replacesPrice });

    private static Task<HttpResponseMessage> ScheduleAsync(
        HttpClient api, Guid product, decimal price, string startsOn) =>
        api.PostAsJsonAsync($"{Products}/{product}/scheduled-prices", new { price, startsOn });

    private static async Task<OrderSummary> PlaceOrderAsync(HttpClient customer, CatalogItemSummary product)
    {
        using HttpResponseMessage response = await customer.PostAsJsonAsync(
            "/api/v1/orders", new CreateOrderRequest(product.Id, 2));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<OrderSummary>())!;
    }

    private async Task<(int CategoryId, CatalogItemSummary Product)> AddProductAsync(string name, decimal price)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        int category = (await scope.ServiceProvider.GetRequiredService<CategoryStore>()
            .AddAsync($"Prices {Guid.NewGuid():N}", null)).Category!.Id;
        CatalogCreateResult added = await scope.ServiceProvider.GetRequiredService<CatalogStore>()
            .TryAddAsync($"P-{Guid.NewGuid().ToString("N")[..12]}", name, price, category);
        return (category, added.Item!);
    }

    private async Task<decimal[]> ReadPricesAsync(CatalogItemSummary product)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        ProductRecord? saved = await scope.ServiceProvider.GetRequiredService<ProductStore>().FindAsync(product.Id);
        Assert.Equal(saved!.Prices[0].Price, saved.Item.UnitPrice);
        return [.. saved.Prices.Select(entry => entry.Price)];
    }
}
