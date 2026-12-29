extern alias Tablet;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Visits;
using Tablet::Sales.Tablet.Core.Day;
using Tablet::Sales.Tablet.Core.Orders;
using Tablet::Sales.Tablet.Core.Prices;
using Line = Sales.Platform.IntegrationTests.TabletLine;

namespace Sales.Platform.IntegrationTests;

/// <summary>Holds the prices that the tablet works out against those of the server, for the same products.</summary>
public sealed class TabletPriceTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string PromotionsApi = "/api/v1/staff/head-office/promotions";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Writes 5 and 5.00 the same.</summary>
    private static readonly JsonSerializerOptions Comparable = new(Json) { Converters = { new Amounts() } };

    [Fact]
    public async Task Should_WorkOutWhatTheServerDoes_When_ACustomerHasTiersBreaksAndOffers()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        await AllowAsync(rep, new Allowances(10m, 5));
        using HttpClient api = site.Api(rep);
        int customer = await FindCustomerAsync(location);

        Guid suncream = await AddProductAsync("Suncream", 10m), sunSpray = await AddProductAsync("Sun Spray", 14m);
        Guid aftersun = await AddProductAsync("Aftersun", 8m), handCream = await AddProductAsync("Hand Cream", 6m);
        Guid lotion = await AddProductAsync("Lotion", 9m), plasters = await AddProductAsync("Plasters", 4m);
        Guid scissors = await AddProductAsync("Scissors", 7.5m), rose = await AddProductAsync("Rose Soap", 4.2m);
        Guid lemon = await AddProductAsync("Lemon Soap", 3.9m), bandage = await AddProductAsync("Bandage", 11.11m);
        Guid old = await AddProductAsync("Old Balm", 5m), last = await AddProductAsync("Last Balm", 5m);
        await MarkAsync(old, ProductAvailability.Discontinuing);
        await MarkAsync(last, ProductAvailability.RunOut);

        // Bandage is cheapest from its own tier price, or from a break for a lot of them.
        int gold = await AddTierAsync("Gold", 12.5m), agreed = await AddTierAsync("Agreed list", null);
        await SetTermsAsync(agreed, bandage, new TierTerms(8.88m, null));
        await SetTermsAsync(gold, plasters, new TierTerms(null, 30m));
        await SetTiersAsync(customer, gold, agreed);
        await AddBreakAsync(bandage, 6m, 9.5m);
        await AddBreakAsync(bandage, 12m, 8.25m);
        await AddBreakAsync(suncream, 24m, 8m);

        var reach = new { CustomerIds = new[] { customer } };
        int range = await AddRangeAsync("Sun care", suncream, sunSpray);
        await CreateAsync("", new
        {
            Name = "Summer", TriggerRangeId = range, TriggerQuantity = 10, RewardProductId = aftersun,
            RewardQuantity = 2, Reach = reach
        });
        await CreateAsync("", new
        {
            Name = "Lotion deal", TriggerProductId = handCream, TriggerQuantity = 3, RewardProductId = lotion,
            RewardQuantity = 1, RewardPrice = 5m, MaxRepeats = 2, Reach = new { PriceTierIds = new[] { gold } }
        });
        await CreateAsync("/bundles", new
        {
            Name = "First aid set", Price = 11m, Reach = reach,
            Items = new[] { new { ProductId = plasters, Quantity = 2m }, new { ProductId = scissors, Quantity = 1m } }
        });
        await CreateAsync("/mix-and-match", new
        {
            Name = "Three soaps", Quantity = 3, Price = 9m, ProductIds = new[] { rose, lemon }, Reach = reach
        });
        await CreateAsync("/spend-thresholds", new { Name = "Spend 100", MinimumSpend = 100m, Discount = 5m, Reach = reach });
        await CreateAsync("/spend-thresholds", new { Name = "Spend 200", MinimumSpend = 200m, Discount = 15m, Reach = reach });

        // Neither of these is for this customer today.
        await CreateAsync("/spend-thresholds", new
        {
            Name = "Next week", MinimumSpend = 2m, Discount = 1m,
            Reach = new { StartsOn = Today.AddDays(7), CustomerIds = new[] { customer } }
        });
        (_, int elsewhere) = await site.AddRepAsync();
        await CreateAsync("/spend-thresholds", new
        {
            Name = "Someone else's", MinimumSpend = 2m, Discount = 1m,
            Reach = new { CustomerIds = new[] { await FindCustomerAsync(elsewhere) } }
        });

        RepSnapshot snapshot = await site.DownloadAsync(rep);
        var prices = new LocationPrices(snapshot, snapshot.FindLocation(location)!, Today);
        List<Line[]> orders = [];
        Assert.Equal(
            ["First aid set", "Lotion deal", "Spend 100", "Spend 200", "Summer", "Three soaps"],
            prices.Promotions.Select(terms => terms.Name));

        // Prices alone: a tier, breaks on both sides of a step, and a lower price that the rep gives.
        await CompareAsync([new Line(bandage, 5m)]);
        await CompareAsync([new Line(bandage, 6m), new Line(scissors, 1m)]);
        await CompareAsync([new Line(bandage, 12m, 7.5m), new Line(old, 3m, 4m)]);

        // Each shape close to its offer, at it and beyond it.
        Assert.Contains(
            (await CompareAsync([new Line(suncream, 6m), new Line(sunSpray, 3m)])).WithinReach, offer => offer.Terms.Name == "Summer");
        await CompareAsync([new Line(suncream, 6m), new Line(sunSpray, 4m)]);
        await CompareAsync([new Line(suncream, 24m), new Line(sunSpray, 1m), new Line(aftersun, 3m)]);
        await CompareAsync([new Line(handCream, 3m)]);
        await CompareAsync([new Line(handCream, 10m), new Line(lotion, 3m)]);
        await CompareAsync([new Line(plasters, 2m)]);
        await CompareAsync([new Line(plasters, 5m), new Line(scissors, 2m)]);
        await CompareAsync([new Line(rose, 2m)]);
        await CompareAsync([new Line(rose, 4m), new Line(lemon, 3m)]);

        // An offer keeps out the rep's own discount. Free goods stay outside offers and the spend.
        await CompareAsync([new Line(rose, 1m, 3.5m), new Line(lemon, 1m)]);
        await CompareAsync([new Line(rose, 2m, 3.5m), new Line(lemon, 1m)]);
        await CompareAsync([new Line(old, 4m), new Line(old, 3m, IsFree: true)]);
        await CompareAsync([new Line(old, 5m, IsFree: true)]);

        // Everything at once, over both spends.
        PricedOrder order = await CompareAsync(
        [
            new Line(suncream, 12m), new Line(sunSpray, 2m), new Line(handCream, 4m), new Line(lotion, 1m),
            new Line(plasters, 2m), new Line(scissors, 1m), new Line(rose, 3m), new Line(bandage, 12m, 7.5m),
            new Line(last, 2m), new Line(old, 1m, IsFree: true)
        ]);
        Assert.Equal(5, order.Offers.Length);
        Assert.Contains(order.Lines, line => line.IsReward && line.ProductId == aftersun);

        // The server takes each of them as an Order of the tablet, at the total that the customer was told.
        Assert.NotEmpty(orders);
        foreach (Line[] lines in orders)
        {
            CapturedOrder taken = snapshot.TakeOrder(location, lines);
            int id = (await site.SendAcceptedAsync(taken, rep)).Id;
            JsonElement saved = await api.GetFromJsonAsync<JsonElement>($"/api/v1/staff/rep/locations/{location}/orders/{id}");
            Assert.Equal("Pending", saved.GetProperty("state").GetString());
            Assert.Equal(
                prices.Price(Array.ConvertAll(lines, Enter)).Lines
                    .Select(line => (line.ProductId, line.Quantity, line.UnitPrice!.Value, line.IsFree, line.IsReward)),
                saved.GetProperty("lines").EnumerateArray().Select(line => (
                    line.GetProperty("productId").GetGuid(), line.GetProperty("quantity").GetDecimal(),
                    line.GetProperty("unitPrice").GetDecimal(), line.GetProperty("isFree").GetBoolean(),
                    line.GetProperty("isReward").GetBoolean())));
        }

        // Prices the lines on both, and says what the tablet made of them.
        async Task<PricedOrder> CompareAsync(Line[] lines)
        {
            orders.Add(lines);
            JsonElement server = await PriceOnServerAsync(rep, location, lines);
            PricedOrder tablet = prices.Price(Array.ConvertAll(lines, Enter));

            AssertSame(server, "lines", tablet.Lines);
            AssertSame(server, "offers", tablet.Offers);
            AssertSame(server, "withinReach", tablet.WithinReach);
            Assert.Equal(server.GetProperty("freeRemaining").GetDecimal(), tablet.FreeRemaining);
            return tablet;
        }
    }

    [Fact]
    public async Task Should_LeaveOutWhatTheRepMayNotSee_When_APromotionOrTierNamesIt()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        int customer = await FindCustomerAsync(location);
        Guid seen = await AddProductAsync("Seen Gel", 10m), hidden = await AddProductAsync("Hidden Gel", 10m);
        int tier = await AddTierAsync("Gel list", null), unused = await AddTierAsync("Unused list", 5m);
        await SetTermsAsync(tier, seen, new TierTerms(9m, null));
        await SetTermsAsync(tier, hidden, new TierTerms(8m, null));
        await SetTiersAsync(customer, tier);
        int hiddenRange = await AddRangeAsync("Hidden Range", hidden), mixedRange = await AddRangeAsync("Mixed Range", seen, hidden);
        var reach = new { CustomerIds = new[] { customer } };
        await CreateAsync("/bundles", new
        {
            Name = "Both gels", Price = 11m, Reach = reach,
            Items = new[] { new { ProductId = seen, Quantity = 1m }, new { ProductId = hidden, Quantity = 1m } }
        });
        await CreateAsync("/mix-and-match", new { Name = "Only hidden", Quantity = 2, Price = 9m, RangeId = hiddenRange, Reach = reach });
        await CreateAsync("/mix-and-match", new { Name = "Mixed gels", Quantity = 2, Price = 9m, RangeId = mixedRange, Reach = reach });
        await site.RestrictAsync(hidden);

        RepSnapshot snapshot = await site.DownloadAsync(rep);

        Assert.DoesNotContain("Hidden", JsonSerializer.Serialize(snapshot, Json));
        Assert.DoesNotContain($"{hidden}", JsonSerializer.Serialize(snapshot, Json));
        SnapshotPromotion only = Assert.Single(snapshot.Pricing.Promotions, promotion => promotion.CustomerIds.Contains(customer));
        Assert.Equal("Mixed gels", only.Terms.Name);
        Assert.Equal([seen], only.ProductIds);
        SnapshotPriceTier sent = Assert.Single(snapshot.Pricing.PriceTiers);
        Assert.Equal(tier, sent.Id);
        Assert.NotEqual(unused, sent.Id);
        Assert.Equal(seen, Assert.Single(sent.Products).ProductId);
    }

    [Fact]
    public async Task Should_StartAndEndPromotionsWithTheirDays_When_ASnapshotIsUsedPastMidnight()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        int[] customers = [await FindCustomerAsync(location)];
        await CreateAsync("/spend-thresholds", new
        {
            Name = "Last day", MinimumSpend = 10m, Discount = 1m, Reach = new { EndsOn = Today, CustomerIds = customers }
        });
        await CreateAsync("/spend-thresholds", new
        {
            Name = "From tomorrow", MinimumSpend = 20m, Discount = 2m,
            Reach = new { StartsOn = Today.AddDays(1), CustomerIds = customers }
        });

        RepSnapshot snapshot = await site.DownloadAsync(rep);

        Assert.Equal(["Last day"], NamesOn(Today));
        Assert.Equal(["From tomorrow"], NamesOn(Today.AddDays(1)));

        IEnumerable<string> NamesOn(DateOnly day) =>
            new LocationPrices(snapshot, snapshot.FindLocation(location)!, day).Promotions.Select(terms => terms.Name);
    }

    private static DateOnly Today => RepTablet.Today;

    /// <summary>Reads what the tablet prices from JSON, as the types within it have the same names as the website's.</summary>
    private static EnteredLine Enter(Line line) => JsonSerializer.SerializeToElement(new
    {
        ProductId = line.Product, line.Quantity, Unit = "Each", line.IsFree,
        Override = line.Price is { } price ? new { Price = price, RepTablet.Reason } : null
    }, Json).Deserialize<EnteredLine>(Json)!;

    /// <summary>Compares part of the server's order with what the tablet made of the same.</summary>
    private static void AssertSame<T>(JsonElement server, string name, T[] tablet) => Assert.Equal(
        server.GetProperty(name).Deserialize<T[]>(Json)!.Select(row => JsonSerializer.Serialize(row, Comparable)),
        tablet.Select(row => JsonSerializer.Serialize(row, Comparable)));

    private sealed class Amounts : JsonConverter<decimal>
    {
        public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.GetDecimal();

        public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
            writer.WriteRawValue(value.ToString("G29", CultureInfo.InvariantCulture));
    }

    /// <summary>Builds a Draft with the lines, reads what the website would show of it and deletes it.</summary>
    private async Task<JsonElement> PriceOnServerAsync(StaffSite.Account rep, int location, Line[] lines)
    {
        using HttpClient api = site.Api(rep);
        string orders = $"/api/v1/staff/rep/locations/{location}/orders";
        using HttpResponseMessage started = await api.PostAsJsonAsync(orders, new
        {
            SubmissionId = Guid.NewGuid(), ProductId = lines[0].Product, lines[0].Quantity, lines[0].IsFree
        });
        started.EnsureSuccessStatusCode();
        string order = $"{orders}/{(await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32()}";

        // A price that the rep lowers comes before the other lines, as an offer that they earn would refuse it.
        foreach (Line line in lines)
        {
            string address = $"{order}/lines/{line.Product}";
            using HttpResponseMessage set = await api.PutAsJsonAsync(
                line.IsFree ? $"{address}/free" : address, new { line.Quantity });
            set.EnsureSuccessStatusCode();
            if (line.Price is { } price)
            {
                using HttpResponseMessage lowered = await api.PutAsJsonAsync(
                    $"{address}/override", new { Price = price, RepTablet.Reason });
                lowered.EnsureSuccessStatusCode();
            }
        }

        JsonElement read = await api.GetFromJsonAsync<JsonElement>(order);
        using HttpResponseMessage deleted = await api.DeleteAsync(order);
        deleted.EnsureSuccessStatusCode();
        return read;
    }

    private async Task CreateAsync(string kind, object promotion)
    {
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpResponseMessage created = await api.PostAsJsonAsync($"{PromotionsApi}{kind}", promotion);
        Assert.True(
            created.StatusCode == HttpStatusCode.Created, $"{promotion}: {await created.Content.ReadAsStringAsync()}");
    }

    private async Task<T> UseAsync<T>(Func<IServiceProvider, Task<T>> use)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await use(scope.ServiceProvider);
    }

    private Task<int> FindCustomerAsync(int location) => UseAsync(services =>
        services.GetRequiredService<OrderingDbContext>().Locations
            .Where(l => l.Id == location).Select(l => l.CustomerId).SingleAsync());

    private Task<Guid> AddProductAsync(string name, decimal price) => UseAsync(async services =>
        (await services.GetRequiredService<CatalogStore>()
            .TryAddAsync(name.ToUpperInvariant().Replace(' ', '-'), name, price)).Item!.Id);

    private Task<int> MarkAsync(Guid product, ProductAvailability availability) => UseAsync(services =>
        services.GetRequiredService<OrderingDbContext>().CatalogItems.Where(item => item.Id == product)
            .ExecuteUpdateAsync(item => item
                .SetProperty(i => i.MarkedAs, availability)
                .SetProperty(i => i.RunOutQuantity, availability == ProductAvailability.RunOut ? 3m : null)
                .SetProperty(i => i.RunOutSinceUtc, availability == ProductAvailability.RunOut ? DateTimeOffset.UtcNow : null)));

    private Task<int> AddTierAsync(string name, decimal? percentOff) => UseAsync(async services =>
        (await services.GetRequiredService<PriceTierStore>().AddAsync(name, percentOff))!.Id);

    private async Task SetTermsAsync(int tier, Guid product, TierTerms terms) => Assert.Equal(
        ChangePriceTierStatus.Saved,
        await UseAsync(services => services.GetRequiredService<PriceTierStore>().SetTermsAsync(
            tier, [new TierTermsChange(product, terms, UnitOfMeasure.Each, TierTerms.None)])));

    private async Task SetTiersAsync(int customer, params int[] tiers) => Assert.Equal(
        SetCustomerPriceTiersStatus.Saved,
        await UseAsync(services => services.GetRequiredService<CustomerPriceTierStore>().SetAsync(customer, tiers, [])));

    private async Task AddBreakAsync(Guid product, decimal from, decimal price) => Assert.Equal(
        AddQuantityBreakStatus.Added,
        (await UseAsync(services => services.GetRequiredService<QuantityBreakStore>()
            .AddAsync(product, from, price, UnitOfMeasure.Each))).Status);

    private Task<int> AddRangeAsync(string name, params Guid[] products) => UseAsync(async services =>
        (await services.GetRequiredService<ProductRangeStore>().CreateAsync(name, products.ToHashSet())).Range!.Id);

    private Task<bool> AllowAsync(StaffSite.Account rep, Allowances allowances) => UseAsync(async services =>
    {
        await services.GetRequiredService<RepAllowanceStore>()
            .SetAsync(new StaffMember(rep.Subject, "Rep", null), allowances);
        return true;
    });
}
