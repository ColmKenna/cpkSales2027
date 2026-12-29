using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.SelfService;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class BuyerPlacedOrderTests(StaffSite site) : IClassFixture<StaffSite>, IAsyncLifetime
{
    private AsyncServiceScope _scope;
    private OrderingDbContext _db = null!;

    [GeneratedRegex(@"<input type=""hidden"" name=""((?:orderId|lines|offers)[^""]*)"" value=""([^""]*)""")]
    private static partial Regex PlacedField();

    [GeneratedRegex(@"name=""seen"" value=""([^""]*)""")]
    private static partial Regex SeenField();

    public ValueTask InitializeAsync()
    {
        _scope = site.ApiServices.CreateAsyncScope();
        _db = _scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => _scope.DisposeAsync();

    [Fact]
    public async Task Should_ConfirmTheOrderWithOurContactDetails_When_ABuyerPlacesIt()
    {
        (_, int location) = await site.AddRepAsync();
        string key = Key();
        Guid product = Assert.Single(await site.AddProductsAsync($"{key} cream"));
        using HttpClient buyer = site.Browser();
        await buyer.InviteBuyerAsync(_db, location);
        Assert.DoesNotContain("Orders you placed", await ReadAsync(buyer, "/customer"));

        string confirmation = await PlaceAsync(buyer, location, key, (product, "8"));

        int orderId = await OrderAtAsync(location);
        Assert.Contains($"/customer/orders/{orderId}?isNew=True", confirmation);
        string placed = await ReadAsync(buyer, confirmation);
        Assert.Contains("Thank you, your order is placed", placed);
        Assert.Contains($"Order number <strong>{orderId}</strong>", placed);
        Assert.Contains("<a href=\"tel:0209100100\">020 910 0100</a>", placed);
        Assert.Contains("<a href=\"mailto:orders@example.com\">orders@example.com</a>", placed);
        Assert.Contains("You can change or cancel it until then.", placed);
        Assert.Contains($"Order number {orderId}</a>", await ReadAsync(buyer, "/customer"));

        // The Order Detail keeps saying it, and doesn't thank again.
        string detail = await ReadAsync(buyer, Detail(orderId));
        Assert.Contains("Waiting to be processed", detail);
        Assert.Contains("020 910 0100", detail);
        Assert.DoesNotContain("Thank you", detail);
    }

    [Fact]
    public async Task Should_ChangeAPlacedOrder_When_ItsCutOffIsStillToCome()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        string key = Key();
        Guid[] products = await site.AddProductsAsync($"{key} cream", $"{key} gel");
        _db.Add(new QuantityBreak { ProductId = products[1], Unit = UnitOfMeasure.Each, FromQuantity = 10m, Price = 0.5m });
        await _db.SaveChangesAsync();
        using HttpClient buyer = site.Browser();
        await buyer.InviteBuyerAsync(_db, location);
        await PlaceAsync(buyer, location, key, (products[0], "8"));
        int orderId = await OrderAtAsync(location);

        // A product on the order keeps its price.
        await SetPriceAsync(products[0], 3m);
        string detail = await ReadAsync(buyer, Detail(orderId));
        Assert.DoesNotContain(">Remove</button>", detail);
        await SetAsync(buyer, detail, orderId, products[0], "5");
        detail = await ReadAsync(buyer, Detail(orderId));
        Assert.Contains("Your order was updated.", detail);
        Assert.Matches("5 at .1\\.00 each: <strong>.5\\.00</strong>", detail);

        // A new one gets today's price for its quantity, but only as the page showed it.
        string found = await ReadAsync(buyer, $"{Detail(orderId)}?search={key}");
        Assert.DoesNotContain($"value=\"{products[0]}\"", found[found.IndexOf("Add a product", StringComparison.Ordinal)..]);
        await SetPriceAsync(products[1], 2m);
        await SetAsync(buyer, found, orderId, products[1], "10", "not what the page wrote");
        Assert.Contains("a price or an offer changed", await ReadAsync(buyer, Detail(orderId)));
        await SetAsync(buyer, found, orderId, products[1], "10", """{"UnitPrice":1,"Breaks":[{"FromQuantity":10,"Price":0.5}]}""");
        Assert.Contains("a price or an offer changed", await ReadAsync(buyer, Detail(orderId)));
        string html = await buyer.GetStringAsync($"{Detail(orderId)}?search={key}");
        await SetAsync(buyer, html, orderId, products[1], "10", SeenIn(html));
        detail = await ReadAsync(buyer, Detail(orderId));
        Assert.Matches("10 at .0\\.50 each: <strong>.5\\.00</strong>", detail);
        Assert.Matches("Total without tax: <strong>.10\\.00</strong>", detail);

        await SetAsync(buyer, detail, orderId, products[1], "0");
        Assert.Contains("Nothing was changed. Check the quantity", await ReadAsync(buyer, Detail(orderId)));
        await RemoveAsync(buyer, detail, orderId, products[0]);
        await RemoveAsync(buyer, detail, orderId, products[1]);
        Assert.Contains("An order needs at least 1 product", await ReadAsync(buyer, Detail(orderId)));
        LocationOrder saved = await _db.LocationOrders.AsNoTracking().Include(o => o.Lines).SingleAsync(o => o.Id == orderId);
        Assert.Equal(LocationOrderState.Pending, saved.State);
        LocationOrderLine line = Assert.Single(saved.Lines);
        Assert.Equal((products[1], 10m, 0.5m), (line.ProductId, line.Quantity, line.UnitPrice));

        // The rep sees the order as it is now.
        using HttpClient repBrowser = site.Browser(rep);
        string repOrder = await ReadAsync(repBrowser, $"/rep/locations/{location}/orders/{orderId}/details");
        Assert.Contains($"{key} gel", repOrder);
        Assert.DoesNotContain($"{key} cream", repOrder);
    }

    [Fact]
    public async Task Should_CancelAPlacedOrder_When_TheBuyerConfirms()
    {
        (_, int location) = await site.AddRepAsync();
        string key = Key();
        Guid product = Assert.Single(await site.AddProductsAsync($"{key} cream"));
        using HttpClient buyer = site.Browser();
        await buyer.InviteBuyerAsync(_db, location);
        await PlaceAsync(buyer, location, key, (product, "2"));
        int orderId = await OrderAtAsync(location);

        string question = await ReadAsync(buyer, $"{Detail(orderId)}?confirm=true");
        Assert.Contains("Cancel this order?", question);
        await CancelAsync(buyer, question, orderId);
        await CancelAsync(buyer, question, orderId);

        string cancelled = await ReadAsync(buyer, Detail(orderId));
        Assert.Contains("Your order was cancelled.", cancelled);
        Assert.Contains("nothing on it will be sent", cancelled);
        AssertReadOnly(cancelled);
        Assert.Equal(LocationOrderState.Cancelled, await StateOfAsync(orderId));
        await SetAsync(buyer, question, orderId, product, "3");
        Assert.Contains("can't be changed online any more", await ReadAsync(buyer, Detail(orderId)));
        Assert.DoesNotContain("Orders you placed", await ReadAsync(buyer, "/customer"));
    }

    [Theory]
    [InlineData(nameof(OnlineOrderChanges.CancelOnly))]
    [InlineData(nameof(OnlineOrderChanges.None))]
    public async Task Should_RefuseWhatThePolicyForbids_When_AnOrderIsPlaced(string policy)
    {
        (_, int location) = await site.AddRepAsync();
        string key = Key();
        Guid product = Assert.Single(await site.AddProductsAsync($"{key} cream"));
        using HttpClient buyer = site.Browser();
        await buyer.InviteBuyerAsync(_db, location);
        await PlaceAsync(buyer, location, key, (product, "2"));
        int orderId = await OrderAtAsync(location);
        string before = await ReadAsync(buyer, Detail(orderId));
        OnlineOrderOptions options = site.ApiServices.GetRequiredService<IOptions<OnlineOrderOptions>>().Value;
        var allowed = Enum.Parse<OnlineOrderChanges>(policy);
        bool canCancel = allowed == OnlineOrderChanges.CancelOnly;
        try
        {
            options.ChangesBeforeCutOff = allowed;
            string detail = await ReadAsync(buyer, Detail(orderId));
            Assert.Contains(canCancel ? "To change it, contact us." : "To change or cancel it before then, contact us.", detail);
            Assert.DoesNotContain("name=\"quantity\"", detail);
            Assert.DoesNotContain("Add a product", detail);
            Assert.Equal(canCancel, detail.Contains(">Cancel order</a>", StringComparison.Ordinal));

            // A page that was open before is held to it too.
            await SetAsync(buyer, before, orderId, product, "3");
            Assert.Contains("can't be changed online any more", await ReadAsync(buyer, Detail(orderId)));
            await CancelAsync(buyer, before, orderId);
            Assert.Equal(canCancel ? LocationOrderState.Cancelled : LocationOrderState.Pending, await StateOfAsync(orderId));
            Assert.Equal(2m, await _db.LocationOrderLines.Where(l => l.OrderId == orderId).Select(l => l.Quantity).SingleAsync());
        }
        finally
        {
            options.ChangesBeforeCutOff = OnlineOrderChanges.ChangeAndCancel;
        }
    }

    [Fact]
    public async Task Should_OnlyShowTheOrder_When_ItsCutOffHasPassed()
    {
        (_, int location) = await site.AddRepAsync();
        string key = Key();
        Guid[] products = await site.AddProductsAsync($"{key} cream", $"{key} gel");
        using HttpClient buyer = site.Browser();
        await buyer.InviteBuyerAsync(_db, location);
        await PlaceAsync(buyer, location, key, (products[0], "2"), (products[1], "3"));
        int orderId = await OrderAtAsync(location);
        string before = await ReadAsync(buyer, Detail(orderId));
        await _db.CatalogItems.Where(i => i.Id == products[1])
            .ExecuteUpdateAsync(i => i.SetProperty(p => p.MarkedAs, ProductAvailability.Unavailable));

        // It is due, but not accepted yet.
        DateTimeOffset yesterday = DateTimeOffset.UtcNow.AddDays(-1);
        await _db.LocationOrders.Where(o => o.Id == orderId)
            .ExecuteUpdateAsync(o => o.SetProperty(x => x.SubmittedAtUtc, yesterday));
        string due = await ReadAsync(buyer, Detail(orderId));
        Assert.Contains("Being processed", due);
        AssertReadOnly(due);
        await SetAsync(buyer, before, orderId, products[0], "9");
        await CancelAsync(buyer, before, orderId);
        Assert.Equal(LocationOrderState.Pending, await StateOfAsync(orderId));

        await _scope.ServiceProvider.GetRequiredService<OrderAcceptanceStore>().AcceptDueAsync();
        string accepted = await ReadAsync(buyer, Detail(orderId));
        Assert.Contains("<h2>Accepted</h2>", accepted);
        Assert.Contains("020 910 0100", accepted);
        AssertReadOnly(accepted);
        Assert.Matches("2 at .1\\.00 each", accepted);
        Assert.Contains($"{key} gel", accepted[accepted.IndexOf("Not supplied", StringComparison.Ordinal)..]);

        // Restricted products lose their name, and keep their price.
        await site.RestrictAsync(products[0]);
        string restricted = await ReadAsync(buyer, Detail(orderId));
        Assert.DoesNotContain($"{key} cream", restricted);
        Assert.Matches("Total without tax: <strong>.2\\.00</strong>", restricted);
    }

    [Fact]
    public async Task Should_SayWhatHeadOfficeDecided_When_AnOrderIsHeldOrRejected()
    {
        (_, int location) = await site.AddRepAsync();
        string key = Key();
        Guid product = Assert.Single(await site.AddProductsAsync($"{key} cream"));
        using HttpClient buyer = site.Browser();
        await buyer.InviteBuyerAsync(_db, location);
        await PlaceAsync(buyer, location, key, (product, "2"));
        int orderId = await OrderAtAsync(location);
        string before = await ReadAsync(buyer, Detail(orderId));
        var holds = _scope.ServiceProvider.GetRequiredService<OrderHoldStore>();

        await holds.HoldAsync(orderId, "head-office", await RevisionOfAsync(orderId), "Check their credit");
        string held = await ReadAsync(buyer, Detail(orderId));
        Assert.Contains("<h2>On hold</h2>", held);
        Assert.DoesNotContain("credit", held);
        AssertReadOnly(held);
        await CancelAsync(buyer, before, orderId);
        Assert.Equal(LocationOrderState.Held, await StateOfAsync(orderId));
        Assert.Contains("On hold", await ReadAsync(buyer, "/customer"));

        await holds.RejectAsync(orderId, "head-office", await RevisionOfAsync(orderId), "Your account is closed");
        string rejected = await ReadAsync(buyer, Detail(orderId));
        Assert.Contains("Not accepted", rejected);
        Assert.Contains("Your account is closed", rejected);
    }

    [Fact]
    public async Task Should_OnlyLetItsBuyerChangeAnOrder_When_AColleagueReadsIt()
    {
        (_, int location) = await site.AddRepAsync();
        string key = Key();
        Guid product = Assert.Single(await site.AddProductsAsync($"{key} cream"));
        using HttpClient mary = site.Browser();
        using HttpClient tom = site.Browser();
        int contact = await mary.InviteBuyerAsync(_db, location);
        await tom.InviteBuyerAsync(_db, location, "Tom");
        await PlaceAsync(mary, location, key, (product, "2"));
        int orderId = await OrderAtAsync(location);
        string page = await ReadAsync(mary, Detail(orderId));

        string seen = await ReadAsync(tom, Detail(orderId));
        Assert.Contains("by Mary.", seen);
        Assert.Contains("To change or cancel it before then, contact us.", seen);
        AssertReadOnly(seen);
        string own = await ReadAsync(tom, "/customer");
        Assert.DoesNotContain("Orders you placed", own);
        await AssertStatusAsync(HttpStatusCode.NotFound, PostAsync(tom, $"{Detail(orderId)}?handler=Cancel", own));
        await AssertStatusAsync(HttpStatusCode.NotFound, PostAsync(tom, $"{Detail(orderId)}?handler=Set", own,
            ("productId", product.ToString()), ("quantity", "9"), ("unit", "Each")));
        using HttpClient nobody = site.Browser();
        await AssertStatusAsync(HttpStatusCode.Redirect, nobody.GetAsync(Detail(orderId)));

        // Whoever loses the location loses its orders too.
        await _db.LocationContacts.Where(link => link.ContactId == contact).ExecuteDeleteAsync();
        await AssertStatusAsync(HttpStatusCode.NotFound, mary.GetAsync(Detail(orderId)));
        await AssertStatusAsync(HttpStatusCode.NotFound, PostAsync(mary, $"{Detail(orderId)}?handler=Cancel", page));
        Assert.Equal(LocationOrderState.Pending, await StateOfAsync(orderId));
    }

    private static string Key() => Guid.NewGuid().ToString("N")[..8];

    private static string Detail(int orderId) => $"/customer/orders/{orderId}";

    private static void AssertReadOnly(string html)
    {
        Assert.DoesNotContain("name=\"quantity\"", html);
        Assert.DoesNotContain(">Remove</button>", html);
        Assert.DoesNotContain("Cancel order", html);
        Assert.DoesNotContain("Add a product", html);
    }

    /// <summary>Returns the page that opens after the order is placed.</summary>
    private static async Task<string> PlaceAsync(
        HttpClient browser, int location, string key, params (Guid Product, string Quantity)[] lines)
    {
        string list = await ReadAsync(browser, $"/customer?search={key}");
        foreach ((Guid product, string quantity) in lines)
            await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, $"/customer?handler=Set&locationId={location}", list,
                ("productId", product.ToString()), ("quantity", quantity), ("unit", "Each")));
        string order = await ReadAsync(browser, $"/customer/order?locationId={location}");
        using HttpResponseMessage placed = await PostAsync(browser, $"/customer/order?locationId={location}&handler=Place", order,
            [.. PlacedField().Matches(order).Select(field => (field.Groups[1].Value, field.Groups[2].Value))]);
        Assert.Equal(HttpStatusCode.Redirect, placed.StatusCode);
        return placed.Headers.Location!.ToString();
    }

    private static Task SetAsync(
        HttpClient browser, string html, int orderId, Guid product, string quantity, string seen = "") =>
        AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, $"{Detail(orderId)}?handler=Set", html,
            ("productId", product.ToString()), ("quantity", quantity), ("unit", "Each"), ("seen", seen)));

    private static Task RemoveAsync(HttpClient browser, string html, int orderId, Guid product) => AssertStatusAsync(
        HttpStatusCode.Redirect, PostAsync(browser, $"{Detail(orderId)}?handler=Remove", html, ("productId", product.ToString())));

    private static Task CancelAsync(HttpClient browser, string html, int orderId) =>
        AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, $"{Detail(orderId)}?handler=Cancel", html));

    private static string SeenIn(string html) => WebUtility.HtmlDecode(SeenField().Match(html).Groups[1].Value);

    private Task<int> SetPriceAsync(Guid product, decimal price) => _db.CatalogItems.Where(i => i.Id == product)
        .ExecuteUpdateAsync(i => i.SetProperty(p => p.UnitPrice, price));

    private Task<int> OrderAtAsync(int location) =>
        _db.LocationOrders.Where(o => o.LocationId == location).Select(o => o.Id).SingleAsync();

    private Task<LocationOrderState> StateOfAsync(int orderId) =>
        _db.LocationOrders.Where(o => o.Id == orderId).Select(o => o.State).SingleAsync();

    private Task<int> RevisionOfAsync(int orderId) =>
        _db.LocationOrders.Where(o => o.Id == orderId).Select(o => o.Revision).SingleAsync();
}
