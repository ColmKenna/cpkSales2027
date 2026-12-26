using System.Globalization;
using Sales.Web.Services;

namespace Sales.Api.UnitTests;

public sealed class BreakPromptTests
{
    private static readonly MeasureDto Each = new("Each", 1m, 1m);

    [Theory]
    [InlineData("4", null)]
    [InlineData("5", "5 more for €2.00 each — save €4.00 on 10")]
    [InlineData("8", "2 more for €2.00 each — save €4.00 on 10")]
    [InlineData("9", "1 more for €2.00 each — save €4.00 on 10")]
    [InlineData("10", null)]
    [InlineData("14", null)]
    [InlineData("15", "15 more for €1.75 each — save €7.50 on 30")]
    [InlineData("29", "1 more for €1.75 each — save €7.50 on 30")]
    [InlineData("30", null)]
    [InlineData("8.5", null)]
    [InlineData("0", null)]
    public void Should_PromptForTheNextBreak_When_TheQuantityIsAtLeastHalfOfIt(string quantity, string? expected) =>
        Assert.Equal(expected, Describe(Product(2.40m, Each, (10m, 2m), (30m, 1.75m)), quantity));

    [Theory]
    [InlineData("1", null)]
    [InlineData("1.5", "1 kg more for €4.00 per kg — save €2.50 on 2.5 kg")]
    [InlineData("2", "0.5 kg more for €4.00 per kg — save €2.50 on 2.5 kg")]
    [InlineData("2.2", null)]
    [InlineData("2.5", null)]
    public void Should_PromptInTheUnit_When_TheProductIsSoldByMeasure(string quantity, string? expected) =>
        Assert.Equal(expected, Describe(Product(5m, new MeasureDto("Kilogram", 1m, 0.5m), (2.5m, 4m)), quantity));

    [Theory]
    [InlineData("4", "4 litres more for €4.00 per litre — save €8.00 on 8 litres")]
    [InlineData("6", "2 litres more for €4.00 per litre — save €8.00 on 8 litres")]
    public void Should_AskForAQuantityThatCanBeOrdered_When_TheBreakIsBetweenSteps(string quantity, string expected) =>
        Assert.Equal(expected, Describe(Product(5m, new MeasureDto("Litre", 2m, 2m), (7m, 4.5m), (7.5m, 4m)), quantity));

    [Fact]
    public void Should_NotPrompt_When_TheBreakCannotBeOrdered()
    {
        RepProductDto product = Product(2.40m, Each, (10m, 2m));

        Assert.Null(Describe(product with { RunOutRemaining = 9m }, "8"));
        Assert.NotNull(Describe(product with { RunOutRemaining = 10m }, "8"));
        Assert.Null(Describe(product with { Availability = "Unavailable" }, "8"));
        Assert.Null(Describe(Product(5m, new MeasureDto("Metre", 1m, 60_000m), (70_000m, 4m)), "60001"));
        Assert.Null(Describe(Product(2.40m, Each), "8"));
    }

    private static RepProductDto Product(decimal price, MeasureDto measure, params (decimal From, decimal Price)[] breaks) =>
        new(Guid.NewGuid(), "SPF30", "SPF30", price, measure, "Active")
        {
            Breaks = [.. breaks.Select(step => new PriceStepDto(step.From, step.Price))]
        };

    private static string? Describe(RepProductDto product, string text)
    {
        CultureInfo before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-IE");
        try
        {
            decimal quantity = decimal.Parse(text, CultureInfo.InvariantCulture);
            return BreakPrompt.Find(product, quantity) is { } prompt
                ? $"{prompt.MoreText(quantity)} {prompt.OfferText(isInOffer: false)}"
                : null;
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }
}
