using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class PromotionTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string PromotionsPage = "/head-office/promotions";
    private const string CreatePage = $"{PromotionsPage}/new";
    private const string BundlePage = $"{PromotionsPage}/new-bundle";
    private const string MixPage = $"{PromotionsPage}/new-mix-and-match";
    private const string ThresholdPage = $"{PromotionsPage}/new-spend-threshold";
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
        Assert.Contains("A live or scheduled promotion already has this name.",
            await PostPageAsync(office, form, page, Terms("summer aftersun", "10", "2", ("Reward", "Free"))));

        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        string order = await StartAsync(browser, location, trigger, "20"), review = $"{order}?tab=review";
        string draft = await ReadAsync(browser, review);
        Assert.Contains("Offers on this Order", draft);
        Assert.Contains("4 Free offer Aftersun free", draft);
        Assert.Contains($"4 free with an offer: <strong>{0m:C}</strong>", draft);
        Assert.Contains(@"<div class=""source"">Offer: Summer Aftersun</div>", draft);
        Assert.Contains("Buy 10 Free offer SPF30, get 2 Free offer Aftersun free. This offer counts for the whole Order", draft);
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

        // The rep still sees it while they can change the submitted order.
        foreach (string tab in new[] { "review", "pad" })
            Assert.Contains("Offer: Summer Aftersun", await ReadAsync(browser, $"{order}?tab={tab}"));

        // Ending it asks first, and leaves the submitted order alone.
        Assert.Contains("You can't undo this", await ReadAsync(office, $"{PromotionsPage}?end={promotion}"));
        await AssertStatusAsync(HttpStatusCode.Redirect,
            PostAsync(office, $"{PromotionsPage}?handler=End", list, ("End", promotion)));
        Assert.DoesNotContain("Buy 10 Free offer SPF30", await ReadAsync(office, PromotionsPage));
        Assert.Contains("4 free with an offer", await ReadAsync(browser, $"{order}/details"));
    }

    [Fact]
    public async Task Should_ShowTheOffersWhileACallIsRecorded_When_ItsOrderEarnsThem()
    {
        Guid trigger = await AddProductAsync("Call offer SPF30", 10m), reward = await AddProductAsync("Call offer Aftersun", 8m);
        Guid balm = await AddProductAsync("Call offer Balm", 5m);
        await CreateAsync(new
        {
            name = "Call summer", triggerProductId = trigger, triggerQuantity = 10, rewardProductId = reward,
            rewardQuantity = 2
        });
        await CreateAsync(new
        {
            name = "Call set", price = 11,
            items = new[] { new { productId = reward, quantity = 1 }, new { productId = balm, quantity = 1 } }
        }, "bundles");
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{location}/calls/new";
        List<(string, string)> call =
        [
            ("SubmissionId", $"{Guid.NewGuid()}"), ("Channel", "InPerson"),
            ("Stock[0].ProductId", $"{trigger}"), ("Stock[0].IsLow", "true"), ("Stock[0].Count", "1")
        ];
        string html = await PostPageAsync(browser, $"{page}?handler=Edit", await ReadAsync(browser, page), [.. call]);
        Assert.DoesNotContain(@"id=""offers""", html);

        // Close to an offer, and then far enough.
        html = await PostPageAsync(browser, SetOrder(trigger), html, [.. call, ("OrderQuantity", "8")]);
        Assert.Contains($"Add 2 more Call offer SPF30 to get 2 Call offer Aftersun free, worth {16m:C}", html);
        Assert.Contains($@"formaction=""{page}?productId={trigger}&handler=Order#order-{trigger}"">Change Call offer SPF30</button>", html);
        Assert.DoesNotContain("Offer: Call summer", html);
        call.AddRange([("Order[0].ProductId", $"{trigger}"), ("Order[0].Quantity", "8")]);
        html = await PostPageAsync(browser, SetOrder(trigger), html, [.. call, ("OrderQuantity", "12")]);
        call[^1] = ("Order[0].Quantity", "12");
        Assert.Contains($"Offers save the Customer <strong>{16m:C}</strong> on this Order.", html);
        Assert.Contains($"<span>2 Call offer Aftersun free: <strong>worth {16m:C}</strong></span>", html);
        Assert.Contains(@"<div class=""source"">Offer: Call summer, on 10 of 12</div>", html);

        // An offer can need a product that is not on the Call yet.
        html = await PostPageAsync(browser, SetOrder(balm), html, [.. call, ("OrderQuantity", "1")]);
        call.AddRange([("Order[1].ProductId", $"{balm}"), ("Order[1].Quantity", "1")]);
        Assert.Contains($@"<li id=""order-{balm}"">", html);
        Assert.Contains(">Add Call offer Aftersun</button>", html);
        string popover = await PostPageAsync(browser, $"{page}?handler=Order&productId={reward}", html, [.. call]);
        Assert.Contains($@"id=""order-{reward}""", popover[popover.IndexOf("<dialog", StringComparison.Ordinal)..]);
        Assert.Contains("Offers on this Order", popover);
        html = await PostPageAsync(browser, SetOrder(reward), popover, [.. call, ("OrderQuantity", "1")]);
        call.AddRange([("Order[2].ProductId", $"{reward}"), ("Order[2].Quantity", "1")]);
        Assert.Contains($"<strong>{2m:C} off</strong>", html);
        Assert.Contains($"Offers save the Customer <strong>{18m:C}</strong> on this Order.", html);
        string refused = await PostPageAsync(browser, $"{page}?handler=Order&productId={Guid.NewGuid()}", html, [.. call]);
        Assert.Contains("that product can no longer be ordered here", refused);
        Assert.DoesNotContain("<dialog", refused);

        string summary = await PostPageAsync(browser, page, html, [.. call]);
        Assert.Contains("<dt>Offers on this Order</dt>", summary);
        Assert.Contains($"Call summer: <strong>2 Call offer Aftersun free, worth {16m:C}</strong>", summary);
        Assert.Contains($"{2m:C} off</strong>", summary);

        // The offers are extra, so the Call goes on without them.
        using (new ApiFailure(site, $"/api/v1/staff/rep/locations/{location}/orders/offers"))
            foreach (string path in new[] { page, $"{page}?handler=Edit" })
            {
                string without = await PostPageAsync(browser, path, html, [.. call]);
                Assert.Contains("The offers on this Order can't be shown right now.", without);
                Assert.DoesNotContain("Offers on this Order", without);
            }

        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, page, summary, [.. call, ("confirmed", "true")]));
        string hub = await ReadAsync(browser, $"/rep/locations/{location}");
        string draft = await ReadAsync(browser, $"/rep/locations/{location}/orders/{OrderOn(hub)}?tab=review");
        Assert.Contains($"Offers save the Customer <strong>{18m:C}</strong> on this Order.", draft);

        string SetOrder(Guid product) => $"{page}?handler=SetOrder&productId={product}";
        static string OrderOn(string hub) => hub.Split("/orders/")[1].Split('"', '?', '#')[0];
    }

    [Fact]
    public async Task Should_RefuseToFindOffers_When_TheLinesOrTheLocationAreWrong()
    {
        Guid product = await AddProductAsync("Offers refused", 10m);
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        (StaffSite.Account other, _) = await site.AddRepAsync();
        string offers = $"/api/v1/staff/rep/locations/{location}/orders/offers";
        object line = new { productId = product, quantity = 2, unit = "Each" };
        using HttpClient api = site.Api(rep);
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync(offers, new { lines = new[] { line } }));
        foreach (object?[] lines in new object?[][]
                 {
                     [], [null], [line, line], [new { productId = product, quantity = 1.5, unit = "Each" }],
                     [new { productId = product, quantity = 0, unit = "Each" }]
                 })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(offers, new { lines }));
        using HttpClient theirs = site.Api(other);
        await AssertStatusAsync(HttpStatusCode.NotFound, theirs.PostAsJsonAsync(offers, new { lines = new[] { line } }));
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
    public async Task Should_ShowWhatIsWithinReachAndWhatIsLost_When_ARepChangesQuantities()
    {
        Guid trigger = await AddProductAsync("Reach SPF30", 10m), reward = await AddProductAsync("Reach Aftersun", 8m),
            other = await AddProductAsync("Reach Balm", 5m);
        await CreateAsync(new
        {
            name = "Reach summer", triggerProductId = trigger, triggerQuantity = 10, rewardProductId = reward, rewardQuantity = 2
        });
        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string bundle = $"{BundlePage}?Products={trigger},{other}";
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(office, bundle, await ReadAsync(office, bundle),
            Bundle("Reach pair", "14", (trigger, "1"), (other, "1"))));
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        string order = await StartAsync(browser, location, trigger, "8"), pad = $"{order}?tab=pad";

        string page = await ReadAsync(browser, pad);
        Assert.Contains("Within reach", page);
        Assert.Contains($"Add 2 more Reach SPF30 to get 2 Reach Aftersun free, worth {16m:C}", page);
        Assert.Contains($"Add 1 Reach Balm to get 1 set for {14m:C}, saving {1m:C}", page);
        Assert.Contains("Change Reach SPF30", page);

        // The link for a product that is not on the order opens its popover on the order pad.
        string add = page[..page.IndexOf(">Add Reach Balm<", StringComparison.Ordinal)].Split(@"href=""")[^1].Split('"')[0];
        Assert.Contains(@"id=""popover""", await ReadAsync(browser, add));

        page = await SetAsync("10", null);
        Assert.Contains($"Offers save the Customer <strong>{16m:C}</strong> on this Order.", page);
        Assert.Contains($"2 Reach Aftersun free: <strong>worth {16m:C}</strong>", page);
        Assert.DoesNotContain("no longer applies", page);

        Assert.Contains("to get another 2 Reach Aftersun free", await SetAsync("16", null));

        // The alert is where the page opens, and goes away again.
        const string lost = "Reach summer no longer applies. The Order had 2 Reach Aftersun free.";
        Assert.Contains(lost, await SetAsync("9", "offers"));
        page = await ReadAsync(browser, pad);
        Assert.DoesNotContain("no longer applies", page);
        Assert.Contains("Add 1 more Reach SPF30", page);

        async Task<string> SetAsync(string quantity, string? fragment)
        {
            using HttpResponseMessage changed = await PostAsync(
                browser, $"{order}?handler=Set&tab=pad&productId={trigger}", page, ("OrderQuantity", quantity));
            string address = changed.Headers.Location!.OriginalString;
            Assert.EndsWith($"#{fragment ?? $"product-{trigger}"}", address);
            return await ReadAsync(browser, address.Split('#')[0]);
        }
    }

    [Fact]
    public async Task Should_PromiseNoSavingFromAQuantityBreak_When_AnOfferUsesTheLine()
    {
        Guid product = await AddProductAsync("Prompted SPF30", 10m), reward = await AddProductAsync("Prompted Aftersun", 8m);
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            db.Add(new QuantityBreak { ProductId = product, Unit = UnitOfMeasure.Each, FromQuantity = 10m, Price = 8m });
            await db.SaveChangesAsync();
        }

        await CreateAsync(new
        {
            name = "Prompted", triggerProductId = product, triggerQuantity = 6, rewardProductId = reward, rewardQuantity = 1
        });
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        string order = await StartAsync(browser, location, product, "5"), review = $"{order}?tab=review";
        string prompt = $"more for {8m:C} each", saving = $"{prompt} — save {20m:C} on 10";
        string page = await ReadAsync(browser, review);
        Assert.Contains($"5 {saving}", page);

        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, $"{order}?handler=Set&tab=review&productId={product}", page, ("OrderQuantity", "6")));
        page = await ReadAsync(browser, $"{review}&productId={product}");
        Assert.Contains($"4 {prompt}", page);
        Assert.Contains(@"id=""break-prompts""", page);
        Assert.DoesNotContain(saving, page);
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
        Assert.Contains("A live or scheduled promotion already has this name.", await PostPageAsync(office, form, page, terms));

        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        string order = await StartAsync(browser, location, spf30, "2"), review = $"{order}?tab=review";
        string draft = await ReadAsync(browser, review);
        foreach (Guid product in new[] { aftersun, balm })
        {
            Assert.DoesNotContain($"1 set for {18m:C}: <strong>", draft);
            await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
                browser, $"{order}?handler=Set&productId={product}", draft, ("OrderQuantity", "1")));
            draft = await ReadAsync(browser, review);
        }

        Assert.Contains($"1 set for {18m:C}: <strong>{6m:C} off</strong>", draft);
        Assert.Contains($"Total without tax: <strong>{28m:C}</strong>", draft);
        Assert.Contains("Offer: Summer Starter, on 1 of 2", draft);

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

    [Fact]
    public async Task Should_MatchTheDearestOnARepsOrder_When_HeadOfficeCreatesAMixFromARange()
    {
        (Guid Id, string Price)[] products =
        [
            (await AddProductAsync("Mix A", 12m), "12.00"), (await AddProductAsync("Mix B", 11m), "11.00"),
            (await AddProductAsync("Mix C", 10m), "10.00"), (await AddProductAsync("Mix D", 6m), "6.00")
        ];
        int range = await AddRangeAsync("Suncare Range", [.. products.Select(product => product.Id)]);
        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        Assert.Contains($@"href=""{MixPage}""", await ReadAsync(office, PromotionsPage));
        Assert.Contains($@"<option value=""{range}"">Suncare Range</option>", await ReadAsync(office, MixPage));
        string form = $"{MixPage}?RangeId={range}", page = await ReadAsync(office, form);
        Assert.Contains("What is in it can change", page);

        string refused = await PostPageAsync(office, form, page, Mix("Suncare 3", "1", "0"));
        Assert.Contains("Enter a whole number from 2 to 999.", refused);
        Assert.Contains("Enter a price above zero, such as 25.00", refused);
        Assert.Contains(@"value=""Suncare 3""", refused);
        Assert.Contains("Enter less than 3 of the dearest product cost",
            await PostPageAsync(office, form, page, Mix("Suncare 3", "3", "36")));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(office, form, page, Mix("Suncare 3", "3", "25.00")));
        string list = await ReadAsync(office, PromotionsPage);
        Assert.Contains("Suncare 3 is live.", list);
        Assert.Contains($"Any 3 from Suncare Range for {25m:C}", list);
        Assert.Contains("For every 3 on an Order, starting with the highest prices", list);
        Assert.Contains("A live or scheduled promotion already has this name.",
            await PostPageAsync(office, form, page, Mix("suncare 3", "3", "25.00")));

        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        string order = await StartAsync(browser, location, products[0].Id, "1"), review = $"{order}?tab=review";
        string draft = await ReadAsync(browser, review);
        foreach ((Guid id, _) in products[1..])
        {
            await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
                browser, $"{order}?handler=Set&productId={id}", draft, ("OrderQuantity", "1")));
            draft = await ReadAsync(browser, review);
        }

        Assert.Contains($"3 for {25m:C}: <strong>{8m:C} off</strong>", draft);
        Assert.Contains($"Total without tax: <strong>{31m:C}</strong>", draft);

        string offers = draft[draft.IndexOf("ReviewedOffers[0].PromotionId", StringComparison.Ordinal)..];
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, $"{order}?handler=Submit&tab=review", draft, [
            .. products.SelectMany((product, i) => new[]
            {
                ($"Reviewed[{i}].ProductId", $"{product.Id}"), ($"Reviewed[{i}].Quantity", "1"),
                ($"Reviewed[{i}].UnitPrice", product.Price)
            }),
            ("ReviewedOffers[0].PromotionId", offers.Split(@"value=""")[1].Split('"')[0]),
            ("ReviewedOffers[0].Quantity", "1"), ("ReviewedOffers[0].Discount", "8.00")]));
        foreach (string saved in new[]
                 {
                     await ReadAsync(browser, $"{order}/details"),
                     await ReadAsync(office, $"/head-office/orders/{order.Split('/')[^1]}")
                 })
        {
            Assert.Contains($"3 for {25m:C}: <strong>{8m:C} off</strong>", saved);
            Assert.Contains($"{31m:C}", saved);
        }
    }

    [Fact]
    public async Task Should_ChooseFromAListOrACategory_When_HeadOfficeCreatesAMix()
    {
        Guid first = await AddProductAsync("Listed A", 12m), second = await AddProductAsync("Listed B", 11m),
            loose = await AddProductAsync("Listed loose", 9m);
        int category;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            category = (await scope.ServiceProvider.GetRequiredService<CategoryStore>().AddAsync("Mix category", null)).Category!.Id;
            await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().CatalogItems.Where(item => item.Id == loose)
                .ExecuteUpdateAsync(item => item.SetProperty(i => i.Unit, UnitOfMeasure.Kilogram));
        }

        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string page = await ReadAsync(office, $"{MixPage}?Products={first}&Find=Listed");
        Assert.Contains($"{MixPage}?Products={first},{second}", Uri.UnescapeDataString(page));
        Assert.DoesNotContain("The offer", page);

        // A product sold by weight has to come out again before there is an offer.
        string withLoose = $"{MixPage}?Products={first},{second},{loose}";
        page = await ReadAsync(office, withLoose);
        Assert.Contains("only counts products sold as Each", page);
        Assert.DoesNotContain("The offer", page);
        Assert.Contains("Nothing was saved.", await PostPageAsync(office, withLoose, page, Mix("Listed", "2", "20")));

        string form = $"{MixPage}?Products={first},{second}";
        page = await ReadAsync(office, form);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(office, form, page, Mix("Listed", "2", "20")));
        Assert.Contains($"Any 2 from Listed A or Listed B for {20m:C}", await ReadAsync(office, PromotionsPage));

        Assert.Contains($@"<option value=""{category}"">Mix category</option>", await ReadAsync(office, MixPage));
        form = $"{MixPage}?CategoryId={category}";
        page = await ReadAsync(office, form);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(office, form, page, Mix("From category", "2", "20")));
        Assert.Contains($"Any 2 from Mix category for {20m:C}", await ReadAsync(office, PromotionsPage));

        await AssertStatusAsync(HttpStatusCode.BadRequest, office.GetAsync($"{form}&Products={first}"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, office.GetAsync($"{MixPage}?Products={first},{first}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, office.GetAsync($"{MixPage}?RangeId=99999"));
        await AssertStatusAsync(HttpStatusCode.NotFound, office.GetAsync($"{MixPage}?CategoryId=99999"));
    }

    [Fact]
    public async Task Should_RefuseAMix_When_TheRequestIsNotOne()
    {
        Guid first = await AddProductAsync("Refused mix A", 8m), second = await AddProductAsync("Refused mix B", 8m);
        Guid[] both = [first, second];
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        foreach (object body in new object[]
                 {
                     new { name = "", quantity = 3, price = 20, productIds = both },
                     new { name = "A", quantity = 3, price = 20 },
                     new { name = "A", quantity = 3, price = 20, productIds = both, rangeId = 1 },
                     new { name = "A", quantity = 3, price = 20, categoryId = 1, rangeId = 1 },
                     new { name = "A", quantity = 3, price = 20, productIds = new[] { first } },
                     new { name = "A", quantity = 3, price = 20, productIds = new[] { first, first } },
                     new { name = "A", quantity = 3, price = 20, productIds = Enumerable.Range(0, 21).Select(_ => Guid.NewGuid()) },
                     new { name = "A", quantity = 1, price = 5, productIds = both },
                     new { name = "A", quantity = 1000, price = 20, productIds = both },
                     new { name = "A", quantity = 3, price = 0, productIds = both },
                     new { name = "A", quantity = 3, price = 24, productIds = both }
                 })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync($"{PromotionsApi}/mix-and-match", body));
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
        foreach (string page in new[] { PromotionsPage, CreatePage, BundlePage, MixPage, ThresholdPage })
            await AssertStatusAsync(HttpStatusCode.Forbidden, browser.GetAsync(page));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(PromotionsApi));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync($"{PromotionsApi}/audience-choices"));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PostAsJsonAsync(PromotionsApi, new { name = "Refused" }));
        await AssertStatusAsync(HttpStatusCode.Forbidden,
            api.PostAsJsonAsync($"{PromotionsApi}/bundles", new { name = "Refused" }));
        await AssertStatusAsync(HttpStatusCode.Forbidden,
            api.PostAsJsonAsync($"{PromotionsApi}/mix-and-match", new { name = "Refused" }));
        await AssertStatusAsync(HttpStatusCode.Forbidden,
            api.PostAsJsonAsync($"{PromotionsApi}/spend-thresholds", new { name = "Refused" }));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PostAsync($"{PromotionsApi}/1/end", null));
    }

    // The other orders in this class stay below the threshold.
    [Fact]
    public async Task Should_TakeTheAmountOffTheWholeOrder_When_ItReachesTheThresholdBeforeTheRepsDiscount()
    {
        Guid product = await AddProductAsync("Threshold SPF30", 10m);
        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        Assert.Contains($@"href=""{ThresholdPage}""", await ReadAsync(office, PromotionsPage));
        string page = await ReadAsync(office, ThresholdPage);

        string refused = await PostPageAsync(office, ThresholdPage, page, Threshold("Spring", "0", "1.234"));
        Assert.Contains("Enter an amount above zero, such as 500.00", refused);
        Assert.Contains("Enter an amount above zero, such as 25.00", refused);
        Assert.Contains(@"value=""Spring""", refused);
        Assert.Contains("Enter less than the Customer must spend.",
            await PostPageAsync(office, ThresholdPage, page, Threshold("Spring", "500", "500")));
        Assert.Contains("Enter a name.", await PostPageAsync(office, ThresholdPage, page, Threshold("", "500", "25")));
        using HttpResponseMessage created =
            await PostAsync(office, ThresholdPage, page, Threshold(" Spring spend ", "500", "25.00"));
        Assert.Equal(PromotionsPage, created.Headers.Location!.OriginalString);
        string list = await ReadAsync(office, PromotionsPage);
        Assert.Contains("Spring spend is live.", list);
        Assert.Contains($"Spend {500m:C}, get {25m:C} off", list);
        Assert.Contains("A live or scheduled promotion already has this name.",
            await PostPageAsync(office, ThresholdPage, page, Threshold("spring SPEND", "500", "25")));

        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<RepAllowanceStore>()
                .SetAsync(new StaffMember(rep.Subject, "Rep", null), new Allowances(20m, 0));
        using HttpClient browser = site.Browser(rep);
        string order = await StartAsync(browser, location, product, "49"), review = $"{order}?tab=review";
        string draft = await ReadAsync(browser, review);
        Assert.Contains($"Add {10m:C} more for {25m:C} off", draft);
        Assert.DoesNotContain("Taken off by offers", draft);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, $"{order}?handler=Set&productId={product}", draft, ("OrderQuantity", "50")));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, $"{order}?handler=Override&tab=review&priceFor={product}", draft,
            ("OverridePrice", "9.50"), ("OverrideReason", "Loyal customer")));

        // 50 at 9.50 come to 475, and the order still reaches 500 at its own prices.
        draft = await ReadAsync(browser, review);
        Assert.Contains($"On the whole Order: <strong>{25m:C} off</strong>", draft);
        Assert.Contains($"Total without tax: <strong>{450m:C}</strong>", draft);
        string offers = draft[draft.IndexOf("ReviewedOffers[0].PromotionId", StringComparison.Ordinal)..];
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, $"{order}?handler=Submit&tab=review", draft, [
            ("Reviewed[0].ProductId", $"{product}"), ("Reviewed[0].Quantity", "50"), ("Reviewed[0].UnitPrice", "9.50"),
            ("ReviewedOffers[0].PromotionId", offers.Split(@"value=""")[1].Split('"')[0]),
            ("ReviewedOffers[0].Quantity", "1"), ("ReviewedOffers[0].Discount", "25.00")]));
        foreach (string saved in new[]
                 {
                     await ReadAsync(browser, $"{order}/details"),
                     await ReadAsync(office, $"/head-office/orders/{order.Split('/')[^1]}")
                 })
        {
            Assert.Contains($"On the whole Order: <strong>{25m:C} off</strong>", saved);
            Assert.Contains($"{475m:C}", saved);
            Assert.Contains($"Total without tax: <strong>{450m:C}</strong>", saved);
        }
    }

    // Each page keeps what was typed while the reader looks for customers.
    [Theory]
    [InlineData("offer")]
    [InlineData("bundle")]
    [InlineData("mix")]
    [InlineData("threshold")]
    public async Task Should_AskWhoItIsForAndWhen_When_HeadOfficeCreatesAnyPromotion(string kind)
    {
        string name = $"Reach {kind}";
        Guid one = await AddProductAsync($"{name} one", 10m), two = await AddProductAsync($"{name} two", 8m);
        (string form, (string, string)[] terms) = kind switch
        {
            "offer" => ($"{CreatePage}?BuyProductId={one}&GetProductId={two}", Terms(name, "10", "2", ("Reward", "Free"))),
            "bundle" => ($"{BundlePage}?Products={one},{two}", Bundle(name, "15", (one, "1"), (two, "1"))),
            "mix" => ($"{MixPage}?Products={one},{two}", Mix(name, "3", "20")),
            _ => (ThresholdPage, Threshold(name, "90000", "95")) // No other test takes as much off for less.
        };
        int customer, second;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            var customers = scope.ServiceProvider.GetRequiredService<CustomerStore>();
            customer = (await customers.AddAsync($"{name} Murphy"))!.Id;
            second = (await customers.AddAsync($"{name} Byrne"))!.Id;
        }

        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string page = await ReadAsync(office, form);
        Assert.Contains("Who is it for?", page);
        Assert.DoesNotContain($"{name} Murphy", page);

        page = await PostPageAsync(office, form, page, [
            .. terms, ("Name", ""), ("Step", "FindCustomers"), ("Reach.Audience", "Customers"),
            ("Reach.CustomerIds", $"{second}"), ("Reach.FindCustomer", $"{name} m")]);
        Assert.Contains($@"value=""{customer}"" /> {name} Murphy", page);
        Assert.Matches($@"value=""{second}"" checked[^>]*/> {name} Byrne", page);
        Assert.Contains($@"value=""{name}""", page);
        Assert.DoesNotContain("field-validation-error", page);

        string refused = await PostPageAsync(office, form, page, [
            .. terms, ("Reach.Audience", "Customers"), ("Reach.StartsOn", "2020-01-01"), ("Reach.EndsOn", "2019-01-01")]);
        Assert.Contains("Find and choose at least one Customer.", refused);
        Assert.Contains("The first day can't be in the past.", refused);
        Assert.Contains("The last day can't be before the first.", refused);
        Assert.Contains("Choose at least one Price Tier.",
            await PostPageAsync(office, form, page, [.. terms, ("Reach.Audience", "PriceTiers")]));

        DateOnly start = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10));
        string first = start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(office, form, page, [
            .. terms, ("Reach.Audience", "Customers"), ("Reach.CustomerIds", $"{customer}"),
            ("Reach.CustomerIds", $"{second}"), ("Reach.StartsOn", first), ("Reach.EndsOn", first)]));
        string scheduledPage = $"{PromotionsPage}?status=Scheduled";
        string scheduled = await ReadAsync(office, scheduledPage), day = start.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
        Assert.Contains($"{name} starts on {day}.", scheduled);
        Assert.DoesNotContain($"<strong>{name}</strong>", await ReadAsync(office, PromotionsPage));
        Assert.Contains($"<strong>{name}</strong>", scheduled);
        Assert.Contains($"From {day} to {day}", scheduled);
        Assert.Contains("<summary>For 2 Customers</summary>", scheduled);
        Assert.Contains($"{name} Byrne, {name} Murphy", scheduled);

        int promotion;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            promotion = await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Promotions
                .Where(p => p.Name == name).Select(p => p.Id).SingleAsync();
        Assert.Contains("It will never start. You can't undo this.", await ReadAsync(office, $"{scheduledPage}&end={promotion}"));
        using HttpResponseMessage cancelled = await PostAsync(
            office, $"{scheduledPage}&handler=End", scheduled, ("End", $"{promotion}"));
        Assert.Equal(scheduledPage, cancelled.Headers.Location!.OriginalString);
        Assert.DoesNotContain($"<strong>{name}</strong>", await ReadAsync(office, scheduledPage));
        string ended = await ReadAsync(office, $"{PromotionsPage}?status=Ended");
        Assert.Contains($"<strong>{name}</strong>", ended);
        Assert.Contains($"From {day} to {day}. Cancelled on ", ended);
    }

    [Fact]
    public async Task Should_ShowTheOfferToTheRep_When_TheCustomerHasItsPriceTier()
    {
        Guid product = await AddProductAsync("Tier offer SPF30", 10m);
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        int tier, customer;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            tier = (await scope.ServiceProvider.GetRequiredService<PriceTierStore>().AddAsync("Offer tier", null))!.Id;
            customer = await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Locations
                .Where(l => l.Id == location).Select(l => l.CustomerId).SingleAsync();
        }

        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string form = $"{CreatePage}?BuyProductId={product}&GetProductId={product}", page = await ReadAsync(office, form);
        Assert.Contains($@"value=""{tier}"" /> Offer tier", page);

        // Enter sends the first button, which searches. Without a search it creates the promotion.
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(office, form, page, [
            .. Terms("Tier offer", "10", "2", ("Reward", "Free")), ("Step", "FindCustomers"),
            ("Reach.Audience", "PriceTiers"), ("Reach.TierIds", $"{tier}")]));
        string list = await ReadAsync(office, PromotionsPage);
        Assert.Contains("Tier offer is live.", list);
        Assert.Contains("For Customers with a Price Tier: Offer tier", list);
        Assert.Contains("until you end it", list);

        using HttpClient browser = site.Browser(rep);
        string review = $"{await StartAsync(browser, location, product, "10")}?tab=review";
        Assert.DoesNotContain("Offers on this Order", await ReadAsync(browser, review));
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            Assert.Equal(SetCustomerPriceTiersStatus.Saved, await scope.ServiceProvider
                .GetRequiredService<CustomerPriceTierStore>().SetAsync(customer, [tier], []));
        Assert.Contains("2 Tier offer SPF30 free", await ReadAsync(browser, review));
    }

    [Fact]
    public async Task Should_FlagIt_When_AProductThatItNeedsIsUnavailable()
    {
        Guid bought = await AddProductAsync("Flagged SPF30", 10m), reward = await AddProductAsync("Flagged Aftersun", 8m);
        await CreateAsync(new
        {
            name = "Flagged offer", triggerProductId = bought, triggerQuantity = 10, rewardProductId = reward, rewardQuantity = 2
        });
        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string list = await ReadAsync(office, PromotionsPage);
        Assert.Contains("Buy X Get Y · 2 products", OfferIn(list));
        Assert.DoesNotContain("Cannot apply", OfferIn(list));

        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().CatalogItems
                .Where(item => item.Id == bought || item.Id == reward)
                .ExecuteUpdateAsync(item => item.SetProperty(i => i.MarkedAs, ProductAvailability.TemporarilyUnavailable));
        list = await ReadAsync(office, $"{PromotionsPage}?status=Live");
        Assert.Contains("no new Order can earn the promotion", list);
        Assert.Matches(
            $@"<strong>Cannot apply:</strong>\s*<a href=""/head-office/products/{reward}"">Flagged Aftersun</a>\s*and " +
            $@"<a href=""/head-office/products/{bought}"">Flagged SPF30</a>\s*can't be ordered now\.", OfferIn(list));

        static string OfferIn(string page) => page.Split("<strong>Flagged offer</strong>")[1].Split("</li>")[0];
    }

    [Fact]
    public async Task Should_RefuseTheList_When_ItsStatusIsNotOne()
    {
        StaffSite.Account account = site.CreateAccount([StaffRoles.HeadOffice]);
        using HttpClient office = site.Browser(account), api = site.Api(account);
        foreach (string query in new[] { "status=live", "status=Draft", "after=x" })
            await AssertStatusAsync(HttpStatusCode.BadRequest, office.GetAsync($"{PromotionsPage}?{query}"));
        foreach (string query in new[] { "status=Draft", "status=7", "after=x" })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.GetAsync($"{PromotionsApi}?{query}"));
    }

    [Fact]
    public async Task Should_RefuseTheAudienceAndDays_When_TheyCannotBe()
    {
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        foreach (object reach in new object[]
                 {
                     new { priceTierIds = new[] { 1 }, customerIds = new[] { 1 } },
                     new { priceTierIds = new[] { 1, 1 } },
                     new { customerIds = new[] { 1, 1 } },
                     new { customerIds = Enumerable.Range(1, 101) },
                     new { startsOn = "2020-01-01" },
                     new { endsOn = "2020-01-01" }
                 })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(
                $"{PromotionsApi}/spend-thresholds", new { name = "A", minimumSpend = 90_000, discount = 25, reach }));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.PostAsJsonAsync($"{PromotionsApi}/spend-thresholds",
            new { name = "A", minimumSpend = 90_000, discount = 25, reach = new { customerIds = new[] { 999_999 } } }));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            api.GetAsync($"{PromotionsApi}/audience-choices?find={new string('a', CustomerDirectory.MaxNameLength + 1)}"));
    }

    [Fact]
    public async Task Should_RefuseAThreshold_When_TheAmountsAreNotAnOffer()
    {
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        foreach (object body in new object[]
                 {
                     new { name = "", minimumSpend = 500, discount = 25 },
                     new { name = "A", discount = 25 },
                     new { name = "A", minimumSpend = 500 },
                     new { name = "A", minimumSpend = 500.001, discount = 25 },
                     new { name = "A", minimumSpend = 500, discount = -1 },
                     new { name = "A", minimumSpend = 500, discount = 500 }
                 })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync($"{PromotionsApi}/spend-thresholds", body));
    }

    [Fact]
    public async Task Should_AskBeforeCreating_When_AnotherPromotionBeatsIt()
    {
        Guid trigger = await AddProductAsync("Overlap SPF30", 10m), reward = await AddProductAsync("Overlap Aftersun", 8m);
        await CreateAsync(new
        {
            name = "Overlap winner", triggerProductId = trigger, triggerQuantity = 10, rewardProductId = reward, rewardQuantity = 3
        });
        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string form = $"{CreatePage}?BuyProductId={trigger}&GetProductId={reward}", page = await ReadAsync(office, form);
        Assert.DoesNotContain("Create it anyway", page);

        page = await PostPageAsync(office, form, page, Terms("Overlap loser", "10", "2", ("Reward", "Free")));
        Assert.Contains("Another promotion beats this one", page);
        Assert.Contains($"On an Order for 10 Overlap SPF30, “Overlap winner” saves {24m:C} and this promotion saves {16m:C}, " +
            "so the Customer gets “Overlap winner”.", page);
        Assert.Contains("Buy 10 Overlap SPF30, get 3 Overlap Aftersun free.", page);
        Assert.Contains(@"value=""Overlap loser""", page);
        Assert.DoesNotContain("<strong>Overlap loser</strong>", await ReadAsync(office, PromotionsPage));
        string seen = page.Split(@"name=""SeenOverlaps"" value=""")[1].Split('"')[0];

        // Only the button that says so creates it.
        (string, string)[] terms = [.. Terms("Overlap loser", "10", "2", ("Reward", "Free")), ("SeenOverlaps", seen)];
        Assert.Contains("Another promotion beats this one", await PostPageAsync(office, form, page, terms));
        await AssertStatusAsync(HttpStatusCode.Redirect,
            PostAsync(office, form, page, [.. terms, ("Step", "CreateAnyway")]));
        Assert.Contains("<strong>Overlap loser</strong>", await ReadAsync(office, PromotionsPage));

        string bundle = $"{BundlePage}?Products={trigger},{reward}";
        Assert.DoesNotContain("beats this one", await ReadAsync(office, bundle));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(office, bundle, await ReadAsync(office, bundle),
            Bundle("Overlap pair", "15", (trigger, "1"), (reward, "1"))));
        Assert.Contains("“Overlap pair” saves", await PostPageAsync(office, bundle, await ReadAsync(office, bundle),
            Bundle("Overlap dearer pair", "16", (trigger, "1"), (reward, "1"))));

        string mix = $"{MixPage}?Products={trigger},{reward}";
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(office, mix, await ReadAsync(office, mix),
            Mix("Overlap mix", "2", "14")));
        Assert.Contains("It also wins for the other product in this promotion.", await PostPageAsync(
            office, mix, await ReadAsync(office, mix), Mix("Overlap dearer mix", "2", "15")));

        // Everyone spends less than this in the other tests.
        page = await ReadAsync(office, ThresholdPage);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(office, ThresholdPage, page,
            Threshold("Overlap spend", "80000", "90")));
        page = await PostPageAsync(office, ThresholdPage, page, Threshold("Overlap spend more", "80001", "90"));
        Assert.Contains($"On an Order that comes to {80_001m:C}, both save {90m:C}. " +
            "The Customer gets “Overlap spend”, because it was created first.", page);
        Assert.Contains("An Order gets one Spend Threshold only", page);
    }

    private static (string, string)[] Threshold(string name, string spend, string discount) =>
        [("Name", name), ("MinimumSpend", spend), ("Discount", discount)];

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

    private static (string, string)[] Mix(string name, string quantity, string price) =>
        [("Name", name), ("Quantity", quantity), ("Price", price)];

    private async Task<int> AddRangeAsync(string name, Guid[] products)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<ProductRangeStore>()
            .CreateAsync(name, products.ToHashSet())).Range!.Id;
    }

    private async Task CreateAsync(object promotion, string? kind = null)
    {
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        await AssertStatusAsync(
            HttpStatusCode.Created, api.PostAsJsonAsync(kind is null ? PromotionsApi : $"{PromotionsApi}/{kind}", promotion));
    }

    /// <summary>Lets every request to one address of the API fail, in a way that the website does not try again.</summary>
    private sealed class ApiFailure : IDisposable
    {
        private readonly StaffSite _site;

        public ApiFailure(StaffSite site, string path)
        {
            _site = site;
            site.ApiInterceptor = (request, _, next) => request.RequestUri!.AbsolutePath == path
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest))
                : next();
        }

        public void Dispose() => _site.ApiInterceptor = null;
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
