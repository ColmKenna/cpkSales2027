using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class PriceTierTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string TiersPage = "/head-office/price-tiers";
    private const string TiersApi = "/api/v1/staff/head-office/price-tiers";

    [Fact]
    public async Task Should_PriceEveryProductButTheOverridden_When_HeadOfficeCreatesAPercentageTier()
    {
        Guid[] products = await AddAsync("Override", 12m, 2);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        Assert.Contains($@"href=""{TiersPage}""", await browser.GetStringAsync("/head-office/worklist"));
        string tier = await AddTierAsync(browser, "Tier A", "10");
        string page = await ReadAsync(browser, tier);
        Assert.Contains("Created Tier A. Set prices for any products that differ from its default.", page);
        Assert.Contains("Every product is 10% off its Base Price, except those listed below.", page);

        string form = $"{tier}/products?Search=Override";
        string html = await ReadAsync(browser, form);
        Assert.Contains($"Base Price {12m:C} · in this tier {10.8m:C}", html);
        // The page has other forms with a token, which would hide that this one has none.
        string pricesForm = html[html.IndexOf("""<ul class="products" """, StringComparison.Ordinal)..];
        Assert.Contains("__RequestVerificationToken", pricesForm[..pricesForm.IndexOf("</form>", StringComparison.Ordinal)]);
        using HttpResponseMessage saved = await PostAsync(browser, form, html, [
            .. Line(0, products[0], "8.50"), .. Line(1, products[1])]);
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(form, saved.Headers.Location!.OriginalString);
        html = await ReadAsync(browser, form);
        Assert.Contains("Saved the prices for 1 product.", html);
        Assert.Contains($"Base Price {12m:C} · in this tier {8.5m:C}", html);
        Assert.Contains($"Base Price {12m:C} · in this tier {10.8m:C}", html);
        Assert.Contains(@"name=""Lines[0].FixedPrice"" value=""8.50""", html);

        // Another % for the second product, and then a new default that leaves both alone.
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, form, html, [
            .. Line(0, products[0], "8.50", seenFixed: "8.50"), .. Line(1, products[1], percent: "25")]));
        await AssertStatusAsync(HttpStatusCode.Redirect,
            PostAsync(browser, $"{tier}?handler=PercentOff", html, ("PercentOff", "12.5")));
        page = await ReadAsync(browser, tier);
        Assert.Contains("The default is now 12.5% off Base Price.", page);
        Assert.Contains($"Fixed at {8.5m:C} each", page);
        Assert.Contains("25% off Base Price", page);
        Assert.Contains($"<td>{9m:C}</td>", page);

        using HttpResponseMessage removed = await PostAsync(browser, $"{tier}?handler=Remove", page,
            ("ProductId", products[0].ToString()), ("SeenFixedPrice", "8.50"), ("SeenPercentOff", ""));
        Assert.Equal(HttpStatusCode.Redirect, removed.StatusCode);
        Assert.Contains($"In this tier it is now {10.5m:C}.", await ReadAsync(browser, tier));
        Assert.Contains("12.5% off Base Price", await ReadAsync(browser, TiersPage));
    }

    [Fact]
    public async Task Should_FixTwelvePricesAtOnceAndKeepOthersAtBase_When_HeadOfficeCreatesAPriceList()
    {
        Guid[] products = await AddAsync("Suncare", 20m, 13);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string tier = await AddTierAsync(browser, "Suncare Deal", percentOff: null);
        Assert.Contains("Every other product is at its Base Price.", await ReadAsync(browser, tier));

        string form = $"{tier}/products?Search=Suncare";
        string html = await ReadAsync(browser, form);
        Assert.DoesNotContain("or % off", html);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, form, html,
            [.. products.SelectMany((product, i) => Line(i, product, i < 12 ? "15" : ""))]));

        html = await ReadAsync(browser, form);
        Assert.Contains("Saved the prices for 12 products.", html);
        Assert.Equal(12, html.Split($"in this tier {15m:C}")[1..].Length);
        Assert.Single(html.Split($"in this tier {20m:C}")[1..]);
        Assert.Contains("<p>12 products</p>", await ReadAsync(browser, tier));
    }

    [Fact]
    public async Task Should_KeepInputAndExplain_When_AFormIsRefused()
    {
        Guid[] products = await AddAsync("Refused", 12m, 3);
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string tier = await AddTierAsync(browser, "Taken", "10");
        string list = await ReadAsync(browser, TiersPage);
        Assert.Contains("Another Price Tier already has this name.", await PostPageAsync(
            browser, TiersPage, list, ("Name", "TAKEN"), ("Kind", "PriceList")));
        foreach (string wrong in new[] { "", "0", "100", "10.555", "ten" })
            Assert.Contains("Enter a % above 0 and below 100", await PostPageAsync(
                browser, TiersPage, list, ("Name", "Free"), ("Kind", "Percentage"), ("PercentOff", wrong)));
        string other = await AddTierAsync(browser, "Untaken", null);
        Assert.Contains("Another Price Tier already has this name.", await PostPageAsync(
            browser, $"{other}?handler=Rename", list, ("NewName", "taken")));
        Assert.Contains("Enter a % above 0 and below 100", await PostPageAsync(
            browser, $"{tier}?handler=PercentOff", list, ("PercentOff", "0")));

        string form = $"{tier}/products?Search=Refused";
        string html = await PostPageAsync(browser, form, list, [
            .. Line(0, products[0], "8", "10"), .. Line(1, products[1], "free"), .. Line(2, products[2], percent: "100")]);
        Assert.Contains("Nothing was saved. Correct what is marked below.", html);
        Assert.Contains("Enter a fixed price or a % off, not both.", html);
        Assert.Contains("Enter a price above zero and up to", html);
        Assert.Contains("Enter a % from 0 to below 100", html);
        Assert.Contains(@"value=""free""", html);
        Assert.Contains("None yet, so the default discount applies to every product.", await ReadAsync(browser, tier));
        Assert.Contains("because you changed no price",
            await PostPageAsync(browser, form, list, Line(0, products[0])));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{TiersPage}/999999"));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"{TiersPage}/999999/products"));
    }

    [Fact]
    public async Task Should_SaveNothingAndShowThePricesNow_When_SomeoneElseChangedThemFirst()
    {
        Guid product = (await AddAsync("Contested", 12m, 1))[0];
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string tier = await AddTierAsync(browser, "Contested deal", null);
        string form = $"{tier}/products?Search=Contested", html = await ReadAsync(browser, form);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, form, html, Line(0, product, "9")));

        string late = await PostPageAsync(browser, form, html, Line(0, product, "11"));
        Assert.Contains("Someone else changed prices in this tier", late);
        Assert.Contains(@"name=""Lines[0].FixedPrice"" value=""9.00""", late);
        string removal = await PostPageAsync(browser, $"{tier}?handler=Remove", html,
            ("ProductId", product.ToString()), ("SeenFixedPrice", "11"));
        Assert.Contains("so nothing was removed", removal);
        Assert.Contains($"Fixed at {9m:C} each", removal);
    }

    [Fact]
    public async Task Should_AskForTheFixedPriceAgain_When_TheProductChangedUnit()
    {
        Guid product = (await AddAsync("Loose tea", 12m, 1))[0];
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string tier = await AddTierAsync(browser, "Tea deal", null);
        string form = $"{tier}/products?Search=Loose+tea", stale = await ReadAsync(browser, form);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, form, stale, Line(0, product, "9")));
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().CatalogItems
                .Where(item => item.Id == product)
                .ExecuteUpdateAsync(item => item.SetProperty(i => i.Unit, UnitOfMeasure.Kilogram));

        Assert.Contains("Not in use: the product's unit has changed, so set it again.", await ReadAsync(browser, tier));
        Assert.Contains("Someone else changed the unit of a product",
            await PostPageAsync(browser, form, stale, Line(0, product, "8", seenFixed: "9.00")));
        string html = await ReadAsync(browser, form);
        Assert.Contains("Fixed price per kg", html);
        Assert.Contains($"in this tier {12m:C} per kg", html);
        Assert.Contains(@"name=""Lines[0].IsOutOfUse"" value=""true""", html);

        // The box starts empty, so leaving it that way changes nothing, and the old amount is a new price.
        (string, string)[] outOfUse = [("Lines[0].IsOutOfUse", "true")];
        Assert.Contains("because you changed no price", await PostPageAsync(browser, form, html,
            [.. Line(0, product, seenFixed: "9.00", unit: "Kilogram"), .. outOfUse]));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, form, html,
            [.. Line(0, product, "9", seenFixed: "9.00", unit: "Kilogram"), .. outOfUse]));
        Assert.Contains($"Fixed at {9m:C} per kg", await ReadAsync(browser, tier));
    }

    [Fact]
    public async Task Should_FlagTheFixedPrice_When_TheBasePriceChangedSinceItWasSet()
    {
        Guid product = (await AddAsync("Drifting", 10m, 1))[0];
        using HttpClient browser = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string tier = await AddTierAsync(browser, "Drift deal", null);
        string form = $"{tier}/products?Search=Drifting";
        await AssertStatusAsync(HttpStatusCode.Redirect,
            PostAsync(browser, form, await ReadAsync(browser, form), Line(0, product, "9")));
        Assert.DoesNotContain("rifted", await ReadAsync(browser, tier));

        await ChangeBasePriceAsync(12m, 10m);
        string page = await ReadAsync(browser, tier);
        Assert.Contains("1 fixed price has drifted", page);
        string rise = $"Base Price changed from {10m:C} to {12m:C}. Now 25% off the current Base Price.";
        Assert.Contains(rise, page);
        Assert.Contains(rise, await ReadAsync(browser, form));
        Assert.Contains("<td>1 product</td><td>1 product</td>",
            string.Concat((await ReadAsync(browser, TiersPage)).Split('\n').Select(text => text.Trim())));

        await ChangeBasePriceAsync(8m, 12m);
        Assert.Contains("Now 12.5% above the current Base Price.", await ReadAsync(browser, tier));
        await ChangeBasePriceAsync(9m, 8m);
        Assert.Contains("Now the same as the current Base Price.", await ReadAsync(browser, tier));
        await ChangeBasePriceAsync(10m, 9m);
        Assert.DoesNotContain("rifted", await ReadAsync(browser, tier));

        async Task ChangeBasePriceAsync(decimal price, decimal replaces)
        {
            await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
            Assert.Equal(ChangeBasePriceStatus.Changed, (await scope.ServiceProvider.GetRequiredService<ProductStore>()
                .ChangeBasePriceAsync(product, price, replaces)).Status);
        }
    }

    [Theory]
    [InlineData(StaffRoles.Rep)]
    [InlineData(StaffRoles.Manager)]
    [InlineData("SysAdmin")]
    public async Task Should_RefuseEveryRequest_When_CallerIsNotHeadOffice(string role)
    {
        StaffSite.Account account = site.CreateAccount([role]);
        using HttpClient browser = site.Browser(account), api = site.Api(account);
        foreach (string page in new[] { TiersPage, $"{TiersPage}/1", $"{TiersPage}/1/products" })
            await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(page));
        foreach (string path in new[] { TiersApi, $"{TiersApi}/1", $"{TiersApi}/1/prices" })
            await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(path));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PostAsJsonAsync(TiersApi, new { name = "Refused" }));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PutAsJsonAsync($"{TiersApi}/1/name", new { name = "No" }));
        await AssertStatusAsync(HttpStatusCode.Forbidden,
            api.PutAsJsonAsync($"{TiersApi}/1/percent-off", new { percentOff = 5 }));
        await AssertStatusAsync(HttpStatusCode.Forbidden,
            api.PutAsJsonAsync($"{TiersApi}/1/prices", new { products = Array.Empty<object>() }));
    }

    [Fact]
    public async Task Should_RefuseInvalidValues_When_CallingTheApiDirectly()
    {
        Guid product = (await AddAsync("Direct", 12m, 1))[0];
        StaffSite.Account account = site.CreateAccount([StaffRoles.HeadOffice]);
        using HttpClient browser = site.Browser(account), api = site.Api(account);
        string tier = $"{TiersApi}/{(await AddTierAsync(browser, "Direct deal", null)).Split('/')[^1]}";
        object none = new { };

        foreach (decimal percentOff in new[] { 0m, -5m, 100m, 1.234m })
            await AssertStatusAsync(HttpStatusCode.BadRequest,
                api.PostAsJsonAsync(TiersApi, new { name = "Wrong", percentOff }));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            api.PutAsJsonAsync($"{tier}/percent-off", new { percentOff = 5 }));
        foreach (object?[] products in new object?[][]
                 {
                     [],
                     [null],
                     [new { productId = product, unit = "Each", terms = new { fixedPrice = 5 } }],
                     [Send(new { fixedPrice = 0 })],
                     [Send(new { fixedPrice = 1.005 })],
                     [Send(new { percentOff = 5 })],
                     [Send(new { fixedPrice = 5, percentOff = 5 })],
                     [Send(new { fixedPrice = 5 }), Send(new { fixedPrice = 6 })],
                     [.. Enumerable.Repeat(Send(new { fixedPrice = 5 }), PriceTierRules.MaxProductsAtOnce + 1)]
                 })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PutAsJsonAsync($"{tier}/prices", new { products }));
        await AssertStatusAsync(HttpStatusCode.OK,
            api.PutAsJsonAsync($"{tier}/prices", new { products = new[] { Send(new { fixedPrice = 5 }) } }));

        object Send(object terms) => new { productId = product, unit = "Each", terms, replaces = none };
    }

    private static (string, string)[] Line(
        int index, Guid product, string price = "", string percent = "", string seenFixed = "", string unit = "Each") =>
    [
        ($"Lines[{index}].ProductId", product.ToString()), ($"Lines[{index}].Unit", unit),
        ($"Lines[{index}].FixedPrice", price), ($"Lines[{index}].PercentOff", percent),
        ($"Lines[{index}].SeenFixedPrice", seenFixed), ($"Lines[{index}].SeenPercentOff", "")
    ];

    /// <param name="percentOff">Null for a price list.</param>
    private static async Task<string> AddTierAsync(HttpClient browser, string name, string? percentOff)
    {
        using HttpResponseMessage added = await PostAsync(browser, TiersPage, await ReadAsync(browser, TiersPage),
            ("Name", name), ("Kind", percentOff is null ? "PriceList" : "Percentage"), ("PercentOff", percentOff ?? ""));
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        return added.Headers.Location!.OriginalString;
    }

    /// <summary>Adds products whose names start with a word of their own, in the order in which pages list them.</summary>
    private async Task<Guid[]> AddAsync(string name, decimal price, int count)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        CatalogItem[] items =
        [
            .. Enumerable.Range(0, count).Select(i => CatalogItem.Create(
                Guid.NewGuid(), $"{name.Replace(" ", "").ToUpperInvariant()}-{i:00}", $"{name} {i}", price))
        ];
        db.CatalogItems.AddRange(items);
        await db.SaveChangesAsync();
        return [.. items.Select(item => item.Id)];
    }
}
