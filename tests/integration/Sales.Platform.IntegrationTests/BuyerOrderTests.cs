using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class BuyerOrderTests(StaffSite site) : IClassFixture<StaffSite>
{
    [GeneratedRegex(@"<input type=""hidden"" name=""((?:orderId|lines|offers)[^""]*)"" value=""([^""]*)""")]
    private static partial Regex PlacedField();

    [Fact]
    public async Task Should_SendTheOrderThroughTheCutOff_When_ABuyerPlacesIt()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        string key = Key();
        Guid[] products = await site.AddProductsAsync($"{key} cream", $"{key} gel");
        using HttpClient buyer = site.Browser();
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        db.Add(new QuantityBreak { ProductId = products[0], Unit = UnitOfMeasure.Each, FromQuantity = 10m, Price = 0.5m });
        await db.SaveChangesAsync();
        await buyer.InviteBuyerAsync(db, location, $"Mary {key}");

        string empty = await ReadAsync(buyer, Order(location));
        Assert.Contains("Your order is empty", empty);
        string list = await ReadAsync(buyer, $"/customer?search={key}");
        Assert.Contains("Your order (0 products)", list);
        await SetAsync(buyer, list, location, products[0], "8");
        string added = await ReadAsync(buyer, $"/customer?search={key}");
        Assert.Contains("Your order was updated.", added);
        Assert.Contains("On your order", added);
        Assert.Contains("Your order (1 product)", added);

        // The price follows the quantity, and the page says what a little more would save.
        string order = await ReadAsync(buyer, Order(location));
        Assert.Matches("8 at .1\\.00 each: <strong>.8\\.00</strong>", order);
        Assert.Matches("Add 2 more for .0\\.50 each — save .5\\.00 on 10", order);
        await SetAsync(buyer, order, location, products[0], "10");
        order = await ReadAsync(buyer, Order(location));
        Assert.Matches("Total without tax: <strong>.5\\.00</strong>", order);
        foreach (string hidden in new[] { "tier", "Override", "free of charge", "allowance", "Usually about" })
            Assert.DoesNotContain(hidden, order, StringComparison.OrdinalIgnoreCase);

        // Nobody else sees it until it is placed.
        using HttpClient repBrowser = site.Browser(rep);
        string hub = $"/rep/locations/{location}";
        Assert.DoesNotContain("(online)", await ReadAsync(repBrowser, hub));

        await PlaceAsync(buyer, order, location);
        Assert.Contains("Your order is empty", await ReadAsync(buyer, Order(location)));

        // Sending the form again finds the same order, and starts no other.
        await PlaceAsync(buyer, order, location);
        LocationOrder saved = await db.LocationOrders.AsNoTracking().Include(o => o.Lines).SingleAsync(o => o.LocationId == location);
        Assert.Equal((LocationOrderState.Pending, null, 0.5m), (saved.State, saved.RepId, Assert.Single(saved.Lines).UnitPrice));
        Assert.Equal(saved.SubmittedAtUtc, saved.CapturedAtUtc);

        Assert.Contains($"Mary {key} (online)", await ReadAsync(repBrowser, hub));
        string repOrder = await ReadAsync(repBrowser, $"{hub}/orders/{saved.Id}/details");
        Assert.Contains($"by Mary {key} (online)", repOrder);
        await AssertStatusAsync(HttpStatusCode.OK, repBrowser.GetAsync("/rep/home"));

        await PassCutOffAsync(db, saved.Id);
        using HttpClient headOffice = site.Browser(site.CreateAccount(["Head Office User"]));
        string accepted = await ReadAsync(headOffice, $"/head-office/orders/{saved.Id}");
        Assert.Contains("<h2>Accepted</h2>", accepted);
        Assert.Contains($"by Mary {key} (online)", accepted);
        Assert.Equal(rep.Subject, await db.LocationOrders.Where(o => o.Id == saved.Id).Select(o => o.AttributedRepId).SingleAsync());
    }

    [Fact]
    public async Task Should_RefuseToPlace_When_AProductOrPriceChanged()
    {
        (_, int location) = await site.AddRepAsync();
        string key = Key();
        Guid[] products = await site.AddProductsAsync($"{key} cream", $"{key} gel");
        using HttpClient buyer = site.Browser();
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        await buyer.InviteBuyerAsync(db, location);
        string list = await ReadAsync(buyer, $"/customer?search={key}");
        await SetAsync(buyer, list, location, products[0], "2");
        await SetAsync(buyer, list, location, products[1], "3");
        string order = await ReadAsync(buyer, Order(location));

        await db.CatalogItems.Where(i => i.Id == products[0]).ExecuteUpdateAsync(i => i.SetProperty(p => p.UnitPrice, 1.25m));
        await PlaceAsync(buyer, order, location);
        string repriced = await ReadAsync(buyer, Order(location));
        Assert.Contains("Your order was not placed. The order, a price or an offer changed", repriced);
        Assert.Matches("2 at .1\\.25 each", repriced);

        // Each problem is announced with the field or button that solves it.
        string problem = $@"aria-describedby=""problem-{products[1]}""";
        Assert.DoesNotContain(problem, repriced);
        await db.CatalogItems.Where(i => i.Id == products[1])
            .ExecuteUpdateAsync(i => i.SetProperty(p => p.MinimumQuantity, 5m));
        string tooFew = await ReadAsync(buyer, Order(location));
        Assert.Contains("Enter the quantity again.", tooFew);
        Assert.Contains($@"id=""problem-{products[1]}""", tooFew);
        Assert.Matches($@"<input[^>]* name=""quantity""[^>]* {problem} aria-invalid=""true""", tooFew);

        await db.CatalogItems.Where(i => i.Id == products[1])
            .ExecuteUpdateAsync(i => i.SetProperty(p => p.MarkedAs, ProductAvailability.Unavailable));
        await PlaceAsync(buyer, repriced, location);
        string blocked = await ReadAsync(buyer, Order(location));
        Assert.Matches($@"<button[^>]* aria-label=""Remove {key} gel"" {problem}", blocked);
        Assert.Contains("Your order was not placed. A product can't be ordered now.", blocked);
        Assert.Contains("You can't order this now. Remove it to place your order.", blocked);
        Assert.DoesNotContain("Place order</button>", blocked);

        // A product that becomes restricted loses its name.
        await site.RestrictAsync(products[1]);
        string restricted = await ReadAsync(buyer, Order(location));
        Assert.DoesNotContain($"{key} gel", restricted);
        Assert.Contains("This product is no longer available.", restricted);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            buyer, $"{Order(location)}&handler=Remove", restricted, ("productId", products[1].ToString())));
        await PlaceAsync(buyer, await ReadAsync(buyer, Order(location)), location);
        Assert.Equal(LocationOrderState.Pending,
            await db.LocationOrders.Where(o => o.LocationId == location).Select(o => o.State).SingleAsync());
    }

    [Fact]
    public async Task Should_KeepOrdersApart_When_BuyersShareALocation()
    {
        (_, int location) = await site.AddRepAsync();
        (_, int elsewhere) = await site.AddRepAsync();
        string key = Key();
        Guid product = Assert.Single(await site.AddProductsAsync($"{key} cream"));
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        using HttpClient mary = site.Browser();
        using HttpClient tom = site.Browser();
        await mary.InviteBuyerAsync(db, location);
        await tom.InviteBuyerAsync(db, location, "Tom");
        string list = await ReadAsync(mary, $"/customer?search={key}");
        await SetAsync(mary, list, location, product, "4");
        string order = await ReadAsync(mary, Order(location));

        Assert.Contains("Your order is empty", await ReadAsync(tom, Order(location)));
        string own = await ReadAsync(tom, $"/customer?search={key}");
        await AssertStatusAsync(HttpStatusCode.NotFound,
            PostAsync(tom, $"{Order(location)}&handler=Place", own, FieldsOf(order)));
        await AssertStatusAsync(HttpStatusCode.NotFound, tom.GetAsync(Order(elsewhere)));
        await AssertStatusAsync(HttpStatusCode.NotFound, PostAsync(
            tom, $"/customer?handler=Set&locationId={elsewhere}", own, ("productId", product.ToString()), ("quantity", "1"), ("unit", "Each")));
        using HttpClient nobody = site.Browser();
        await AssertStatusAsync(HttpStatusCode.Redirect, nobody.GetAsync(Order(location)));

        await SetAsync(mary, order, location, product, "0");
        Assert.Contains("Nothing was changed. Check the quantity", await ReadAsync(mary, Order(location)));
        Assert.Equal(4m, await db.LocationOrderLines.Where(l => l.ProductId == product).Select(l => l.Quantity).SingleAsync());
    }

    [Fact]
    public async Task Should_AlertTheLocationsRep_When_AnOnlineOrderLosesAProduct()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        string key = Key();
        Guid[] products = await site.AddProductsAsync($"{key} cream", $"{key} gel");
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        using HttpClient buyer = site.Browser();
        await buyer.InviteBuyerAsync(db, location);
        string list = await ReadAsync(buyer, $"/customer?search={key}");
        await SetAsync(buyer, list, location, products[0], "1");
        await SetAsync(buyer, list, location, products[1], "3");
        await PlaceAsync(buyer, await ReadAsync(buyer, Order(location)), location);
        int orderId = await db.LocationOrders.Where(o => o.LocationId == location).Select(o => o.Id).SingleAsync();
        await db.CatalogItems.Where(i => i.Id == products[1])
            .ExecuteUpdateAsync(i => i.SetProperty(p => p.MarkedAs, ProductAvailability.Unavailable));
        await PassCutOffAsync(db, orderId);

        using HttpClient repBrowser = site.Browser(rep);
        Assert.Contains("1 Order to tell the customer about", await ReadAsync(repBrowser, "/rep/home"));
        string details = $"/rep/locations/{location}/orders/{orderId}/details";
        string page = await ReadAsync(repBrowser, details);
        Assert.Contains("You have not told the customer yet.", page);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(repBrowser, $"{details}?handler=Told", page));
        Assert.Contains("You told the customer:", await ReadAsync(repBrowser, details));

        using HttpClient other = site.Browser(site.CreateAccount(["Field Salesperson"]));
        Assert.DoesNotContain("tell the customer about", await ReadAsync(other, "/rep/home"));
    }

    [Fact]
    public async Task Should_ShowOffersWithoutTierNames_When_AnOrderEarnsOne()
    {
        (_, int location) = await site.AddRepAsync();
        string key = Key();
        Guid product = Assert.Single(await site.AddProductsAsync($"{key} cream"));
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        int customer = await db.Locations.Where(l => l.Id == location).Select(l => l.CustomerId).SingleAsync();
        db.Promotions.Add(new SpendThresholdPromotion
        {
            Name = $"{key} spring", NormalizedName = $"{key} SPRING".ToUpperInvariant(), MinimumSpend = 100m, OrderDiscount = 15m,
            StartsOn = new DateOnly(2020, 1, 1), CreatedAtUtc = DateTimeOffset.UtcNow,
            Customers = [new PromotionCustomer { CustomerId = customer }]
        });
        await db.SaveChangesAsync();
        using HttpClient buyer = site.Browser();
        await buyer.InviteBuyerAsync(db, location);
        string list = await ReadAsync(buyer, $"/customer?search={key}");
        await SetAsync(buyer, list, location, product, "80");
        string close = await ReadAsync(buyer, Order(location));
        Assert.Matches("Add .20\\.00 more for .15\\.00 off", close);

        await SetAsync(buyer, close, location, product, "100");
        string earned = await ReadAsync(buyer, Order(location));
        Assert.Matches("Offers save you <strong>.15\\.00</strong>", earned);
        Assert.Matches("Total without tax: <strong>.85\\.00</strong>", earned);
        await PlaceAsync(buyer, earned, location);
        int orderId = await db.LocationOrders.Where(o => o.LocationId == location).Select(o => o.Id).SingleAsync();
        string placed = await ReadAsync(buyer, $"/customer/orders/{orderId}");
        Assert.Contains($"{key} spring", placed);
        Assert.Matches("Total without tax: <strong>.85\\.00</strong>", placed);

        // Too little for the offer now, so it goes, and the page says so.
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(buyer, $"/customer/orders/{orderId}?handler=Set", placed,
            ("productId", product.ToString()), ("quantity", "60"), ("unit", "Each")));
        string less = await ReadAsync(buyer, $"/customer/orders/{orderId}");
        Assert.Contains($"{key} spring no longer applies.", less);
        Assert.Matches("Total without tax: <strong>.60\\.00</strong>", less);
    }

    private static string Key() => Guid.NewGuid().ToString("N")[..8];

    private static string Order(int location) => $"/customer/order?locationId={location}";

    private static Task SetAsync(HttpClient browser, string html, int location, Guid product, string quantity) =>
        AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, $"/customer?handler=Set&locationId={location}", html,
            ("productId", product.ToString()), ("quantity", quantity), ("unit", "Each")));

    private static Task PlaceAsync(HttpClient browser, string html, int location) => AssertStatusAsync(
        HttpStatusCode.Redirect, PostAsync(browser, $"{Order(location)}&handler=Place", html, FieldsOf(html)));

    private static (string, string)[] FieldsOf(string html) =>
        [.. PlacedField().Matches(html).Select(field => (field.Groups[1].Value, field.Groups[2].Value))];

    private async Task PassCutOffAsync(OrderingDbContext db, int orderId)
    {
        DateTimeOffset before = DateTimeOffset.UtcNow.AddDays(-1);
        await db.LocationOrders.Where(o => o.Id == orderId).ExecuteUpdateAsync(o => o.SetProperty(x => x.SubmittedAtUtc, before));
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OrderAcceptanceStore>().AcceptDueAsync();
    }
}
