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

public sealed partial class BuyerRepeatOrderTests(StaffSite site) : IClassFixture<StaffSite>, IAsyncLifetime
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private AsyncServiceScope _scope;
    private OrderingDbContext _db = null!;

    [GeneratedRegex(@"<input type=""hidden"" name=""(locationId|lines[^""]*)"" value=""([^""]*)""")]
    private static partial Regex ShownField();

    public ValueTask InitializeAsync()
    {
        _scope = site.ApiServices.CreateAsyncScope();
        _db = _scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => _scope.DisposeAsync();

    [Fact]
    public async Task Should_AddEverythingAtTodaysPrices_When_ABuyerRepeatsARepsOrder()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        string key = Key();
        Guid[] products = await site.AddProductsAsync($"{key} cream", $"{key} gel", $"{key} gift", $"{key} sample");
        _db.Add(new QuantityBreak { ProductId = products[0], Unit = UnitOfMeasure.Each, FromQuantity = 10m, Price = 0.5m });
        await SetPriceAsync(products[1], 1.25m);
        LocationOrder earlier = Order(location, rep.Subject, null, (products[0], 10), (products[1], 3));
        LocationOrderLine lowered = earlier.Lines.First();
        (lowered.UnitPrice, lowered.OverridePrice, lowered.PriceBeforeOverride, lowered.OverrideReason) =
            (0.2m, 0.2m, 1m, "Matching a rival");
        earlier.Lines.Add(new LocationOrderLine
        {
            ProductId = products[2], IsFree = true, Quantity = 4, UnitPrice = 0m, GivenOn = BusinessCalendar.DayOf(Now)
        });
        earlier.Lines.Add(new LocationOrderLine { ProductId = products[3], IsReward = true, Quantity = 5, UnitPrice = 0m });
        int id = await AddAsync(earlier);
        using HttpClient buyer = site.Browser();
        await buyer.InviteBuyerAsync(_db, location);

        Assert.Contains($"href=\"{Repeat(id)}\">Repeat this order</a>", await ReadAsync(buyer, $"/customer/orders/{id}"));
        string page = await ReadAsync(buyer, Repeat(id));
        Assert.Contains("Add all 2 products", page);
        Assert.Matches("10 at .0\\.50 each", page);
        Assert.Matches("3 at .1\\.25 each", page);
        Assert.DoesNotContain("gift", page);
        Assert.DoesNotContain($"{key} sample", page);
        Assert.DoesNotContain("rival", page);
        Assert.Empty(await DraftAsync(location));

        // Sending the form twice adds nothing twice.
        await AddLinesAsync(buyer, page, id, ("all", "true"));
        await AddLinesAsync(buyer, page, id, ("all", "true"));
        string order = await ReadAsync(buyer, $"/customer/order?locationId={location}");
        Assert.Contains($"2 products from order number {id} are on your order now", order);
        Assert.Matches("Total without tax: <strong>.8\\.75</strong>", order);
        Assert.Contains("Place order</button>", order);
        Assert.Equal([(products[0], 10m), (products[1], 3m)], await DraftAsync(location));

        string again = await ReadAsync(buyer, Repeat(id));
        Assert.Contains("On your order already", again);
        Assert.DoesNotContain("Order again", again);
    }

    [Fact]
    public async Task Should_AddOnlyTheTickedProducts_When_TheOrderInProgressHasSomeAlready()
    {
        (_, int location) = await site.AddRepAsync();
        string key = Key();
        Guid[] products = await site.AddProductsAsync($"{key} balm", $"{key} cream", $"{key} gel");
        using HttpClient buyer = site.Browser();
        int mary = await buyer.InviteBuyerAsync(_db, location);
        int id = await AddAsync(Order(location, null, mary, (products[0], 2), (products[1], 3), (products[2], 4)));
        string page = await ReadAsync(buyer, Repeat(id));

        Assert.DoesNotContain("aria-invalid", page);
        string unticked = await PostPageAsync(buyer, $"{Repeat(id)}?handler=Add", page, ShownFields(page));
        Assert.Matches("(?s)role=\"group\"[^>]*aria-describedby=\"lines-error\".*name=\"lines\\[2\\]\\.IsTicked\"[^>]*aria-invalid=\"true\"", unticked);
        Assert.Matches("id=\"lines-error\"[^>]*autofocus[^>]*><span[^>]*>Nothing was added. Tick the products", unticked);
        Assert.Empty(await DraftAsync(location));
        await SetAsync(buyer, page, id, location, products[0], "9");

        // The page is from before that, and what is on the order stays as it is.
        await AddLinesAsync(buyer, page, id, ("lines[0].IsTicked", "true"), ("lines[2].IsTicked", "true"));
        Assert.Equal([(products[0], 9m), (products[2], 4m)], await DraftAsync(location));
        string left = await ReadAsync(buyer, Repeat(id));
        Assert.Contains("9 now, 2 then", left);
        Assert.Contains("Add to your order</button>", left);
        Assert.Contains($"value=\"{products[1]}\"", left);

        // One product that can't be ordered any more stops all of them.
        await MarkAsync(products[1], ProductAvailability.Unavailable);
        Guid extra = Assert.Single(await site.AddProductsAsync($"{key} oil"));
        await AddLinesAsync(buyer, page, id, ("lines[1].IsTicked", "true"), ("lines[3].ProductId", extra.ToString()),
            ("lines[3].Quantity", "1"), ("lines[3].Unit", "Each"), ("lines[3].IsTicked", "true"));
        Assert.Contains("Nothing was added. A product can't be ordered now.", await ReadAsync(buyer, Repeat(id)));
        Assert.Equal(2, (await DraftAsync(location)).Length);
    }

    [Fact]
    public async Task Should_SayWhatToDoInstead_When_ProductsCantBeOrderedAsBefore()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        string key = Key();
        Guid[] products = await site.AddProductsAsync(
            $"{key} balm", $"{key} cream", $"{key} gel", $"{key} oil", $"{key} secret", $"{key} new cream");
        LocationOrder earlier = Order(
            location, rep.Subject, null, (products[1], 3), (products[2], 4), (products[3], 5), (products[4], 6));
        earlier.NotSuppliedLines.Add(new NotSuppliedLine
        {
            ProductId = products[0], Quantity = 2m, Unit = UnitOfMeasure.Each, UnitPrice = 1m,
            Reason = NotSuppliedReason.Retired, RemovedAtUtc = Now
        });
        int id = await AddAsync(earlier);
        await MarkAsync(products[1], ProductAvailability.Unavailable);
        _db.Add(new ProductReplacement { ProductId = products[1], ReplacementId = products[5] });
        await _db.SaveChangesAsync();
        DateOnly back = BusinessCalendar.DayOf(Now).AddDays(20);
        await MarkAsync(products[2], ProductAvailability.TemporarilyUnavailable);
        await _db.CatalogItems.Where(i => i.Id == products[2])
            .ExecuteUpdateAsync(i => i.SetProperty(p => p.ExpectedBack, (DateOnly?)back));
        await _db.CatalogItems.Where(i => i.Id == products[3]).ExecuteUpdateAsync(i => i
            .SetProperty(p => p.Unit, UnitOfMeasure.Kilogram).SetProperty(p => p.MinimumQuantity, 0.5m).SetProperty(p => p.QuantityStep, 0.5m));
        await site.RestrictAsync(products[4]);
        using HttpClient buyer = site.Browser();
        await buyer.InviteBuyerAsync(_db, location);

        string page = await ReadAsync(buyer, Repeat(id));
        Assert.Contains("4 products can't be ordered as before.", page);

        // What was not supplied then can be ordered again now.
        Assert.Contains($"name=\"lines[0].ProductId\" value=\"{products[0]}\"", page);
        Assert.DoesNotContain("lines[1]", page);
        string changed = page[page.IndexOf("id=\"changed\"", StringComparison.Ordinal)..];
        Assert.Contains("You ordered 3. Unavailable", changed);
        Assert.Contains($"{key} new cream", changed[changed.IndexOf("Order this instead", StringComparison.Ordinal)..]);
        Assert.Contains($"You ordered 4. Back in stock around {back:d MMM yyyy}", changed);
        Assert.Contains("You ordered 5. This is now sold from 0.5 kg", changed);
        Assert.Contains("You ordered 6. You can't order this online any more.", changed);
        Assert.DoesNotContain("secret", page);

        await SetAsync(buyer, page, id, location, products[5], "3");
        await SetAsync(buyer, page, id, location, products[3], "1.5", "Kilogram");
        string chosen = await ReadAsync(buyer, Repeat(id));
        Assert.Contains("Your order was updated.", chosen);
        Assert.Contains("On your order: 3", chosen);
        Assert.Contains("1.5 kg now, 5 then", chosen);
        Assert.Equal(2, (await DraftAsync(location)).Length);
    }

    [Fact]
    public async Task Should_RefuseToRepeat_When_TheOrderOrLocationIsNotTheBuyers()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        (_, int elsewhere) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync($"{Key()} cream"));
        using HttpClient buyer = site.Browser();
        int mary = await buyer.InviteBuyerAsync(_db, location);
        int own = await AddAsync(Order(location, null, mary, (product, 2)));
        int hidden = await AddAsync(Order(elsewhere, rep.Subject, null, (product, 2)));
        string page = await ReadAsync(buyer, Repeat(own));

        await AssertStatusAsync(HttpStatusCode.NotFound, buyer.GetAsync(Repeat(hidden)));
        await AssertStatusAsync(HttpStatusCode.NotFound, PostAsync(buyer, $"{Repeat(own)}?handler=Add", page,
            ("locationId", $"{elsewhere}"), ("lines[0].ProductId", $"{product}"), ("lines[0].Quantity", "2"), ("all", "true")));
        await AddLinesAsync(buyer, page.Replace("name=\"lines[0].Quantity\" value=\"2\"", "name=\"lines[0].Quantity\" value=\"0\""),
            own, ("all", "true"));
        Assert.Contains("Nothing was added. Check the quantity", await ReadAsync(buyer, Repeat(own)));
        using HttpClient nobody = site.Browser();
        await AssertStatusAsync(HttpStatusCode.Redirect, nobody.GetAsync(Repeat(own)));
        Assert.False(await _db.LocationOrders.AnyAsync(o =>
            (o.LocationId == location || o.LocationId == elsewhere) && o.State == LocationOrderState.Draft));
    }

    private static string Key() => Guid.NewGuid().ToString("N")[..8];

    private static string Repeat(int orderId) => $"/customer/orders/{orderId}/repeat";

    private static LocationOrder Order(int location, string? rep, int? buyer, params (Guid Product, int Quantity)[] lines) => new()
    {
        LocationId = location,
        RepId = rep,
        CustomerContactId = buyer,
        State = LocationOrderState.Accepted,
        CapturedAtUtc = Now.AddDays(-30),
        SubmittedAtUtc = Now.AddDays(-30),
        AcceptedAtUtc = Now.AddDays(-30),
        Lines = [.. lines.Select(line => new LocationOrderLine { ProductId = line.Product, Quantity = line.Quantity, UnitPrice = 1m })]
    };

    private async Task<int> AddAsync(LocationOrder order)
    {
        _db.LocationOrders.Add(order);
        await _db.SaveChangesAsync();
        return order.Id;
    }

    /// <summary>Sends the form as the page shows it, with what the buyer ticks or chooses.</summary>
    private static Task AddLinesAsync(HttpClient browser, string html, int orderId, params (string, string)[] chosen) =>
        AssertStatusAsync(HttpStatusCode.Redirect,
            PostAsync(browser, $"{Repeat(orderId)}?handler=Add", html, [.. ShownFields(html), .. chosen]));

    private static (string, string)[] ShownFields(string html) =>
        [.. ShownField().Matches(html).Select(field => (field.Groups[1].Value, field.Groups[2].Value))
            .DistinctBy(field => field.Item1)];

    private static Task SetAsync(
        HttpClient browser, string html, int orderId, int location, Guid product, string quantity, string unit = "Each") =>
        AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, $"{Repeat(orderId)}?handler=Set", html,
            ("locationId", $"{location}"), ("productId", $"{product}"), ("quantity", quantity), ("unit", unit)));

    private Task<int> SetPriceAsync(Guid product, decimal price) => _db.CatalogItems.Where(i => i.Id == product)
        .ExecuteUpdateAsync(i => i.SetProperty(p => p.UnitPrice, price));

    private Task<int> MarkAsync(Guid product, ProductAvailability availability) => _db.CatalogItems.Where(i => i.Id == product)
        .ExecuteUpdateAsync(i => i.SetProperty(p => p.MarkedAs, availability));

    /// <summary>What is on the order in progress, by product name.</summary>
    private async Task<(Guid, decimal)[]> DraftAsync(int location) =>
    [
        .. (await _db.LocationOrders.AsNoTracking()
                .Where(o => o.LocationId == location && o.State == LocationOrderState.Draft)
                .SelectMany(o => o.Lines).OrderBy(line => line.Product.Name)
                .Select(line => new { line.ProductId, line.Quantity }).ToListAsync())
            .Select(line => (line.ProductId, line.Quantity))
    ];
}
