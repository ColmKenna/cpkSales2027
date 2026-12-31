using System.Collections;
using System.Globalization;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Features.Visits;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Prices;
using App = Sales.Tablet.Core.App;

namespace Sales.Tablet.UnitTests;

/// <summary>
///     The "Prices and offers" page. That the prices themselves are the server's is for TabletPriceTests in the
///     integration tests.
/// </summary>
public sealed class PricesTests : IAsyncLifetime
{
    private static readonly SpendThresholdTermsDto Spend = new("Winter spend", 50m, 5m);

    private readonly TestTablet _tablet = new();
    private BunitContext _app = null!;
    private IRenderedComponent<App> _screen = null!;

    public PricesTests() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-IE");

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
            await _app.DisposeAsync();
        _tablet.Dispose();
    }

    [Fact]
    public async Task Should_ShowTheBestPriceAndTheNextBreak_When_ThereIsNoConnection()
    {
        await OpenAsync(day => day.With(1, location => location with { PriceTierIds = [7] }) with
        {
            Pricing = day.Pricing with { PriceTiers = [new(7, "Gold", 10m, []), new(8, "Not theirs", 50m, [])] }
        });
        _tablet.IsOnline = false;
        await GoAsync("locations/1");
        await GoAsync(_screen.FindAll("a").Single(link => link.TextContent == "Prices and offers").GetAttribute("href")!);

        await SearchAsync("cream");
        Assert.Contains("€9.00", Text("#products"));
        Assert.Contains("Gold", Text("#products"));
        Assert.DoesNotContain("Not theirs", _screen.Markup);
        await ClickAsync("Add: Hand Cream");
        await ClickAsync("Add: Hand Cream", isThere: false);
        await SetAsync(Days.Cream, "10");
        Assert.Contains("10 at €9.00 each", Text(Line(Days.Cream)));
        Assert.Contains("Total without tax: €90.00", Text(".order-total"));
        Assert.Contains("2 more for €8.00 each — save €12.00 on 12", Text(".break-prompt"));

        await SetAsync(Days.Cream, "12");
        Assert.Contains("12 at €8.00 each", Text(Line(Days.Cream)));
        Assert.Contains("Total without tax: €96.00", Text(".order-total"));
        Assert.Empty(_screen.FindAll(".break-prompt"));
    }

    [Fact]
    public async Task Should_ShowEachCustomersOwnPrices_When_TheRepGoesToAnotherLocation()
    {
        await OpenAsync(day => day.With(1, location => location with { PriceTierIds = [7] }) with
        {
            Pricing = day.Pricing with { PriceTiers = [new(7, "Gold", 10m, [])] }
        });
        await SearchAsync("cream");
        Assert.Contains("€9.00", Text("#products"));

        // The search stays, so the same products get other prices.
        await GoAsync("locations/2/prices");
        Assert.Contains("€10.00", Text("#products"));
        Assert.DoesNotContain("€9.00", Text("#products"));

        await GoAsync("locations/1/prices");
        Assert.Contains("€9.00", Text("#products"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("two")]
    [InlineData("1.3")]
    public async Task Should_LeaveALineOutOfTheTotal_When_ItsQuantityIsNotOne(string quantity)
    {
        await OpenAsync(day => day);
        await AddAsync(Days.Plasters);
        await AddAsync(Days.Gauze);
        Assert.Equal("0.5", _screen.Find($"#quantity-{Days.Gauze.Id}").GetAttribute("value"));

        await SetAsync(Days.Gauze, quantity);

        Assert.Contains("Total without tax: €4.00, without 1 line that has a problem", Text(".order-total"));
        Assert.Equal("true", _screen.Find($"#quantity-{Days.Gauze.Id}").GetAttribute("aria-invalid"));
        Assert.NotEmpty(Text($"#quantity-{Days.Gauze.Id}-error"));

        await SetAsync(Days.Gauze, "1.5");
        Assert.Contains("Total without tax: €7.00", Text(".order-total"));
        Assert.DoesNotContain("problem", Text(".order-total"));
    }

    [Fact]
    public async Task Should_AddWhatAnOfferNeedsAndSayWhenItIsLost_When_TheQuantityChanges()
    {
        var terms = new BuyXGetYTermsDto("Plaster deal", "Plasters", false, 5m, "Each", "Hand Cream", 1m, "Each", 0m, 1);
        await OpenAsync(day => day.With(terms, promotion => promotion with
        {
            ProductIds = [Days.Plasters.Id], RewardId = Days.Cream.Id
        }));
        Assert.Contains("Buy 5 Plasters, get 1 Hand Cream free", Text("#promotions"));
        await AddAsync(Days.Plasters);
        Assert.Empty(_screen.FindAll("#offers"));

        await SetAsync(Days.Plasters, "3");
        Assert.Contains("Add 2 more Plasters to get 1 Hand Cream free, worth €10.00", Text("#offers"));
        await _screen.FindAll("#offers button").Single().ClickAsync();
        Assert.Equal("5", _screen.Find($"#quantity-{Days.Plasters.Id}").GetAttribute("value"));
        Assert.Contains("1 Hand Cream free", Text("#offers"));
        Assert.Contains("1 free with an offer", Text("#quote"));
        Assert.Contains("Offer: Plaster deal", Text(Line(Days.Plasters)));
        Assert.Contains("Total without tax: €20.00", Text(".order-total"));

        await SetAsync(Days.Plasters, "4");
        Assert.Contains("Plaster deal no longer applies.", Text("#offers [role=alert]"));
        await SetAsync(Days.Plasters, "3");
        Assert.Empty(_screen.FindAll("#offers [role=alert]"));
    }

    [Fact]
    public async Task Should_LowerAPriceOnlyToTheFloor_When_TheRepOverridesIt()
    {
        await OpenAsync(day => day);
        await AddAsync(Days.Cream);
        await ClickAsync("Price Override: Hand Cream");
        Assert.Contains("You can go down to €9.00 each", Text("#override-floor"));
        Assert.Equal("Your price", Text("label[for=override-price]"));

        foreach (string refused in new[] { "8.99", "10", "nine" })
        {
            await _screen.Find("#override-price").InputAsync(refused);
            await ClickAsync("Apply");
            Assert.NotEmpty(Text("#override-price-error"));
        }

        await _screen.Find("#override-price").InputAsync("9");
        await ClickAsync("Apply");
        Assert.Empty(_screen.FindAll("#override-price"));
        Assert.Contains("1 at €9.00 each", Text(Line(Days.Cream)));
        Assert.Contains("Total without tax: €9.00", Text(".order-total"));

        // The break is cheaper than the rep's price.
        await SetAsync(Days.Cream, "12");
        Assert.Contains("Total without tax: €96.00", Text(".order-total"));

        await SetAsync(Days.Cream, "2");
        await ClickAsync("Price Override: Hand Cream");
        await ClickAsync("Remove Price Override");
        Assert.Contains("Total without tax: €20.00", Text(".order-total"));
    }

    [Fact]
    public async Task Should_AskForANewPrice_When_ASyncLowersTheRepsAllowance()
    {
        await OpenAsync(day => day);
        await AddAsync(Days.Cream);
        await ClickAsync("Price Override: Hand Cream");
        await _screen.Find("#override-price").InputAsync("9");
        await ClickAsync("Apply");
        await ClickAsync("Price Override: Hand Cream");
        Assert.Empty(_screen.FindAll("button[aria-label='Price Override: Hand Cream'][aria-describedby]"));

        ChangeDay(day => day with { Pricing = day.Pricing with { DiscountPercent = 5m } });
        await SyncAsync();

        string problem = _screen.Find("button[aria-label='Price Override: Hand Cream']").GetAttribute("aria-describedby")!;
        Assert.StartsWith("Your discount allowance goes down to €9.50 each on this now.", Text($"#{problem}"));
        Assert.Contains("You can go down to €9.50 each", Text("#override-floor"));
    }

    [Fact]
    public async Task Should_KeepTheRepsPriceOutOfAnOffer_When_TheLineIsInOne()
    {
        var mix = new MixAndMatchTermsDto("Two creams", 2, 15m, null, [Days.Cream.Name]);
        await OpenAsync(day => day.With(mix, promotion => promotion with { ProductIds = [Days.Cream.Id] }));
        await AddAsync(Days.Cream);
        await ClickAsync("Price Override: Hand Cream");
        await _screen.Find("#override-price").InputAsync("9");
        await ClickAsync("Apply");

        await SetAsync(Days.Cream, "2");

        Assert.Contains("can't be combined with another discount. The price that you gave isn't used meanwhile.", Text(Line(Days.Cream)));
        Assert.Contains("Total without tax: €15.00", Text(".order-total"));
        await ClickAsync("Price Override: Hand Cream");
        Assert.Empty(_screen.FindAll("#override-price"));
        await SetAsync(Days.Cream, "1");
        Assert.Contains("Total without tax: €9.00", Text(".order-total"));
    }

    [Fact]
    public async Task Should_GiveFreeOnlyWithinTheMonthsAllowance_When_AProductIsDiscontinuing()
    {
        await OpenAsync(day => day.With(Days.Cream, product => product with { Availability = "Discontinuing" }));
        await SearchAsync("plasters");
        await ClickAsync("Give free: Plasters", isThere: false);
        await SearchAsync("cream");
        await ClickAsync("Give free: Hand Cream");
        Assert.Contains("You have 2 of your 10 free of charge left this month after this.", Text("#quote"));

        await FreeAsync("4");
        Assert.Contains("Enter 3 or less.", Text($"#free-{Days.Cream.Id}-error"));
        await FreeAsync("3");
        Assert.Contains("You have 0 of your 10 free of charge left", Text("#quote"));
        Assert.Contains("Total without tax: €0.00", Text(".order-total"));

        // A new month brings the whole allowance back.
        _tablet.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 31, 20, 0, 0, TimeSpan.Zero));
        await SignInAgainAsync();
        await SearchAsync("cream");
        await ClickAsync("Give free: Hand Cream");
        _tablet.Clock.Advance(TimeSpan.FromHours(5));
        await FreeAsync("10");
        Assert.Contains("You have 0 of your 10 free of charge left", Text("#quote"));
    }

    [Fact]
    public async Task Should_StartAndEndOffersWithTheirDays_When_TheAppStaysOpenOverMidnight()
    {
        _tablet.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 28, 20, 0, 0, TimeSpan.Zero));
        var today = new DateOnly(2026, 12, 28);
        await OpenAsync(day => day
            .With(Spend with { Name = "Last day" }, promotion => promotion with { EndsOn = today })
            .With(Spend with { Name = "From tomorrow" }, promotion => promotion with { StartsOn = today.AddDays(1) })
            .With(Spend with { Name = "Someone else's" }, promotion => promotion with { IsForEveryone = false, CustomerIds = [20] })
            .With(Spend with { Name = "By tier" }, promotion => promotion with { IsForEveryone = false, PriceTierIds = [7] })
            .With(1, location => location with { PriceTierIds = [7] }));
        Assert.Equal(["By tier", "Last day"], Promotions());

        _tablet.Clock.Advance(TimeSpan.FromHours(5));
        await GoAsync("locations/1");
        await GoAsync("locations/1/prices");

        Assert.Equal(["By tier", "From tomorrow"], Promotions());

        string[] Promotions() => [.. _screen.FindAll("#promotions strong").Select(name => name.TextContent)];
    }

    [Fact]
    public async Task Should_KeepTheQuoteAndSayWhatIsWrong_When_ASyncChangesItsProducts()
    {
        await OpenAsync(day => day.With(Spend));
        await AddAsync(Days.Cream);
        await SetAsync(Days.Cream, "5");
        await AddAsync(Days.Plasters);
        await AddAsync(Days.Gauze);
        Assert.Contains("Winter spend", Text("#offers"));

        ChangeDay(day => (day with { Products = [.. day.Products.Where(product => product.Id != Days.Gauze.Id)] })
            .With(Days.Plasters, product => product with { Availability = "Unavailable" })
            .With(Days.Cream, product => product with { BasePrice = 12m }));
        await SyncAsync();

        Assert.Contains("Total without tax: €60.00, without 2 lines that have a problem", Text(".order-total"));
        Assert.Contains("Can't be ordered", Text(Line(Days.Plasters)));
        Assert.Contains("No longer available to you. Remove it.", Text(Line(Days.Gauze)));

        // A Sync is not something that the rep did to the offer.
        Assert.Empty(_screen.FindAll("#offers"));
        await ClickAsync("Remove Gauze Roll");
        await ClickAsync("Remove Plasters");
        Assert.DoesNotContain("problem", Text(".order-total"));
        await SearchAsync("plasters");
        await ClickAsync("Add: Plasters", isThere: false);
    }

    [Fact]
    public async Task Should_LeadBack_When_TheLocationIsNotOnTheTablet()
    {
        await OpenAsync(day => day);
        await GoAsync("locations/99/prices");
        Assert.Equal("Location not on this tablet", Text("h1"));
    }

    [Fact]
    public async Task Should_StartAnEmptyQuote_When_TheRepOpensAnotherLocation()
    {
        await OpenAsync(day => day);
        await AddAsync(Days.Cream);
        await GoAsync("locations/2/prices");
        Assert.Contains("Harbour Chemist", Text("main"));
        Assert.Empty(_screen.FindAll("#quote"));
    }

    [Fact]
    public void Should_MatchTheOffersOnce_When_AnOrderIsPriced()
    {
        // 5 Plasters earn the only reward. 1 more Cream makes a pair, and the spend is between two thresholds.
        RepSnapshot day = Days.Of("colm", _tablet.Clock.GetUtcNow())
            .With(
                new BuyXGetYTermsDto("Plaster deal", "Plasters", false, 5m, "Each", "Hand Cream", 1m, "Each", 0m, 1),
                promotion => promotion with { ProductIds = [Days.Plasters.Id], RewardId = Days.Cream.Id })
            .With(
                new MixAndMatchTermsDto("Two creams", 2, 15m, null, [Days.Cream.Name]),
                promotion => promotion with { ProductIds = [Days.Cream.Id] })
            .With(Spend with { Name = "Spend 25", MinimumSpend = 25m, Discount = 2m })
            .With(Spend);
        var prices = new LocationPrices(day, day.Locations.Single(location => location.Match.Id == 1), day.Today.Date);
        EnteredLine[] entered = [new(Days.Plasters.Id, 5m, "Each"), new(Days.Cream.Id, 1m, "Each")];
        OfferInput input = prices.ReadOfferInput(entered);
        var candidates = new CountedCandidates(input.Candidates);

        PricedOrder priced = prices.Price(entered, input with { Candidates = candidates });

        Assert.Equal([("Plaster deal", 1m, 0m, 10m), ("Spend 25", 1m, 2m, 2m)],
            priced.Offers.Select(offer => (offer.Terms!.Name, offer.Quantity, offer.Discount, offer.Saving!.Value)));
        Assert.Equal([(Days.Cream.Id, 1m, false), (Days.Cream.Id, 1m, true), (Days.Plasters.Id, 5m, false)],
            priced.Lines.OrderBy(line => line.Product!.Name).ThenBy(line => line.IsReward)
                .Select(line => (line.ProductId, line.Quantity, line.IsReward)));
        Assert.Equal([(Days.Plasters.Id, 1, 5m)],
            priced.Lines.SelectMany(line => line.Offers, (line, offer) => (line.ProductId, offer.PromotionId, offer.Quantity)));
        Assert.Equal([("Two creams", 0m, 5m, 0m), ("Winter spend", 20m, 3m, 2m)],
            priced.WithinReach.Select(offer => (offer.Terms.Name, offer.MoreSpend, offer.Saving, offer.InsteadOf)));

        // Once to match the offers, once to go through what is within reach, and once to try the second Cream out.
        Assert.Equal(3, candidates.Reads);
    }

    /// <summary>Counts how often the promotions are gone through. Matching them to an order's lines does so once.</summary>
    private sealed class CountedCandidates(IReadOnlyList<OfferCandidate> candidates) : IReadOnlyList<OfferCandidate>
    {
        public int Reads { get; private set; }
        public int Count => candidates.Count;
        public OfferCandidate this[int index] => candidates[index];

        public IEnumerator<OfferCandidate> GetEnumerator()
        {
            Reads++;
            return candidates.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Signs in to a changed day and opens the prices of its first location.</summary>
    private async Task OpenAsync(Func<RepSnapshot, RepSnapshot> change)
    {
        ChangeDay(change);
        await SignInAgainAsync();
    }

    private void ChangeDay(Func<RepSnapshot, RepSnapshot> change) =>
        _tablet.Day = rep => change(Days.Of(rep, _tablet.Clock.GetUtcNow()));

    private async Task SignInAgainAsync()
    {
        if (_app is not null)
            await _app.DisposeAsync();
        _app = _tablet.Start();
        _screen = _app.Render<App>();
        _screen.WaitForElement(".card button");
        await _screen.Find(".card button").ClickAsync();
        await GoAsync("locations/1/prices");
    }

    private Task GoAsync(string address) =>
        _screen.InvokeAsync(() => _app.Services.GetRequiredService<NavigationManager>().NavigateTo(address));

    private Task SyncAsync() => _screen.Find("header button").ClickAsync();
    private Task SearchAsync(string text) => _screen.Find("#product-search").InputAsync(text);

    private async Task AddAsync(SnapshotProduct product)
    {
        await SearchAsync(product.Name);
        await ClickAsync($"Add: {product.Name}");
    }

    private Task SetAsync(SnapshotProduct product, string quantity) =>
        _screen.Find($"#quantity-{product.Id}").InputAsync(quantity);

    private Task FreeAsync(string quantity) => _screen.Find($"#free-{Days.Cream.Id}").InputAsync(quantity);

    private static string Line(SnapshotProduct product) => $"#line-quantity-{product.Id}";

    /// <summary>What a reader sees there, with single spaces.</summary>
    private string Text(string selector) =>
        string.Join(' ', _screen.Find(selector).TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Clicks the button with this label or text.</summary>
    private async Task ClickAsync(string name, bool isThere = true)
    {
        IElement? button = _screen.FindAll("button")
            .SingleOrDefault(button => (button.GetAttribute("aria-label") ?? button.TextContent.Trim()) == name);
        Assert.Equal(isThere, button is not null);
        if (button is not null)
            await button.ClickAsync();
    }
}
