using System.Globalization;
using Sales.Web.Services;

namespace Sales.Api.UnitTests;

public sealed class PriceStartTests
{
    private static readonly MeasureDto Each = new("Each", 1m, 1m);

    [Fact]
    public void Should_StartAPriceWhereItOrItsReasonChanges_When_ABreakIsReached()
    {
        // The break at 5 changes only what the tier is compared with, and the one at 20 changes nothing.
        RepProductDto product = Product(
            12m, Each, [new("Tier A", 11m)], new(5m, 11.5m), new(10m, 10m), new(20m, 11.8m), new(30m, 9m));

        Assert.Equal(
            [
                new(1m, 11m, $"Tier A (better than the base price {12m:C})"),
                new(5m, 11m, $"Tier A (better than the 5+ price {11.5m:C})"),
                new(10m, 10m, $"quantity break 10+ (better than your tier price {11m:C})"),
                new(30m, 9m, $"quantity break 30+ (better than the 10+ price {10m:C})")
            ],
            PriceStart.ListFor(product));
    }

    [Fact]
    public void Should_CountThePriceOverride_When_TheLineHasOne()
    {
        RepProductDto product = Product(12m, Each, [], new(10m, 10m), new(30m, 9m));

        Assert.Equal(
            [
                new(1m, 9.5m, $"your Price Override (better than the base price {12m:C})"),
                new(10m, 9.5m, $"your Price Override (better than the 10+ price {10m:C})"),
                new(30m, 9m, $"quantity break 30+ (better than your Price Override {9.5m:C})")
            ],
            PriceStart.ListFor(product, 9.5m));
    }

    [Theory]
    [InlineData(null, "5")]
    [InlineData("0.5", "5")]
    [InlineData("2", "5")]
    [InlineData("2.5", "4")]
    [InlineData("3", "4")]
    // Between steps, so it can't be ordered.
    [InlineData("3.2", "5")]
    public void Should_FindThePriceForTheQuantity_When_ItCanBeOrdered(string? quantity, string price)
    {
        RepProductDto product = Product(5m, new MeasureDto("Kilogram", 1m, 0.5m), [], new PriceStepDto(2.5m, 4m));

        PriceStart found = PriceStart.Find(
            PriceStart.ListFor(product),
            product,
            quantity is null ? null : decimal.Parse(quantity, CultureInfo.InvariantCulture));
        Assert.Equal(decimal.Parse(price, CultureInfo.InvariantCulture), found.Price);
    }

    [Fact]
    public void Should_StartAtTheLeastThatCanBeOrdered_When_TheProductHasOnePrice()
    {
        RepProductDto product = Product(5m, new MeasureDto("Litre", 2m, 2m), []);

        Assert.Equal([new(2m, 5m, "base price")], PriceStart.ListFor(product));
    }

    private static RepProductDto Product(
        decimal price, MeasureDto measure, TierCandidateDto[] tiers, params PriceStepDto[] breaks) =>
        new(Guid.NewGuid(), "SPF30", "SPF30", price, measure, "Active")
        {
            BasePrice = price, TierPrices = tiers, AllBreaks = breaks
        };
}
