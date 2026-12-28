using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Pricing;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class LinePriceTests(StaffSite site) : IClassFixture<StaffSite>
{
    [GeneratedRegex(@"<th scope=""row"">([^<]+)</th>\s*<td>([^<]+)</td>\s*<td>([^<]*)</td>")]
    private static partial Regex BreakdownRowPattern();

    [Fact]
    public async Task Should_ListEveryPriceAndMarkTheBest_When_ARepReviewsALine()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = await AddProductAsync(location, "Explained SPF30", 12m, ("Explained Tier A", 11.20m), ("Explained dear tier", 13m));
        await AddBreakAsync(product, 10, 9.99m);
        await AddBreakAsync(product, 5, 11.50m);
        await AddBreakAsync(product, 30, 8m);
        using HttpClient browser = site.Browser(rep);
        string orders = $"/rep/locations/{location}/orders";

        string pad = await ReadAsync(browser, $"{orders}?search=Explained");
        Assert.Contains($"{11.2m:C} each — Explained Tier A (better than the base price {12m:C})", pad);
        string popover = await ReadAsync(browser, $"{orders}?search=Explained&productId={product}");
        using HttpResponseMessage started = await PostAsync(browser, $"{orders}?handler=Set&productId={product}", popover,
            ("SubmissionId", Guid.NewGuid().ToString()), ("OrderQuantity", "12"));
        string order = started.Headers.Location!.OriginalString.Split('?')[0], reviewPage = $"{order}?tab=review";

        string review = await ReadAsync(browser, reviewPage);
        Assert.Contains(
            $"12 at {9.99m:C} each — quantity break 10+ (better than your tier price {11.2m:C}): <strong>{119.88m:C}</strong>",
            review);
        Assert.Equal(
            [
                ("Base price", $"{12m:C}", ""),
                ("Explained Tier A", $"{11.2m:C}", ""),
                ("Explained dear tier", $"{13m:C}", ""),
                ("Quantity break 5+", $"{11.5m:C}", ""),
                ("Quantity break 10+", $"{9.99m:C}", "Best price"),
                ("Quantity break 30+", $"{8m:C}", "Needs 30 or more")
            ],
            ReadBreakdown(review));

        // The price is fixed once the order is submitted, whatever the prices around it do.
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, $"{order}?handler=Submit&tab=review", review,
            ("Reviewed[0].ProductId", product.ToString()), ("Reviewed[0].Quantity", "12"), ("Reviewed[0].UnitPrice", "9.99")));
        string pending = await ReadAsync(browser, reviewPage);
        Assert.Contains($"12 at {9.99m:C} each (fixed price)", pending);
        Assert.Empty(ReadBreakdown(pending));
    }

    [Fact]
    public async Task Should_ExplainThePriceForTheUnit_When_AProductIsSoldByMeasure()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = await AddProductAsync(location, "Explained gauze", 5m);
        await UseAsync(services => services.GetRequiredService<ProductStore>()
            .SetMeasureAsync(product, new ProductMeasure(UnitOfMeasure.Kilogram, 1m, 0.5m)));
        await AddBreakAsync(product, 2.5m, 4m, UnitOfMeasure.Kilogram);
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{location}/calls/new", html = await ReadAsync(browser, page);

        string call = await OrderAsync("2.5");
        Assert.Contains($"2.5 kg at {4m:C} per kg — quantity break 2.5+ kg (better than the base price {5m:C})", call);
        Assert.Equal(
            [("Base price", $"{5m:C} per kg", ""), ("Quantity break 2.5+ kg", $"{4m:C} per kg", "Best price")],
            ReadBreakdown(call));

        // Nothing beats the only price that applies.
        call = await OrderAsync("2");
        Assert.Contains($"2 kg at {5m:C} per kg — base price</summary>", call);
        Assert.Equal(
            [("Base price", $"{5m:C} per kg", "Best price"), ("Quantity break 2.5+ kg", $"{4m:C} per kg", "Needs 2.5 kg or more")],
            ReadBreakdown(call));

        Task<string> OrderAsync(string quantity) => PostPageAsync(
            browser, $"{page}?handler=SetOrder&productId={product}", html,
            ("Stock[0].ProductId", product.ToString()), ("Stock[0].IsLow", "true"), ("Stock[0].CountUnit", "Kilogram"),
            ("OrderQuantity", quantity), ("OrderUnit", "Kilogram"));
    }

    [Fact]
    public async Task Should_GiveTheBasePriceTheTie_When_OtherPricesAreTheSame()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        await AddProductAsync(location, "Tied balm", 10m, ("Tied same tier", 10m), ("Tied dear tier", 11m));
        using HttpClient browser = site.Browser(rep);

        string pad = await ReadAsync(browser, $"/rep/locations/{location}/orders?search=Tied");
        Assert.Contains($"{10m:C} each — base price (better than your tier price {11m:C})", pad);
        Assert.Equal(["Best price", "", ""], ReadBreakdown(pad).Select(row => row.Result));
    }

    [Fact]
    public async Task Should_PriceWhatIsOnTheOrder_When_ARepLooksAtTheOrderPadAndLowTab()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = await AddProductAsync(location, "Padded SPF30", 2.40m);
        await AddBreakAsync(product, 10, 2m);
        using HttpClient browser = site.Browser(rep), api = site.Api(rep);
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync($"/api/v1/staff/rep/locations/{location}/calls",
            new { submissionId = Guid.NewGuid(), channel = "Phone", stock = new[] { new { productId = product, isLow = true } } }));
        string orders = $"/rep/locations/{location}/orders", none = $"<summary>{2.4m:C} each — base price</summary>";

        // Until it is on the order, the price is for the least that can be ordered.
        string low = await ReadAsync(browser, $"{orders}?tab=low");
        Assert.Contains("<div>Not added</div>", low);
        Assert.Contains(none, low);
        string popover = await ReadAsync(browser, $"{orders}?search=Padded&productId={product}");
        Assert.Contains(none, popover);
        using HttpResponseMessage started = await PostAsync(browser, $"{orders}?handler=Set&productId={product}", popover,
            ("SubmissionId", Guid.NewGuid().ToString()), ("OrderQuantity", "12"));
        string order = started.Headers.Location!.OriginalString.Split('?')[0];

        string line = $"12 at {2m:C} each — quantity break 10+ (better than the base price {2.4m:C}): <strong>{24m:C}</strong>";
        await AssertBothTabsAsync(line);

        // The price goes back up with the quantity that earned it.
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, $"{order}?handler=Set&productId={product}", popover, ("OrderQuantity", "4")));
        await AssertBothTabsAsync($"4 at {2.4m:C} each — base price: <strong>{9.6m:C}</strong>");
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, $"{order}?handler=Set&productId={product}", popover, ("OrderQuantity", "12")));

        // A submitted order keeps its price here as well, whatever today's is.
        string review = await ReadAsync(browser, $"{order}?tab=review");
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, $"{order}?handler=Submit&tab=review", review,
            ("Reviewed[0].ProductId", product.ToString()), ("Reviewed[0].Quantity", "12"), ("Reviewed[0].UnitPrice", "2.0")));
        await AddBreakAsync(product, 5, 1m);
        await AssertBothTabsAsync($"12 at {2m:C} each (fixed price): <strong>{24m:C}</strong>");

        async Task AssertBothTabsAsync(string expected)
        {
            foreach (string tab in new[] { "search=Padded", "tab=low" })
            {
                string html = await ReadAsync(browser, $"{order}?{tab}");
                Assert.Contains(expected, html);
                Assert.DoesNotContain(none, html);
            }
        }
    }

    private static (string Name, string Price, string Result)[] ReadBreakdown(string html) =>
    [
        .. BreakdownRowPattern().Matches(html)
            .Select(row => (row.Groups[1].Value, row.Groups[2].Value, row.Groups[3].Value))
    ];

    private async Task<T> UseAsync<T>(Func<IServiceProvider, Task<T>> use)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await use(scope.ServiceProvider);
    }

    /// <summary>Adds a product, and tiers of the location's customer that have a fixed price for it.</summary>
    private Task<Guid> AddProductAsync(
        int location, string name, decimal basePrice, params (string Name, decimal Price)[] tiers) =>
        UseAsync(async services =>
        {
            CatalogItemSummary product = (await services.GetRequiredService<CatalogStore>()
                .TryAddAsync(name.ToUpperInvariant(), name, basePrice)).Item!;
            var db = services.GetRequiredService<OrderingDbContext>();
            int customer = await db.Locations.Where(l => l.Id == location).Select(l => l.CustomerId).SingleAsync();
            foreach ((string tierName, decimal price) in tiers)
            {
                int tier = (await services.GetRequiredService<PriceTierStore>().AddAsync(tierName, null))!.Id;
                db.PriceTierProducts.Add(new PriceTierProduct
                {
                    TierId = tier, ProductId = product.Id, FixedPrice = price, Unit = UnitOfMeasure.Each, BasePriceWhenSet = basePrice
                });
                db.CustomerPriceTiers.Add(new CustomerPriceTier { CustomerId = customer, TierId = tier });
            }

            await db.SaveChangesAsync();
            return product.Id;
        });

    private async Task AddBreakAsync(Guid product, decimal from, decimal price, UnitOfMeasure unit = UnitOfMeasure.Each) =>
        Assert.Equal(
            AddQuantityBreakStatus.Added,
            (await UseAsync(services => services.GetRequiredService<QuantityBreakStore>()
                .AddAsync(product, from, price, unit))).Status);
}
