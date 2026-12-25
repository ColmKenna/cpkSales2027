using Sales.Api.Features.Catalog;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class OrderOffersTests
{
    private static readonly Guid Spf30 = new("00000000-0000-0000-0000-000000000001");
    private static readonly Guid Spf50 = new("00000000-0000-0000-0000-000000000002");
    private static readonly Guid Aftersun = new("00000000-0000-0000-0000-000000000003");

    [Theory]
    [InlineData(9, null, 0)]
    [InlineData(10, null, 2)]
    [InlineData(19, null, 2)]
    [InlineData(35, null, 6)]
    [InlineData(35, 2, 4)]
    public void Should_GiveTheRewardForEveryFullQuantity_When_ItIsFree(int bought, int? maxRepeats, int expected)
    {
        IReadOnlyList<OrderOffer> offers = OrderOffers.Find([Line(Spf30, bought)], [Offer(1, maxRepeats: maxRepeats)]);

        Assert.Equal(expected, offers.Sum(offer => offer.Quantity));
        Assert.All(offers, offer =>
        {
            Assert.Equal(0m, offer.Discount);
            Assert.Equal([Spf30], offer.ProductIds);
        });
    }

    [Theory]
    [InlineData(10, 0, 2, 0, 0)] // Earned, but not on the order yet.
    [InlineData(10, 1, 2, 1, 3)]
    [InlineData(10, 5, 2, 2, 6)]
    [InlineData(20, 5, 4, 4, 12)]
    [InlineData(9, 5, 0, 0, 0)]
    public void Should_LowerThePriceOfWhatIsOnTheOrder_When_TheRewardIsNotFree(
        int bought, int onOrder, int earned, int quantity, int discount)
    {
        OfferLine[] lines = [Line(Spf30, bought), .. onOrder > 0 ? [Line(Aftersun, onOrder, 8m)] : Array.Empty<OfferLine>()];

        OrderOffer? offer = OrderOffers.Find(lines, [Offer(1, price: 5m)]).SingleOrDefault();

        Assert.Equal((earned, quantity, discount), (offer?.Earned ?? 0m, offer?.Quantity ?? 0m, offer?.Discount ?? 0m));
        Assert.Equal(quantity > 0, offer?.Applies ?? false);
    }

    [Theory]
    [InlineData(10, 0)] // All ten are needed to earn it.
    [InlineData(11, 1)]
    [InlineData(12, 2)]
    [InlineData(22, 2)]
    [InlineData(23, 3)]
    [InlineData(24, 4)]
    public void Should_NotCountTheCheaperUnitsTwice_When_TheRewardIsTheSameProduct(int ordered, int cheaper)
    {
        OrderOffer offer = Assert.Single(OrderOffers.Find([Line(Spf30, ordered)], [Offer(1, reward: Spf30, price: 4m)]));

        Assert.Equal((cheaper, cheaper * 6m), (offer.Quantity, offer.Discount));
        Assert.True(offer.Earned >= offer.Quantity);
    }

    [Fact]
    public void Should_CountAnyMix_When_TheTriggerIsARange()
    {
        BuyXGetYCandidate range = Offer(1) with { TriggerIds = new HashSet<Guid> { Spf30, Spf50 } };

        OrderOffer offer = Assert.Single(OrderOffers.Find([Line(Spf30, 6), Line(Spf50, 5), Line(Aftersun, 90)], [range]));

        Assert.Equal(2m, offer.Quantity);
        Assert.Equal([Spf30, Spf50], offer.ProductIds);
        Assert.Empty(OrderOffers.Find(
            [Line(Spf30, 6), Line(Spf50, 5) with { Unit = UnitOfMeasure.Kilogram }], [range]));
    }

    [Fact]
    public void Should_GiveTheMostValuableFirstAndTheRestWhatIsLeft_When_OffersShareAProduct()
    {
        OfferLine[] lines = [Line(Spf30, 15), Line(Aftersun, 10, 8m)];
        BuyXGetYCandidate small = Offer(1, buy: 5, get: 1, price: 7m), large = Offer(2, price: 1m);

        OrderOffer[] both = [.. OrderOffers.Find(lines, [small, large])];

        Assert.Equal([(2, 2m, 14m), (1, 1m, 1m)], both.Select(offer => (offer.Promotion.Id, offer.Quantity, offer.Discount)));
        Assert.Equal(2, Assert.Single(OrderOffers.Find([Line(Spf30, 14), lines[1]], [small, large])).Promotion.Id);
    }

    [Fact]
    public void Should_DoNothing_When_TheLineAlreadyCostsNoMore() =>
        Assert.Empty(OrderOffers.Find([Line(Spf30, 10), Line(Aftersun, 2, 5m)], [Offer(1, price: 5m)]));

    [Fact]
    public void Should_GiveOnlyWholeRewards_When_LittleOfItIsLeft() =>
        Assert.Equal(4m, Assert.Single(OrderOffers.Find([Line(Spf30, 50)], [Offer(1) with { MostFree = 5m }])).Quantity);

    [Theory]
    [InlineData(1, 1, 1, 1, 6)]
    [InlineData(2, 5, 1, 1, 6)]
    [InlineData(2, 2, 3, 2, 12)]
    [InlineData(1, 1, 0, 0, 0)]
    public void Should_TakeTheSavingOffForEveryFullSet_When_AnOrderHasTheWholeBundle(
        int spf30, int spf50, int aftersun, int sets, int discount)
    {
        OfferLine[] lines = [Line(Spf30, spf30), Line(Spf50, spf50, 8m), .. aftersun > 0 ? [Line(Aftersun, aftersun, 6m)] : Array.Empty<OfferLine>()];

        OrderOffer? offer = OrderOffers.Find(lines, [Bundle(1, 18m, (Spf30, 1m), (Spf50, 1m), (Aftersun, 1m))]).SingleOrDefault();

        Assert.Equal((sets, discount), (offer?.Quantity ?? 0m, offer?.Discount ?? 0m));
        if (offer is not null)
            Assert.Equal([Spf30, Spf50, Aftersun], offer.ProductIds);
    }

    [Fact]
    public void Should_NotApplyTheBundle_When_ItSavesNothingOrAProductHasAnotherUnit()
    {
        BundleCandidate bundle = Bundle(1, 18m, (Spf30, 1m), (Spf50, 1m));

        Assert.Empty(OrderOffers.Find([Line(Spf30, 1), Line(Spf50, 1, 8m)], [bundle]));
        Assert.Empty(OrderOffers.Find([Line(Spf30, 1), Line(Spf50, 1, 30m) with { Unit = UnitOfMeasure.Kilogram }], [bundle]));
    }

    [Fact]
    public void Should_CountAProductTowardsOneOfferOnly_When_ABundleSharesItWithOthers()
    {
        // Each set saves 6 and needs 5. The reward needs 10 and is worth 14.
        BundleCandidate bundle = Bundle(1, 60m, (Spf30, 5m), (Spf50, 2m));
        OfferLine[] lines = [Line(Spf30, 15), Line(Spf50, 6, 8m), Line(Aftersun, 2, 8m)];

        OrderOffer[] offers = [.. OrderOffers.Find(lines, [bundle, Offer(2, price: 1m)])];

        // Three sets are worth 18 together, so they go first and leave nothing for the other.
        Assert.Equal([(1, 3m, 18m)], offers.Select(offer => (offer.Promotion.Id, offer.Quantity, offer.Discount)));
        offers = [.. OrderOffers.Find([lines[0], Line(Spf50, 2, 8m), lines[2]], [bundle, Offer(2, price: 1m)])];
        Assert.Equal([(2, 2m, 14m), (1, 1m, 6m)], offers.Select(offer => (offer.Promotion.Id, offer.Quantity, offer.Discount)));
    }

    private static BundleCandidate Bundle(int id, decimal price, params (Guid Product, decimal Quantity)[] items) =>
        new(new BundlePromotion
        {
            Id = id, Name = $"Bundle {id}", NormalizedName = $"BUNDLE {id}", BundlePrice = price, CreatedAtUtc = default,
            Items =
            [
                .. items.Select(item => new BundleItem
                {
                    ProductId = item.Product, Quantity = item.Quantity, Unit = UnitOfMeasure.Each
                })
            ]
        });

    private static OfferLine Line(Guid product, decimal quantity, decimal price = 10m) =>
        new(product, quantity, UnitOfMeasure.Each, price);

    private static BuyXGetYCandidate Offer(
        int id, decimal buy = 10m, decimal get = 2m, Guid? reward = null, decimal price = 0m, int? maxRepeats = null) =>
        new(new BuyXGetYPromotion
        {
            Id = id, Name = $"Offer {id}", NormalizedName = $"OFFER {id}", TriggerProductId = Spf30, TriggerQuantity = buy,
            TriggerUnit = UnitOfMeasure.Each, RewardProductId = reward ?? Aftersun, RewardQuantity = get,
            RewardUnit = UnitOfMeasure.Each, RewardPrice = price, MaxRepeats = maxRepeats, CreatedAtUtc = default
        }, new HashSet<Guid> { Spf30 }, Reward: null, MostFree: 99_999m);
}
