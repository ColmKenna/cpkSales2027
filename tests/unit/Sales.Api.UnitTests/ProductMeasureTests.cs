using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class ProductMeasureTests
{
    [Theory]
    [InlineData("1", true)]
    [InlineData("1.5", true)]
    [InlineData("99999", true)]
    [InlineData("0.5", false)]
    [InlineData("1.25", false)]
    [InlineData("0", false)]
    [InlineData("-1", false)]
    [InlineData("99999.5", false)]
    public void Should_AllowTheMinimumAndWholeSteps(string quantity, bool expected) => Assert.Equal(
        expected, new ProductMeasure(UnitOfMeasure.Kilogram, 1m, 0.5m).Allows(Parse(quantity)));

    // Steps count from the minimum, which need not be a multiple of the step.
    [Theory]
    [InlineData("0.25", true)]
    [InlineData("0.35", true)]
    [InlineData("0.3", false)]
    public void Should_CountStepsFromTheMinimum(string quantity, bool expected) => Assert.Equal(
        expected, new ProductMeasure(UnitOfMeasure.Litre, 0.25m, 0.1m).Allows(Parse(quantity)));

    [Theory]
    [InlineData(UnitOfMeasure.Each, "1.5", false)]
    [InlineData(UnitOfMeasure.Each, "3", true)]
    [InlineData(UnitOfMeasure.Metre, "0.001", true)]
    [InlineData(UnitOfMeasure.Metre, "0.0001", false)]
    public void Should_AllowAnyPreciseQuantity_When_OnlyTheUnitIsKnown(
        UnitOfMeasure unit, string quantity, bool expected) =>
        Assert.Equal(expected, ProductMeasure.AnyIn(unit).Allows(Parse(quantity)));

    [Fact]
    public void Should_ReadEachWithoutAMinimumOrStep()
    {
        Dictionary<string, string[]> errors = [];
        Assert.Equal(ProductMeasure.Each, new ProductMeasureRequest(UnitOfMeasure.Each, 7m, 0m).Read(errors));
        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(UnitOfMeasure.Kilogram, null, null, "Minimum,Step")]
    [InlineData(UnitOfMeasure.Kilogram, "0", "0.5", "Minimum")]
    [InlineData(UnitOfMeasure.Kilogram, "1", "-0.5", "Step")]
    [InlineData(UnitOfMeasure.Kilogram, "1", "0.0005", "Step")]
    [InlineData(UnitOfMeasure.Kilogram, "100000", "1", "Minimum")]
    [InlineData((UnitOfMeasure)9, "1", "1", "Unit")]
    public void Should_SayWhatIsWrong_When_TheMeasureCannotBeUsed(
        UnitOfMeasure unit, string? minimum, string? step, string expected)
    {
        Dictionary<string, string[]> errors = [];
        Assert.Null(new ProductMeasureRequest(
            unit, minimum is null ? null : Parse(minimum), step is null ? null : Parse(step)).Read(errors));
        Assert.Equal(expected.Split(','), errors.Keys.Order());
    }

    [Theory]
    [InlineData("0.125", "4.80", "0.60")]
    [InlineData("0.333", "10", "3.33")]
    [InlineData("0.5", "0.01", "0.01")]
    [InlineData("3", "1.25", "3.75")]
    public void Should_RoundACostToWholeCents(string quantity, string price, string expected) =>
        Assert.Equal(Parse(expected), Quantities.Cost(Parse(quantity), Parse(price)));

    [Fact]
    public void Should_KeepTheUnitOfTheCount_When_ALaterCallSaysOnlyThatStockIsLow()
    {
        Guid product = Guid.NewGuid();
        StockEntry combined = StockReadings.Combine(
        [
            new StockEntry(product, 2.5m, false, UnitOfMeasure.Kilogram), new StockEntry(product, null, true)
        ])[product];
        Assert.Equal(new StockEntry(product, 2.5m, true, UnitOfMeasure.Kilogram), combined);
    }

    private static decimal Parse(string number) =>
        decimal.Parse(number, System.Globalization.CultureInfo.InvariantCulture);
}
