using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class PromotionTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string PromotionsPage = "/head-office/promotions";
    private const string CreatePage = $"{PromotionsPage}/new";
    private const string BundlePage = $"{PromotionsPage}/new-bundle";
    private const string PromotionsApi = "/api/v1/staff/head-office/promotions";

    [Fact]
    public async Task Should_GiveTheRewardOnARepsOrder_When_HeadOfficeCreatesAFreeOffer()
    {
        Guid trigger = await AddProductAsync("Free offer SPF30", 10m), reward = await AddProductAsync("Free offer Aftersun", 8m);
        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        Assert.Contains($@"href=""{PromotionsPage}""", await office.GetStringAsync("/head-office/worklist"));

        // Each choice is a link that keeps the one before.
        string page = await ReadAsync(office, $"{CreatePage}?FindBuy=Free+offer+SPF30");
        Assert.Contains($"{CreatePage}?BuyProductId={trigger}", page);
        page = await ReadAsync(office, $"{CreatePage}?BuyProductId={trigger}&FindGet=Free+offer+Aftersun");
        Assert.Contains($"{CreatePage}?BuyProductId={trigger}&GetProductId={reward}", page);
        Assert.Contains("More of the same product", page);
        string form = $"{CreatePage}?BuyProductId={trigger}&GetProductId={reward}";
        page = await ReadAsync(office, form);

        string refused = await PostPageAsync(office, form, page,
            Terms("Summer Aftersun", "0", "1.5", ("Reward", "Discounted"), ("RewardPrice", "8"), ("MaxRepeats", "0")));
        Assert.Contains("Enter a whole number from 1 to 99999.", refused);
        Assert.Contains($"Enter a price above zero and below the Base Price, {8m:C}, with", refused);
        Assert.Contains("Enter a whole number from 1 to 9999, or leave it empty.", refused);
        Assert.Contains(@"value=""Summer Aftersun""", refused);

        using HttpResponseMessage created = await PostAsync(office, form, page,
            Terms(" Summer Aftersun ", "10", "2", ("Reward", "Free"), ("RewardPrice", "ignored"), ("MaxRepeats", "3")));
        Assert.Equal(PromotionsPage, created.Headers.Location!.OriginalString);
        string list = await ReadAsync(office, PromotionsPage);
        Assert.Contains("Summer Aftersun is live.", list);
        Assert.Contains("Buy 10 Free offer SPF30, get 2 Free offer Aftersun free", list);
        Assert.Contains("At most 3 times on one Order", list);
        Assert.Contains("A live promotion already has this name.",
            await PostPageAsync(office, form, page, Terms("summer aftersun", "10", "2", ("Reward", "Free"))));

        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        string order = await StartAsync(browser, location, trigger, "20"), review = $"{order}?tab=review";
        string draft = await ReadAsync(browser, review);
        Assert.Contains("Offers on this Order", draft);
        Assert.Contains("4 Free offer Aftersun free", draft);
        Assert.Contains($"4 free with an offer: <strong>{0m:C}</strong>", draft);
        Assert.Contains("Review order (1)", draft);
        Assert.Contains($"Total without tax: <strong>{200m:C}</strong>", draft);
        Assert.Contains("Submitting fixes these prices and offers", draft);

        // What the page sends says which offers the rep saw.
        (string, string)[] lines =
        [
            ("Reviewed[0].ProductId", trigger.ToString()), ("Reviewed[0].Quantity", "20"), ("Reviewed[0].UnitPrice", "10.00")
        ];
        string offers = draft[draft.IndexOf("ReviewedOffers[0].PromotionId", StringComparison.Ordinal)..];
        string promotion = offers.Split(@"value=""")[1].Split('"')[0];
        await PostAsync(browser, $"{order}?handler=Submit&tab=review", draft, lines);
        Assert.Contains("Submit Order", await ReadAsync(browser, review));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, $"{order}?handler=Submit&tab=review", draft, [
            .. lines, ("ReviewedOffers[0].PromotionId", promotion), ("ReviewedOffers[0].Quantity", "4"),
            ("ReviewedOffers[0].Discount", "0")]));

        foreach (string saved in new[]
                 {
                     await ReadAsync(browser, $"{order}/details"),
                     await ReadAsync(office, $"/head-office/orders/{order.Split('/')[^1]}")
                 })
        {
            Assert.Contains($"4 free with an offer: <strong>{0m:C}</strong>", saved);
            Assert.Contains("Summer Aftersun", saved);
        }

        // Ending it asks first, and leaves the submitted order alone.
        Assert.Contains("You can't undo this", await ReadAsync(office, $"{PromotionsPage}?end={promotion}"));
        await AssertStatusAsync(HttpStatusCode.Redirect,
            PostAsync(office, $"{PromotionsPage}?handler=End", list, ("End", promotion)));
        Assert.DoesNotContain("Buy 10 Free offer SPF30", await ReadAsync(office, PromotionsPage));
        Assert.Contains("4 free with an offer", await ReadAsync(browser, $"{order}/details"));
    }

    [Fact]
    public async Task Should_TakeTheDiscountOffAndExplainWhyNoOtherApplies_When_TheRewardHasALowerPrice()
    {
        Guid trigger = await AddProductAsync("Half price SPF30", 10m), reward = await AddProductAsync("Half price Aftersun", 8m);
        await CreateAsync(new
        {
            name = "Half price", triggerProductId = trigger, triggerQuantity = 10, rewardProductId = reward,
            rewardQuantity = 2, rewardPrice = 5
        });
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<RepAllowanceStore>()
                .SetAsync(new StaffMember(rep.Subject, "Rep", null), new Allowances(20m, 0));
        using HttpClient browser = site.Browser(rep);
        string order = await StartAsync(browser, location, trigger, "10"), review = $"{order}?tab=review";
        string draft = await ReadAsync(browser, review);
        Assert.Contains($"Add up to 2 Half price Aftersun at {5m:C} each", draft);

        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, $"{order}?handler=Set&productId={reward}", draft, ("OrderQuantity", "3")));
        draft = await ReadAsync(browser, review);
        Assert.Contains($"2 Half price Aftersun at {5m:C} each: <strong>{6m:C} off</strong>", draft);
        Assert.Contains($"Taken off by offers: <strong>{6m:C}</strong>", draft);
        Assert.Contains($"Total without tax: <strong>{118m:C}</strong>", draft);
        const string explanation = "This product is part of an offer on this Order, and an offer can't be combined with another discount.";
        Assert.Contains(explanation, draft);
        Assert.Contains(explanation, await PostPageAsync(browser, $"{order}?handler=Override&tab=review&priceFor={trigger}",
            draft, ("OverridePrice", "9"), ("OverrideReason", "Loyal customer")));
    }

    [Fact]
    public async Task Should_BuyFromARange_When_HeadOfficeChoosesOne()
    {
        Guid reward = await AddProductAsync("Range reward", 8m), member = await AddProductAsync("Range member", 8m);
        int range;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            range = (await scope.ServiceProvider.GetRequiredService<ProductRangeStore>()
                .CreateAsync("Offer range", new HashSet<Guid> { member })).Range!.Id;
        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        Assert.Contains($@"<option value=""{range}"">Offer range</option>", await ReadAsync(office, CreatePage));
        string form = $"{CreatePage}?BuyRangeId={range}&GetProductId={reward}";
        string page = await ReadAsync(office, form);
        Assert.Contains("Any products from Offer range", page);

        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(office, form, page, Terms("Mixed", "6", "1", ("Reward", "Free"))));
        Assert.Contains("Buy 6 from Offer range, get 1 Range reward free", await ReadAsync(office, PromotionsPage));

        // The form asked for the quantities in units that the products no longer have.
        Assert.Contains("nothing was saved", await PostPageAsync(
            office, form, page, ("Name", "Other"), ("BuyQuantity", "6"), ("BuyUnit", "Each"), ("GetQuantity", "1"),
            ("GetUnit", "Kilogram"), ("Reward", "Free")));
        await AssertStatusAsync(HttpStatusCode.NotFound, office.GetAsync($"{CreatePage}?BuyRangeId=99999"));
        await AssertStatusAsync(HttpStatusCode.NotFound, office.GetAsync($"{CreatePage}?BuyProductId={Guid.NewGuid()}"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, office.GetAsync($"{form}&BuyProductId={member}"));
    }

    [Fact]
    public async Task Should_TakeTheSavingOffARepsOrder_When_ItHasAWholeBundle()
    {
        Guid spf30 = await AddProductAsync("Bundle SPF30", 10m), aftersun = await AddProductAsync("Bundle Aftersun", 8m),
            balm = await AddProductAsync("Bundle Lip Balm", 6m);
        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        Assert.Contains($@"href=""{BundlePage}""", await ReadAsync(office, PromotionsPage));
        Assert.Contains("Choose at least 2 products.", await ReadAsync(office, BundlePage));

        // Each product that is chosen joins those before it, and cannot be chosen twice.
        string page = await ReadAsync(office, $"{BundlePage}?Products={spf30}&Find=Bundle+");
        Assert.Contains($"{BundlePage}?Products={spf30},{aftersun}", Uri.UnescapeDataString(page));
        Assert.DoesNotContain($"{spf30},{spf30}", Uri.UnescapeDataString(page));
        Assert.DoesNotContain("The offer", page);
        string form = $"{BundlePage}?Products={spf30},{aftersun},{balm}";
        page = await ReadAsync(office, form);
        Assert.Contains($"{BundlePage}?Products={spf30},{balm}", Uri.UnescapeDataString(page));

        Assert.Contains("Enter a whole number, 1 or more",
            await PostPageAsync(office, form, page, Bundle("Summer Starter", "18", (spf30, "1"), (aftersun, "1.5"), (balm, "1"))));
        string refused = await PostPageAsync(
            office, form, page, Bundle("Summer Starter", "24", (spf30, "1"), (aftersun, "1"), (balm, "1")));
        Assert.Contains($"Enter less than {24m:C}, which is what", refused);
        Assert.Contains(@"value=""Summer Starter""", refused);
        (string, string)[] terms = Bundle("Summer Starter", "18.00", (spf30, "1"), (aftersun, "1"), (balm, "1"));
        Assert.Contains("nothing was saved", await PostPageAsync(
            office, form, page, [.. terms.Select(field => field.Item1 == "Items[1].Unit" ? (field.Item1, "Litre") : field)]));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(office, form, page, terms));
        string list = await ReadAsync(office, PromotionsPage);
        Assert.Contains("Summer Starter is live.", list);
        Assert.Contains($"1 Bundle Aftersun + 1 Bundle Lip Balm + 1 Bundle SPF30 for {18m:C}", list);
        Assert.Contains("A live promotion already has this name.", await PostPageAsync(office, form, page, terms));

        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        string order = await StartAsync(browser, location, spf30, "2"), review = $"{order}?tab=review";
        string draft = await ReadAsync(browser, review);
        foreach (Guid product in new[] { aftersun, balm })
        {
            Assert.DoesNotContain("Offers on this Order", draft);
            await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
                browser, $"{order}?handler=Set&productId={product}", draft, ("OrderQuantity", "1")));
            draft = await ReadAsync(browser, review);
        }

        Assert.Contains($"1 set for {18m:C}: <strong>{6m:C} off</strong>", draft);
        Assert.Contains($"Total without tax: <strong>{28m:C}</strong>", draft);

        string offers = draft[draft.IndexOf("ReviewedOffers[0].PromotionId", StringComparison.Ordinal)..];
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, $"{order}?handler=Submit&tab=review", draft, [
            ("Reviewed[0].ProductId", $"{spf30}"), ("Reviewed[0].Quantity", "2"), ("Reviewed[0].UnitPrice", "10.00"),
            ("Reviewed[1].ProductId", $"{aftersun}"), ("Reviewed[1].Quantity", "1"), ("Reviewed[1].UnitPrice", "8.00"),
            ("Reviewed[2].ProductId", $"{balm}"), ("Reviewed[2].Quantity", "1"), ("Reviewed[2].UnitPrice", "6.00"),
            ("ReviewedOffers[0].PromotionId", offers.Split(@"value=""")[1].Split('"')[0]),
            ("ReviewedOffers[0].Quantity", "1"), ("ReviewedOffers[0].Discount", "6.00")]));
        foreach (string saved in new[]
                 {
                     await ReadAsync(browser, $"{order}/details"),
                     await ReadAsync(office, $"/head-office/orders/{order.Split('/')[^1]}")
                 })
        {
            Assert.Contains($"1 set for {18m:C}: <strong>{6m:C} off</strong>", saved);
            Assert.Contains($"{28m:C}", saved);
        }

        // A set that lost a product at the cut-off is not a full set any more.
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            int orderId = int.Parse(order.Split('/')[^1], CultureInfo.InvariantCulture);
            await db.LocationOrderLines.Where(line => line.OrderId == orderId && line.ProductId == balm).ExecuteDeleteAsync();
        }

        Assert.Contains("Its share for what could be supplied", await ReadAsync(browser, $"{order}/details"));
    }

    [Theory]
    [InlineData("not-an-id")]
    [InlineData("00000000-0000-0000-0000-000000000001,00000000-0000-0000-0000-000000000001")]
    public async Task Should_RefuseTheAddress_When_ItIsNotAListOfDifferentProducts(string products)
    {
        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        await AssertStatusAsync(HttpStatusCode.BadRequest, office.GetAsync($"{BundlePage}?Products={products}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, office.GetAsync($"{BundlePage}?Products={Guid.NewGuid()}"));
    }

    [Fact]
    public async Task Should_RefuseABundle_When_TheRequestIsNotOne()
    {
        Guid first = await AddProductAsync("Refused bundle A", 8m), second = await AddProductAsync("Refused bundle B", 8m);
        object one = new { productId = first, quantity = 1 }, two = new { productId = second, quantity = 1 };
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        foreach (object body in new object[]
                 {
                     new { name = "", price = 5, items = new[] { one, two } },
                     new { name = "A", price = 5 },
                     new { name = "A", price = 5, items = new[] { one } },
                     new { name = "A", price = 5, items = new[] { one, one } },
                     new { name = "A", price = 5, items = new[] { one, null } },
                     new { name = "A", price = 0, items = new[] { one, two } },
                     new { name = "A", price = 16, items = new[] { one, two } },
                     new { name = "A", price = 5, items = new[] { one, new { productId = second, quantity = 0 } } }
                 })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync($"{PromotionsApi}/bundles", body));
    }

    [Fact]
    public async Task Should_RefuseTerms_When_TheRequestIsNotAnOffer()
    {
        Guid product = await AddProductAsync("Refused offer", 8m);
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        foreach (object body in new object[]
                 {
                     new { name = "", triggerProductId = product, triggerQuantity = 10, rewardProductId = product, rewardQuantity = 1 },
                     new { name = "A", triggerQuantity = 10, rewardProductId = product, rewardQuantity = 1 },
                     new { name = "A", triggerProductId = product, triggerRangeId = 1, triggerQuantity = 10, rewardProductId = product, rewardQuantity = 1 },
                     new { name = "A", triggerProductId = product, triggerQuantity = 0, rewardProductId = product, rewardQuantity = 1 },
                     new { name = "A", triggerProductId = product, triggerQuantity = 10, rewardProductId = product, rewardQuantity = 0 },
                     new { name = "A", triggerProductId = product, triggerQuantity = 10, rewardProductId = product, rewardQuantity = 1, rewardPrice = 0 },
                     new { name = "A", triggerProductId = product, triggerQuantity = 10, rewardProductId = product, rewardQuantity = 1, maxRepeats = 10_000 }
                 })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(PromotionsApi, body));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.PostAsync($"{PromotionsApi}/99999/end", null));
    }

    [Theory]
    [InlineData(StaffRoles.Rep)]
    [InlineData(StaffRoles.Manager)]
    public async Task Should_RefuseEveryRequest_When_CallerIsNotHeadOffice(string role)
    {
        StaffSite.Account account = site.CreateAccount([role]);
        using HttpClient browser = site.Browser(account), api = site.Api(account);
        foreach (string page in new[] { PromotionsPage, CreatePage, BundlePage })
            await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(page));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(PromotionsApi));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PostAsJsonAsync(PromotionsApi, new { name = "Refused" }));
        await AssertStatusAsync(HttpStatusCode.Forbidden,
            api.PostAsJsonAsync($"{PromotionsApi}/bundles", new { name = "Refused" }));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PostAsync($"{PromotionsApi}/1/end", null));
    }

    private static (string, string)[] Terms(string name, string buy, string get, params (string, string)[] more) =>
        [("Name", name), ("BuyQuantity", buy), ("BuyUnit", "Each"), ("GetQuantity", get), ("GetUnit", "Each"), .. more];

    private static (string, string)[] Bundle(string name, string price, params (Guid Product, string Quantity)[] items) =>
    [
        ("Name", name), ("Price", price),
        .. items.SelectMany((item, i) => new[]
        {
            ($"Items[{i}].ProductId", $"{item.Product}"), ($"Items[{i}].Unit", "Each"), ($"Items[{i}].Quantity", item.Quantity)
        })
    ];

    private async Task CreateAsync(object promotion)
    {
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        await AssertStatusAsync(HttpStatusCode.Created, api.PostAsJsonAsync(PromotionsApi, promotion));
    }

    private static async Task<string> StartAsync(HttpClient browser, int location, Guid product, string quantity)
    {
        string orders = $"/rep/locations/{location}/orders";
        using HttpResponseMessage started = await PostAsync(
            browser, $"{orders}?handler=Set&productId={product}", await ReadAsync(browser, orders),
            ("SubmissionId", Guid.NewGuid().ToString()), ("OrderQuantity", quantity));
        return started.Headers.Location!.OriginalString.Split('?')[0];
    }

    private async Task<Guid> AddProductAsync(string name, decimal price)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<CatalogStore>()
            .TryAddAsync(name.ToUpperInvariant().Replace(' ', '-'), name, price)).Item!.Id;
    }
}
