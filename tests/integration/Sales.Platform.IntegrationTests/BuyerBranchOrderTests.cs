using System.Net;
using System.Text.RegularExpressions;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.SelfService;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class BuyerBranchOrderTests(StaffSite site, ITestOutputHelper output) : IClassFixture<StaffSite>
{
    [GeneratedRegex("name=\"BranchIds\"[^>]* checked")]
    private static partial Regex CheckedBranchesPattern();

    [GeneratedRegex("<tr[^>]* data-product=\"([^\"]+)\"")]
    private static partial Regex ProductRowPattern();

    [GeneratedRegex(@"<input type=""hidden"" name=""(orderId|seen)"" value=""([^""]*)""")]
    private static partial Regex ReviewField();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_KeepReviewAndPlacementReadsConstant_When_TheChainGrows(bool withPromotions)
    {
        (_, int master) = await site.AddRepAsync();
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        string key = Key();
        int[] branches = await AddBranchesAsync(db, master, [.. Enumerable.Range(1, 30).Select(i => $"{key} shop {i}")]);
        CustomerAccess buyer = await AddBuyerAsync(db, master);
        Guid[] items = await site.AddProductsAsync($"{key} soap", $"{key} gel", $"{key} cream", $"{key} gift", $"{key} balm");
        Guid soap = items[0], gel = items[1], cream = items[2], gift = items[3], balm = items[4];
        if (withPromotions)
        {
            int range = await AgreeAsync(db, master, $"{key} range", 1, soap);
            var categories = new CategoryStore(db);
            int parent = (await categories.AddAsync($"{key} care", null)).Category!.Id;
            int child = (await categories.AddAsync($"{key} skin", parent)).Category!.Id;
            await db.CatalogItems.Where(item => item.Id == cream)
                .ExecuteUpdateAsync(item => item.SetProperty(i => i.CategoryId, child));
            var reach = new NewReach(null, null, [], [buyer.Contact.CustomerId]);
            var promotions = scope.ServiceProvider.GetRequiredService<PromotionStore>();
            const UnitOfMeasure each = UnitOfMeasure.Each;
            await promotions.AddAsync(new NewPromotion($"{key} free", null, range, 2m, each, gift, 1m, each, 0m, null), reach);
            await promotions.AddBundleAsync($"{key} pair", 1m, [new(gel, 1m, each), new(balm, 1m, each)], reach);
            await promotions.AddMixAndMatchAsync(new NewMixAndMatch($"{key} mix", 2, 1m, null, parent, []), reach);
            await promotions.AddSpendThresholdAsync($"{key} spend", 4m, 1m, reach);
        }

        var sql = new ListQuerySqlCaptureInterceptor();
        await using var counted = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlite(db.Database.GetConnectionString()).AddInterceptors(sql).Options);
        TimeProvider clock = TimeProvider.System;
        var calendar = new BusinessCalendar(clock);
        var products = new RepProductStore(counted, clock);
        var coverage = new CoverageStore(counted, new GeographyStore(counted), new RepStore(counted), clock);
        var orders = new MultiBranchOrderStore(
            counted, coverage, new ChainStore(counted, coverage, products, calendar), products, calendar, clock);
        OrderCutOff cutOff = TestCutOff.FarAway();
        var checkout = new BuyerBranchOrderStore(counted, orders,
            new DraftOrderStore(counted, coverage, products, cutOff, clock), cutOff, Options.Create(new OnlineOrderOptions()), clock);
        OrderTaker taker = OrderTaker.From(buyer);

        var five = await CheckoutAsync(5);
        Assert.Equal(five, await CheckoutAsync(20));
        Assert.Equal(five, await CheckoutAsync(30));

        // Six reads to split the order, one for sites and three each for master and branch pricing.
        const int splitAndPricing = 6 + 1 + 3 + 3;
        int limit = splitAndPricing + (withPromotions ? 10 : 2);
        Assert.InRange(five.Review, 1, limit);
        Assert.InRange(five.Placement, 1, limit);
        if (withPromotions)
            Assert.True(five.Placement < five.Review, "Placement should skip review-only product visibility.");

        async Task<(int Review, int Placement)> CheckoutAsync(int count)
        {
            Assert.Equal(MultiBranchStatus.Done, await orders.SetBranchesAsync(master, taker, branches[..count]));
            await SetAsync(soap, 2m, [new(branches[0], 1m)]);
            await SetAsync(gel, 1m, []);
            await SetAsync(cream, 2m, [new(branches[0], 0m)]);

            sql.Commands.Clear();
            (MultiBranchStatus status, SplitReview? review) = await checkout.ReviewAsync(master, buyer);
            Assert.Equal(MultiBranchStatus.Done, status);
            Assert.NotNull(review);
            int reviewReads = Reads();
            Assert.Equal(count, review.Branches.Count);
            if (withPromotions)
                AssertBranchOffers(review, gift, balm);
            else
                Assert.All(review.Branches, branch => Assert.Empty(branch.Order.Offers));

            sql.Commands.Clear();
            Assert.Equal(MultiBranchStatus.Done, await checkout.PlaceAsync(master, buyer, review.Id, review.Seen));
            int placementReads = Reads();
            output.WriteLine($"{count} branches, {reviewReads} review reads, {placementReads} placement reads");
            Assert.Equal(withPromotions ? count - 1 : 0, await db.LocationOrders
                .Where(order => order.OrderedById == master && order.SplitFromId == review.Id)
                .CountAsync(order => order.Lines.Any(line => line.IsReward && line.ProductId == gift)));
            return (reviewReads, placementReads);
        }

        // SQLite also returns rows from writes. Saving the orders necessarily inserts rows per branch.
        int Reads() => sql.Commands.Count(command => command.Sql.StartsWith("SELECT", StringComparison.Ordinal));

        async Task SetAsync(Guid product, decimal quantity, BranchQuantity[] adjustments) =>
            Assert.Equal(MultiBranchStatus.Done,
                await orders.SetLineAsync(master, taker, product, quantity, UnitOfMeasure.Each, adjustments));
    }

    private static void AssertBranchOffers(SplitReview review, Guid gift, Guid balm)
    {
        BuyerOrder first = review.Branches[0].Order;
        Assert.Empty(first.Offers);
        Assert.DoesNotContain(first.Lines, line => line.IsReward);
        Assert.Contains(first.WithinReach, offer => offer.Terms is BuyXGetYTerms);
        Assert.Contains(first.WithinReach, offer => offer.MoreSpend == 2m);
        Assert.All(review.Branches, branch =>
        {
            DraftOfferWithinReach pair = Assert.Single(branch.Order.WithinReach, offer => offer.Terms is BundleTerms);
            Assert.Equal(balm, Assert.Single(pair.Missing).Product?.Id);
        });
        Assert.All(review.Branches.Skip(1), branch =>
        {
            Assert.Equal(gift, Assert.Single(branch.Order.Lines, line => line.IsReward).ProductId);
            Assert.Collection(branch.Order.Offers,
                offer => Assert.IsType<BuyXGetYTerms>(offer.Terms),
                offer => Assert.IsType<MixAndMatchTerms>(offer.Terms),
                offer => Assert.IsType<SpendThresholdTerms>(offer.Terms));
        });
    }

    private async Task<CustomerAccess> AddBuyerAsync(OrderingDbContext db, int master)
    {
        using HttpClient browser = site.Browser();
        int contact = await browser.InviteBuyerAsync(db, master);
        return await db.CustomerAccesses.AsNoTracking().Include(a => a.Contact).SingleAsync(a => a.ContactId == contact);
    }

    [Fact]
    public async Task Should_KeepBundleSuggestionsLocal_When_AnotherBranchOrdersTheMissingProduct()
    {
        (_, int master) = await site.AddRepAsync();
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        string key = Key();
        int[] branches = await AddBranchesAsync(db, master, $"{key} Arklow", $"{key} Bray");
        CustomerAccess buyer = await AddBuyerAsync(db, master);
        Guid[] items = await site.AddProductsAsync($"{key} gel", $"{key} balm", $"{key} gift", $"{key} restricted");
        await site.RestrictAsync(items[3]);
        int tier = (await new PriceTierStore(db).AddAsync($"{key} tier", 0m))!.Id;
        db.CustomerPriceTiers.Add(new CustomerPriceTier { CustomerId = buyer.Contact.CustomerId, TierId = tier });
        await db.SaveChangesAsync();
        var reach = new NewReach(null, null, [tier], []);
        var promotions = scope.ServiceProvider.GetRequiredService<PromotionStore>();
        const UnitOfMeasure each = UnitOfMeasure.Each;
        await promotions.AddBundleAsync($"{key} pair", 1.5m, [new(items[0], 1m, each), new(items[1], 1m, each)], reach);
        await promotions.AddAsync(new NewPromotion($"{key} free", items[1], null, 1m, each, items[2], 1m, each, 0m, null), reach);
        await promotions.AddMixAndMatchAsync(new NewMixAndMatch($"{key} mix", 2, 1.75m, null, null, [items[0], items[3]]), reach);

        var orders = scope.ServiceProvider.GetRequiredService<MultiBranchOrderStore>();
        var checkout = scope.ServiceProvider.GetRequiredService<BuyerBranchOrderStore>();
        OrderTaker taker = OrderTaker.From(buyer);
        Assert.Equal(MultiBranchStatus.Done, await orders.SetBranchesAsync(master, taker, branches));
        Assert.Equal(MultiBranchStatus.Done, await orders.SetLineAsync(master, taker, items[0], 0m, each, [new(branches[0], 1m)]));
        Assert.Equal(MultiBranchStatus.Done, await orders.SetLineAsync(master, taker, items[1], 0m, each, [new(branches[1], 1m)]));

        // Trying the missing balm for Arklow must not bring in Bray's more valuable free gift.
        SplitReview review = (await checkout.ReviewAsync(master, buyer)).Review!;
        BuyerOrder arklow = review.Branches[0].Order;
        Assert.Empty(arklow.Offers);
        DraftOfferWithinReach pair = Assert.Single(arklow.WithinReach, offer => offer.Terms is BundleTerms);
        Assert.Equal(items[1], Assert.Single(pair.Missing).Product?.Id);
        MixAndMatchTerms mix = Assert.Single(arklow.WithinReach.Select(offer => offer.Terms).OfType<MixAndMatchTerms>());
        Assert.Equal([$"{key} gel"], mix.ProductNames);
        Assert.IsType<BuyXGetYTerms>(Assert.Single(review.Branches[1].Order.Offers).Terms);
        Assert.Equal(MultiBranchStatus.Done, await checkout.PlaceAsync(master, buyer, review.Id, review.Seen));
    }

    [Fact]
    public async Task Should_PlaceAnOrderForEachBranch_When_TheBuyerOrdersForSeveral()
    {
        (StaffSite.Account rep, int master) = await site.AddRepAsync();
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        string key = Key();
        Guid[] products = await site.AddProductsAsync($"{key} cream", $"{key} gel");
        int[] branches = await AddBranchesAsync(db, master, "Arklow shop", "Bray shop", "Carlow shop");
        db.Add(new QuantityBreak { ProductId = products[0], Unit = UnitOfMeasure.Each, FromQuantity = 10m, Price = 0.5m });
        await db.SaveChangesAsync();
        using HttpClient buyer = site.Browser();
        int mary = await buyer.InviteBuyerAsync(db, master, $"Mary {key}");

        Assert.Matches(@"Order for multiple branches<span class=""sr-only""> of [^<]+</span></a>", await ReadAsync(buyer, "/customer"));
        string page = await ReadAsync(buyer, Page(master));
        Assert.Equal(3, CheckedBranchesPattern().Count(page));
        Assert.DoesNotContain("No rep yet", page);
        await ChooseAsync(buyer, page, master, branches);
        Assert.Contains("Continue your order for multiple branches", await ReadAsync(buyer, "/customer"));

        // The grid saves a row, and the form for narrow screens a product. Carlow gets none of either.
        string list = await ReadAsync(buyer, $"{Page(master)}&step=products&search={key}");
        Assert.Contains("branch-grid.js", list);
        using (HttpResponseMessage row = await PostAsync(buyer, $"{Page(master)}&handler=Row", list,
                   Quantities(products[0], "12", (branches[1], "4"), (branches[2], "0"))))
            Assert.Equal("{\"isOnOrder\":true}", await row.Content.ReadAsStringAsync());
        string open = await ReadAsync(buyer, $"{Page(master)}&step=products&productId={products[1]}");
        Assert.Contains("multi-branch-order.js", open);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(buyer, $"{Page(master)}&handler=Set&productId={products[1]}", open,
            Quantities(products[1], "", (branches[1], "3"))));

        // Each branch has the price for its own quantity: 12 at 0.50, and 4 at 1.00 with 3 at 1.00.
        string review = await ReadAsync(buyer, $"{Page(master)}&step=review");
        Assert.Matches("Arklow shop.*</h3>\\s*<span>1 line, 12 units · .6\\.00</span>", review);
        Assert.Matches("Bray shop.*</h3>\\s*<span>2 lines, 7 units · .7\\.00</span>", review);
        Assert.Matches("Carlow shop.*</h3>\\s*<span>No order</span>", review);
        Assert.Matches("Total for all branches without tax: <strong>.13\\.00</strong>", review);
        foreach (string hidden in new[] { "tier", "Override", "free of charge", "allowance", "Capturing", "Rep:" })
            Assert.DoesNotContain(hidden, review, StringComparison.OrdinalIgnoreCase);
        Assert.False(await db.LocationOrders.AnyAsync(o => branches.Contains(o.LocationId)));

        // Sending it twice places the orders once.
        await PlaceAsync(buyer, review, master, HttpStatusCode.Redirect);
        await PlaceAsync(buyer, review, master, HttpStatusCode.Redirect);
        LocationOrder[] placed = await db.LocationOrders.AsNoTracking().Include(o => o.Lines)
            .Where(o => o.OrderedById == master).OrderBy(o => o.LocationId).ToArrayAsync();
        Assert.Equal([branches[0], branches[1]], placed.Select(o => o.LocationId));
        Assert.All(placed, o => Assert.Equal((LocationOrderState.Pending, null, mary), (o.State, o.RepId, o.CustomerContactId)));
        Assert.Equal(0.5m, Assert.Single(placed[0].Lines).UnitPrice);
        int split = Assert.Single(placed.Select(o => o.SplitFromId!.Value).Distinct());
        string thanks = await ReadAsync(buyer, $"/customer/branches?chainId={master}&placedId={split}");
        Assert.Contains("your 2 orders are placed", thanks);
        Assert.All(placed, o => Assert.Contains($"Order number {o.Id}", thanks));
        Assert.Contains(">Choose products</button>", await ReadAsync(buyer, Page(master)));

        // Staff see who ordered it, and for whom.
        using HttpClient headOffice = site.Browser(site.CreateAccount(["Head Office User"]));
        Assert.Contains($"by Mary {key} (online)", await ReadAsync(headOffice, $"/head-office/orders/{placed[1].Id}"));
        using HttpClient repBrowser = site.Browser(rep);
        await AssertStatusAsync(HttpStatusCode.OK, repBrowser.GetAsync($"/rep/locations/{master}"));

        // Another buyer of the chain finds neither the order nor what was placed.
        using HttpClient tom = site.Browser();
        await tom.InviteBuyerAsync(db, master, "Tom");
        await AssertStatusAsync(HttpStatusCode.NotFound, tom.GetAsync($"/customer/branches?chainId={master}&placedId={split}"));
    }

    [Fact]
    public async Task Should_KeepABranch_When_ItStillGetsProducts()
    {
        (_, int master) = await site.AddRepAsync();
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        string key = Key();
        Guid[] products = await site.AddProductsAsync($"{key} cream", $"{key} gel");
        int[] branches = await AddBranchesAsync(db, master, "Arklow shop", "Bray shop", "Carlow shop");
        using HttpClient buyer = site.Browser();
        await buyer.InviteBuyerAsync(db, master);
        string page = await ReadAsync(buyer, Page(master));
        AssertAsksForABranch(await PostPageAsync(buyer, $"{Page(master)}&handler=Branches", page), branches[0]);
        await ChooseAsync(buyer, page, master, branches);
        await SaveRowAsync(buyer, page, master, Quantities(products[0], "5", (branches[1], "2")));
        await SaveRowAsync(buyer, page, master, Quantities(products[1], "", (branches[1], "3")));

        (string, string)[] onlyArklow = [("BranchIds", $"{branches[0]}")];
        string refused = await PostPageAsync(buyer, $"{Page(master)}&handler=Branches", page, onlyArklow);
        Assert.Matches("Bray shop, .* still gets products", refused);
        Assert.Contains($"name=\"Own[{products[0]}]\" value=\"2\"", refused);
        Assert.Contains($"name=\"Own[{products[1]}]\" value=\"3\"", refused);
        Assert.Equal(3, await CountBranchesAsync());

        // A wrong quantity changes nothing. What is left keeps the branch on the order.
        string correct = $"{Page(master)}&handler=Correct&branchId={branches[1]}";
        string wrong = await PostPageAsync(buyer, correct, refused,
            [.. onlyArklow, ($"Own[{products[0]}]", "0"), ($"Own[{products[1]}]", "many")]);
        Assert.Contains("value=\"many\"", wrong);
        Assert.Contains("field-validation-error", wrong);
        string left = await PostPageAsync(buyer, correct, refused,
            [.. onlyArklow, ($"Own[{products[0]}]", "0"), ($"Own[{products[1]}]", "1")]);
        Assert.Matches("Bray shop, .* still gets products", left);
        Assert.DoesNotContain($"Own[{products[0]}]", left);
        Assert.Contains($"name=\"Own[{products[1]}]\" value=\"1\"", left);

        // One branch at a time. The gel leaves the order with the last branch that got it.
        string next = await PostPageAsync(buyer, correct, left, [.. onlyArklow, ("allZero", "true")]);
        Assert.Matches("Carlow shop, .* still gets products", next);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            buyer, $"{Page(master)}&handler=Correct&branchId={branches[2]}", next, [.. onlyArklow, ("allZero", "true")]));
        Assert.Equal(1, await CountBranchesAsync());
        MultiBranchOrderLine kept = Assert.Single(await db.MultiBranchOrders.AsNoTracking().Where(o => o.MasterLocationId == master)
            .SelectMany(o => o.Lines).Include(l => l.Adjustments).ToListAsync());
        Assert.Equal((products[0], 5m), (kept.ProductId, kept.Quantity));
        Assert.Empty(kept.Adjustments);

        Task<int> CountBranchesAsync() =>
            db.MultiBranchOrders.Where(o => o.MasterLocationId == master).SelectMany(o => o.Branches).CountAsync();
    }

    [Fact]
    public async Task Should_SwitchRangesAndKeepWhatWasEntered_When_TheChainHasSeveral()
    {
        (_, int master) = await site.AddRepAsync();
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        string key = Key();
        Guid[] products = await site.AddProductsAsync($"{key} balm", $"{key} card", $"{key} other", $"{key} secret");
        int[] branches = await AddBranchesAsync(db, master, "Arklow shop", "Bray shop");
        int everyday = await AgreeAsync(db, master, $"{key} everyday", 1, products[0], products[1], products[3]);
        int gifts = await AgreeAsync(db, master, $"{key} gifts", 9, products[1]);
        await AgreeAsync(db, master, $"{key} hidden", 10, products[3]);
        await site.RestrictAsync(products[3]);
        using HttpClient buyer = site.Browser();
        await buyer.InviteBuyerAsync(db, master);
        string page = await ReadAsync(buyer, Page(master));
        await ChooseAsync(buyer, page, master, branches);

        // The oldest range comes first until the buyer chooses another one.
        string first = await ReadAsync(buyer, Products());
        Assert.Matches($"<option value=\"{everyday}\" selected", first);
        AssertListed(first, products[0], products[1]);
        await SaveRowAsync(buyer, page, master, Quantities(products[1], "6"));
        string second = await ReadAsync(buyer, Products($"&rangeId={gifts}"));
        Assert.Contains("On this order", second);
        AssertListed(second, products[1]);
        AssertListed(await ReadAsync(buyer, Products()), products[1], products[0]);

        await AssertStatusAsync(HttpStatusCode.Redirect,
            PostAsync(buyer, $"{Page(master)}&handler=StartRange", second, ("startRangeId", $"{gifts}")));
        Assert.Contains($"You start with {key} gifts.", await ReadAsync(buyer, Products()));
        using (HttpClient tom = site.Browser())
        {
            await tom.InviteBuyerAsync(db, master, "Tom");
            await ChooseAsync(tom, await ReadAsync(tom, Page(master)), master, branches);
            Assert.Matches($"<option value=\"{everyday}\" selected", await ReadAsync(tom, Products()));
        }

        // A search finds what the range has first, and then everything else that the buyer may order.
        string search = await ReadAsync(buyer, Products($"&search={key}"));
        Assert.True(search.IndexOf($"{key} card", StringComparison.Ordinal) < search.IndexOf($"{key} other", StringComparison.Ordinal));
        Assert.Contains("Other products", search);
        Assert.DoesNotContain($"{key} secret", search);
        Assert.DoesNotContain($"{key} hidden", search);
        AssertListed(search, products[1], products[0], products[2]);

        // A range that is not agreed any more is not where the buyer starts.
        await db.AgreedRanges.Where(a => a.RangeId == gifts).ExecuteDeleteAsync();
        Assert.Matches($"<option value=\"{everyday}\" selected", await ReadAsync(buyer, Products()));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(buyer, $"{Page(master)}&handler=StartRange", second));
        Assert.False(await db.BuyerStartRanges.AnyAsync(s => s.RangeId == gifts));

        string Products(string more = "") => $"{Page(master)}&step=products{more}";

        // Each product has one row in the grid, what is on the order first.
        static void AssertListed(string html, params Guid[] expected) => Assert.Equal(
            expected.Select(id => id.ToString()), ProductRowPattern().Matches(html).Select(row => row.Groups[1].Value));
    }

    [Fact]
    public async Task Should_PlaceNothing_When_SomethingChangedSinceTheReview()
    {
        (_, int master) = await site.AddRepAsync();
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        string key = Key();
        Guid[] products = await site.AddProductsAsync($"{key} cream", $"{key} gel");
        int[] branches = await AddBranchesAsync(db, master, "Arklow shop", "Bray shop");
        using HttpClient buyer = site.Browser();
        await buyer.InviteBuyerAsync(db, master);
        string page = await ReadAsync(buyer, Page(master));
        await ChooseAsync(buyer, page, master, branches);
        await SaveRowAsync(buyer, page, master, Quantities(products[0], "2"));
        await SaveRowAsync(buyer, page, master, Quantities(products[1], "3"));
        string review = await ReadReviewAsync();

        await db.CatalogItems.Where(i => i.Id == products[0]).ExecuteUpdateAsync(i => i.SetProperty(p => p.UnitPrice, 1.25m));
        string repriced = await PlaceAsync(buyer, review, master, HttpStatusCode.OK);
        Assert.Contains("Your orders were not placed, because the order, a price or an offer changed", repriced);
        Assert.Matches("Total for all branches without tax: <strong>.11\\.00</strong>", repriced);

        // An offer that a branch earns changes what the buyer agrees to as well.
        int customer = await db.Locations.Where(l => l.Id == master).Select(l => l.CustomerId).SingleAsync();
        db.Promotions.Add(new SpendThresholdPromotion
        {
            Name = $"{key} spring", NormalizedName = $"{key} SPRING".ToUpperInvariant(), MinimumSpend = 5m, OrderDiscount = 1m,
            StartsOn = new DateOnly(2020, 1, 1), CreatedAtUtc = DateTimeOffset.UtcNow,
            Customers = [new PromotionCustomer { CustomerId = customer }]
        });
        await db.SaveChangesAsync();
        string offered = await PlaceAsync(buyer, repriced, master, HttpStatusCode.OK);
        Assert.Matches("Total for all branches without tax: <strong>.9\\.00</strong>", offered);

        await db.PermanentClosures.AddAsync(
            new PermanentClosure { LocationId = branches[1], ClosedById = "office", ClosedAtUtc = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        string closed = await PlaceAsync(buyer, offered, master, HttpStatusCode.OK);
        Assert.Contains("1 branch that you chose can't be ordered for any more", closed);

        await db.CatalogItems.Where(i => i.Id == products[1])
            .ExecuteUpdateAsync(i => i.SetProperty(p => p.MarkedAs, ProductAvailability.Unavailable));
        string blocked = await PlaceAsync(buyer, closed, master, HttpStatusCode.OK);
        Assert.Contains($"Some products need your attention first: {key} gel", blocked);
        Assert.DoesNotContain("name=\"seen\"", blocked);
        Assert.False(await db.LocationOrders.AnyAsync(o => o.OrderedById == master));

        await SaveRowAsync(buyer, page, master, Quantities(products[1], ""));
        await PlaceAsync(buyer, await ReadReviewAsync(), master, HttpStatusCode.Redirect);
        Assert.Equal(branches[0], (await db.LocationOrders.SingleAsync(o => o.OrderedById == master)).LocationId);

        Task<string> ReadReviewAsync() => ReadAsync(buyer, $"{Page(master)}&step=review");
    }

    private static string Key() => Guid.NewGuid().ToString("N")[..8];

    private static string Page(int master) => $"/customer/branches?chainId={master}";

    private static Task ChooseAsync(HttpClient browser, string html, int master, int[] branches) => AssertStatusAsync(
        HttpStatusCode.Redirect,
        PostAsync(browser, $"{Page(master)}&handler=Branches", html, [.. branches.Select(id => ("BranchIds", $"{id}"))]));

    private static (string, string)[] Quantities(Guid product, string all, params (int Branch, string Quantity)[] own) =>
    [
        ("ProductId", $"{product}"), ("OrderUnit", "Each"), ("AllQuantity", all),
        .. own.SelectMany((entry, i) => new[]
        {
            ($"Entries[{i}].BranchId", $"{entry.Branch}"), ($"Entries[{i}].Quantity", entry.Quantity)
        })
    ];

    private static Task SaveRowAsync(HttpClient browser, string html, int master, (string, string)[] fields) =>
        AssertStatusAsync(HttpStatusCode.OK, PostAsync(browser, $"{Page(master)}&handler=Row", html, fields));

    private static async Task<string> PlaceAsync(HttpClient browser, string html, int master, HttpStatusCode expected)
    {
        using HttpResponseMessage response = await PostAsync(browser, $"{Page(master)}&step=review&handler=Place", html,
            [.. ReviewField().Matches(html).Select(field => (field.Groups[1].Value, field.Groups[2].Value))]);
        Assert.Equal(expected, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private static async Task<int[]> AddBranchesAsync(OrderingDbContext db, int master, params string[] names)
    {
        Location head = await db.Locations.AsNoTracking().SingleAsync(l => l.Id == master);
        Location[] added =
        [
            .. names.Select(name => new Location
            {
                CustomerId = head.CustomerId, Name = name, NormalizedName = name.ToUpperInvariant(), TownId = head.TownId,
                MasterLocationId = master
            })
        ];
        db.Locations.AddRange(added);
        await db.SaveChangesAsync();
        return [.. added.Select(branch => branch.Id)];
    }

    private static async Task<int> AgreeAsync(OrderingDbContext db, int master, string name, int month, params Guid[] items)
    {
        ProductRange range = db.ProductRanges.Add(new ProductRange
        {
            Name = name, NormalizedName = name.ToUpperInvariant(), Products = [.. items.Select(id => new RangeProduct { ProductId = id })]
        }).Entity;
        await db.SaveChangesAsync();
        db.AgreedRanges.Add(new AgreedRange
        {
            MasterLocationId = master, RangeId = range.Id, AgreedAtUtc = new DateTimeOffset(2026, month, 1, 9, 0, 0, TimeSpan.Zero)
        });
        await db.SaveChangesAsync();
        return range.Id;
    }
}
