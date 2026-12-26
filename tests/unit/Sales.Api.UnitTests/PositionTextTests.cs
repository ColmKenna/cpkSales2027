using System.Globalization;
using Sales.Web.Services;

namespace Sales.Api.UnitTests;

public sealed class PositionTextTests
{
    [Theory]
    [InlineData("52.9329, -6.2244", 52.9329, -6.2244)]
    [InlineData(" 52.9329,-6.2244 ", 52.9329, -6.2244)]
    [InlineData("-90,180", -90d, 180d)]
    public void Should_ReadThePosition_When_ItIsWrittenAsAMapShowsIt(string text, double latitude, double longitude) =>
        Assert.Equal(new PositionDto(latitude, longitude), PositionDto.Parse(text));

    [Theory]
    [InlineData("Rathdrum")]
    [InlineData("52.9329")]
    [InlineData("52.9329 -6.2244")]
    [InlineData("52,9329, -6,2244")]
    [InlineData("91, 0")]
    [InlineData("0, 181")]
    [InlineData("NaN, 0")]
    public void Should_ReadNothing_When_TheTextIsNotAPosition(string text) => Assert.Null(PositionDto.Parse(text));

    [Fact]
    public void Should_UseADecimalPoint_When_TheServerWritesNumbersAnotherWay()
    {
        CultureInfo before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            Assert.Equal("52.93290, -6.22440", new PositionDto(52.9329, -6.2244).ToString());
            Assert.Equal(new PositionDto(52.9329, -6.2244), PositionDto.Parse("52.9329, -6.2244"));
            Assert.Equal("about 3.4 km from Rathdrum", new FarReadingDto(3.35, "Rathdrum").DistanceText);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Theory]
    [InlineData(2.0001, "about 2.1 km")]
    [InlineData(9.95, "about 10 km")]
    [InlineData(6012.4, "about 6,012 km")]
    public void Should_NotReadAsTheLimit_When_TheDistanceIsJustOverIt(double distance, string expected) =>
        Assert.Equal(
            $"{expected} from the position saved for this Location", new FarReadingDto(distance, null).DistanceText);
}
