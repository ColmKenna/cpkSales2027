using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Pricing;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class QuantityBreakTests(StaffSite site) : IClassFixture<StaffSite>
{
    [GeneratedRegex(@"<input type=""hidden"" name=""(Seen[^""]+)"" value=""([^""]+)""")]
    private static partial Regex SeenFieldInputPattern();

    [GeneratedRegex(@"<p( hidden=""hidden"")? data-from=""([\d.]+)"">Price without tax: (.+?)</p>")]
    private static partial Regex PriceParagraphPattern();

    [Fact]
    public async Task Should_ListBreaksAndWarn_When_HeadOfficeAddsThem()
    {
        Guid product = await AddProductAsync("Listed SPF30", 2.40m);
        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string page = $"/head-office/products/{product}";

        string ten = await AddAsync("10", "2.00");
        Assert.Contains($"Saved the quantity break 10+ at {2m:C}. It applies from now on.", ten);
        string thirty = await AddAsync("30", "1.75");
        Assert.Contains("<td>30+</td>", thirty);
        Assert.DoesNotContain("may never apply", thirty);

        string warning = $"It may never apply, because 30+ at {1.75m:C} is not more expensive.";
        string forty = await AddAsync("40", "1.90");
        Assert.Contains($"Saved the quantity break 40+ at {1.9m:C}. {warning}", forty);
        Assert.Contains($@"<div class=""notice"">{warning}</div>", forty);
        Assert.Contains($"because the Base Price of {2.4m:C} is not more expensive.", await AddAsync("5", "3"));

        await UseAsync(services => services.GetRequiredService<PriceTierStore>().AddAsync("Break tier", 20m));
        Assert.Contains(
            $"It may never apply to Customers with Break tier. In Break tier, the price is {1.92m:C} for any quantity.",
            await ReadAsync(office, page));

        // Removing it twice is fine.
        for (int i = 0; i < 2; i++)
        {
            await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
                office, $"{page}?handler=RemoveBreak", forty, ("BreakFrom", "40"), ("BreakUnit", "Each")));
            string removed = await ReadAsync(office, page);
            Assert.Contains("The quantity break at 40+ is removed.", removed);
            Assert.DoesNotContain("<td>40+</td>", removed);
        }

        async Task<string> AddAsync(string from, string price)
        {
            await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
                office, $"{page}?handler=AddBreak", await ReadAsync(office, page),
                ("BreakFrom", from), ("BreakPrice", price), ("BreakUnit", "Each")));
            return await ReadAsync(office, page);
        }
    }

    [Theory]
    [InlineData("", "2", "Each", "Enter a whole number from 2 to 99999.")]
    [InlineData("2.5", "2", "Each", "Enter a whole number from 2 to 99999.")]
    [InlineData("1", "2", "Each", "Enter more than the least that can be ordered.")]
    [InlineData("10", "2", "Each", "There is already a break at 10+")]
    [InlineData("20", "0", "Each", "Enter a price above zero")]
    [InlineData("20", "1.005", "Each", "Enter a price above zero")]
    [InlineData("20", "2", "Kilogram", "Someone else changed the unit")]
    public async Task Should_SaveNothingAndExplain_When_TheBreakIsWrong(
        string from, string price, string unit, string message)
    {
        Guid product = await AddProductAsync($"Refused {Guid.NewGuid():N}"[..30], 5m);
        await AddBreakAsync(product, 10, 4m);
        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string page = $"/head-office/products/{product}";

        string refused = await PostPageAsync(office, $"{page}?handler=AddBreak", await ReadAsync(office, page),
            ("BreakFrom", from), ("BreakPrice", price), ("BreakUnit", unit));

        Assert.Contains(message, refused);
        Assert.DoesNotContain(">Enter a base price.<", refused);
        if (from.Length > 0)
            Assert.Contains($@"id=""BreakFrom"" value=""{from}""", refused);
        Assert.Equal(10m, Assert.Single(await ListAsync(product)).FromQuantity);
    }

    [Fact]
    public async Task Should_PriceEachLineForItsQuantity_When_ARepOrders()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid spf30 = await AddProductAsync("Broken SPF30", 2.40m), balm = await AddProductAsync("Broken balm", 5m);
        await AddBreakAsync(spf30, 10, 2m);
        await AddBreakAsync(balm, 6, 4.50m);
        using HttpClient browser = site.Browser(rep);
        string orders = $"/rep/locations/{location}/orders";

        string popover = await ReadAsync(browser, $"{orders}?search=Broken&productId={spf30}");
        string onePrice = $"<strong>{2.4m:C} each</strong> — base price";
        string breakPrice = $"<strong>{2m:C} each</strong> — quantity break 10+ (better than the base price {2.4m:C})";
        Assert.Equal([("1", onePrice, true), ("10", breakPrice, false)], ReadPrices(popover));
        Assert.Contains($"Quantity breaks: 10+ at {2m:C}</p>", popover);
        using HttpResponseMessage started = await PostAsync(browser, $"{orders}?handler=Set&productId={spf30}", popover,
            ("SubmissionId", Guid.NewGuid().ToString()), ("OrderQuantity", "12"));
        string order = started.Headers.Location!.OriginalString.Split('?')[0], reviewPage = $"{order}?tab=review";

        string review = await ReadAsync(browser, reviewPage);
        Assert.Contains($"12 at {2m:C} each — quantity break 10+ (better than the base price {2.4m:C}): <strong>{24m:C}</strong>", review);
        Assert.Contains(@"name=""Reviewed[0].UnitPrice"" value=""2.0", review);

        // The popover opens with the price for the quantity on the line, and has the others for when that changes.
        Assert.Equal(
            [("1", onePrice, false), ("10", breakPrice, true)],
            ReadPrices(await ReadAsync(browser, $"{reviewPage}&productId={spf30}")));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, $"{order}?handler=Submit&tab=review", review,
            ("Reviewed[0].ProductId", spf30.ToString()), ("Reviewed[0].Quantity", "12"), ("Reviewed[0].UnitPrice", "2.0")));

        string pending = await ReadAsync(browser, $"{reviewPage}&productId={spf30}");
        Assert.Contains($"<strong>{2m:C} each</strong> — fixed price</p>", pending);
        Assert.Empty(ReadPrices(pending));
        Assert.Contains("A new quantity doesn't change this price", pending);
        Assert.DoesNotContain("Quantity breaks:", pending);

        // A product that is new to the submitted order gets the break that the popover showed, or nothing is saved.
        string add = await ReadAsync(browser, $"{order}?search=Broken&productId={balm}");
        (string, string)[] shown =
        [
            .. SeenFieldInputPattern().Matches(add)
                .Select(field => (field.Groups[1].Value, field.Groups[2].Value))
        ];
        Assert.Equal(["SeenPrice", "SeenBreaks[0].FromQuantity", "SeenBreaks[0].Price"], shown.Select(field => field.Item1));
        (string, string)[] entry = [("WasPending", "true"), ("OrderQuantity", "6"), ("OrderUnit", "Each")];
        Assert.Contains("Nothing was saved, because the price", await PostPageAsync(
            browser, $"{order}?handler=Set&search=Broken&productId={balm}", add, [.. entry, shown[0]]));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, $"{order}?handler=Set&search=Broken&productId={balm}", add, [.. entry, .. shown]));
        Assert.Contains($"6 at {4.5m:C} each (fixed price): <strong>{27m:C}</strong>", await ReadAsync(browser, reviewPage));
    }

    /// <summary>Reads where each price in the quantity popover starts, what it says, and whether it is the one shown.</summary>
    private static (string From, string Text, bool IsShown)[] ReadPrices(string html) =>
    [
        .. PriceParagraphPattern().Matches(html)
            .Select(price => (price.Groups[2].Value, price.Groups[3].Value, !price.Groups[1].Success))
    ];

    [Fact]
    public async Task Should_PriceTheLineForItsQuantity_When_ARepOrdersOnACall()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = await AddProductAsync("Call break", 20m);
        await AddBreakAsync(product, 10, 15m);
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{location}/calls/new", html = await ReadAsync(browser, page);
        (string, string)[] stock = [("Stock[0].ProductId", product.ToString()), ("Stock[0].IsLow", "true")];

        Assert.Contains($"Quantity breaks: 10+ at {15m:C}</p>",
            await PostPageAsync(browser, $"{page}?handler=Order&productId={product}", html, stock));
        foreach ((string quantity, string price) in new[] { ("9", $"{20m:C} each — base price"), ("10", $"{15m:C} each — quantity break 10+ (better than the base price {20m:C})") })
            Assert.Contains($"{quantity} at {price}", await PostPageAsync(
                browser, $"{page}?handler=SetOrder&productId={product}", html,
                [.. stock, ("OrderQuantity", quantity), ("OrderUnit", "Each")]));
    }

    [Fact]
    public async Task Should_PromptForTheNextBreak_When_ADraftIsCloseToIt()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = await AddProductAsync("Prompted SPF30", 2.40m);
        await AddBreakAsync(product, 10, 2m);
        using HttpClient browser = site.Browser(rep);
        string orders = $"/rep/locations/{location}/orders", offer = $"more for {2m:C} each — save {4m:C} on 10";

        // The popover brings the prompt along for the script, but shows none before a quantity is entered.
        string popover = await ReadAsync(browser, $"{orders}?search=Prompted&productId={product}");
        Assert.Matches($@"<p class=""break-prompt"" hidden=""hidden""[^>]+><span></span> {Regex.Escape(offer)}</p>", popover);
        using HttpResponseMessage started = await PostAsync(browser, $"{orders}?handler=Set&productId={product}", popover,
            ("SubmissionId", Guid.NewGuid().ToString()), ("OrderQuantity", "8"));
        string order = started.Headers.Location!.OriginalString.Split('?')[0], reviewPage = $"{order}?tab=review";

        string line = $@"<div class=""break-prompt"">2 {offer}</div>";
        Assert.Contains(line, await ReadAsync(browser, $"{order}?search=Prompted"));
        string review = await ReadAsync(browser, $"{reviewPage}&productId={product}");
        Assert.Contains(line, review);
        Assert.Matches($@"<p class=""break-prompt"" data-from[^>]+><span>2</span> {Regex.Escape(offer)}</p>", review);

        // A new quantity doesn't change the price on a submitted order, so there is nothing to gain.
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, $"{order}?handler=Submit&tab=review", review,
            ("Reviewed[0].ProductId", product.ToString()), ("Reviewed[0].Quantity", "8"), ("Reviewed[0].UnitPrice", "2.40")));
        Assert.DoesNotContain("break-prompt", await ReadAsync(browser, $"{reviewPage}&productId={product}"));
        Assert.DoesNotContain("break-prompt", await ReadAsync(browser, $"{order}?search=Prompted"));
    }

    [Fact]
    public async Task Should_PromptForTheNextBreak_When_ACallsOrderIsCloseToIt()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = await AddProductAsync("Prompted call", 20m);
        await AddBreakAsync(product, 10, 15m);
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{location}/calls/new", html = await ReadAsync(browser, page);

        foreach ((string quantity, bool isClose) in new[] { ("4", false), ("9", true), ("10", false) })
        {
            string call = await PostPageAsync(browser, $"{page}?handler=SetOrder&productId={product}", html,
                ("Stock[0].ProductId", product.ToString()), ("Stock[0].IsLow", "true"),
                ("OrderQuantity", quantity), ("OrderUnit", "Each"));
            Assert.Equal(isClose, call.Contains(
                $@"<div class=""break-prompt"">1 more for {15m:C} each — save {50m:C} on 10</div>"));
        }
    }

    [Fact]
    public async Task Should_RefuseWrongRequests_When_CallingTheApiDirectly()
    {
        Guid product = await AddProductAsync("Direct break", 5m);
        await UseAsync(services => services.GetRequiredService<ProductStore>()
            .SetMeasureAsync(product, new ProductMeasure(UnitOfMeasure.Kilogram, 1m, 0.5m)));
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient rep = site.Api(site.CreateAccount([StaffRoles.Rep]));
        string path = $"/api/v1/staff/head-office/products/{product}/quantity-breaks";
        var good = new { fromQuantity = 2.5m, price = 4m, unit = "Kilogram" };

        await AssertStatusAsync(HttpStatusCode.Forbidden, rep.PostAsJsonAsync(path, good));
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync(path, good));
        await AssertStatusAsync(HttpStatusCode.Conflict, api.PostAsJsonAsync(path, good));
        foreach (object wrong in new object[]
                 {
                     new { fromQuantity = 0m, price = 4m, unit = "Kilogram" },
                     new { fromQuantity = 2.0005m, price = 4m, unit = "Kilogram" },
                     new { fromQuantity = 100_000m, price = 4m, unit = "Kilogram" },
                     new { fromQuantity = 1m, price = 4m, unit = "Kilogram" },
                     new { fromQuantity = 3m, price = 0m, unit = "Kilogram" }
                 })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(path, wrong));
        await AssertStatusAsync(HttpStatusCode.PreconditionFailed,
            api.PostAsJsonAsync(path, new { fromQuantity = 3m, price = 4m, unit = "Each" }));

        await AssertStatusAsync(HttpStatusCode.Forbidden, rep.DeleteAsync($"{path}/2.5?unit=Kilogram"));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.DeleteAsync($"{path}/2.5?unit=Each"));
        await AssertStatusAsync(HttpStatusCode.OK, api.DeleteAsync($"{path}/2.5?unit=Kilogram"));
        Assert.Empty(await ListAsync(product));
    }

    private async Task<T> UseAsync<T>(Func<IServiceProvider, Task<T>> use)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await use(scope.ServiceProvider);
    }

    private Task<IReadOnlyList<QuantityBreakEntry>> ListAsync(Guid product) =>
        UseAsync(services => services.GetRequiredService<QuantityBreakStore>().ListAsync(product));

    private Task<Guid> AddProductAsync(string name, decimal price) => UseAsync(async services =>
        (await services.GetRequiredService<CatalogStore>().TryAddAsync(name.ToUpperInvariant(), name, price)).Item!.Id);

    private async Task AddBreakAsync(Guid product, decimal from, decimal price) => Assert.Equal(
        AddQuantityBreakStatus.Added,
        (await UseAsync(services => services.GetRequiredService<QuantityBreakStore>()
            .AddAsync(product, from, price, UnitOfMeasure.Each))).Status);
}
