using System.Globalization;
using Sales.Api.Features.Visits;
using Sales.Platform.IntegrationTests;

namespace Sales.Api.UnitTests;

public sealed class OrderCutOffTests
{
    [Theory]
    // In winter Ireland is on UTC, and in summer an hour ahead of it.
    [InlineData("2026-12-23T16:59:59Z", "2026-12-22T17:00Z", "2026-12-23T17:00Z")]
    [InlineData("2026-12-23T17:00:00Z", "2026-12-23T17:00Z", "2026-12-24T17:00Z")]
    [InlineData("2026-07-01T15:59:59Z", "2026-06-30T16:00Z", "2026-07-01T16:00Z")]
    [InlineData("2026-07-01T16:00:00Z", "2026-07-01T16:00Z", "2026-07-02T16:00Z")]
    // Just after midnight in Ireland it is still the day before in UTC.
    [InlineData("2026-07-01T23:30:00Z", "2026-07-01T16:00Z", "2026-07-02T16:00Z")]
    // The clocks go forward on 29 March 2026.
    [InlineData("2026-03-28T18:00:00Z", "2026-03-28T17:00Z", "2026-03-29T16:00Z")]
    // Saturday counts like any other day.
    [InlineData("2026-12-19T12:00:00Z", "2026-12-18T17:00Z", "2026-12-19T17:00Z")]
    public void Should_FollowTheClockInIreland_When_ThereIsACutOffEveryDay(string now, string latest, string next)
    {
        OrderCutOff cutOff = TestCutOff.At(17, Parse(now));

        Assert.Equal(Parse(latest), cutOff.LatestUtc);
        Assert.Equal(Parse(next), cutOff.NextAfter(Parse(now)));
    }

    [Theory]
    [InlineData("2026-12-18T16:00:00Z", "2026-12-17T17:00Z", "2026-12-18T17:00Z")]
    [InlineData("2026-12-18T18:00:00Z", "2026-12-18T17:00Z", "2026-12-21T17:00Z")]
    [InlineData("2026-12-20T18:00:00Z", "2026-12-18T17:00Z", "2026-12-21T17:00Z")]
    public void Should_WaitForMonday_When_WeekendsHaveNoCutOff(string now, string latest, string next)
    {
        OrderCutOff cutOff = TestCutOff.At(17, Parse(now), weekends: false);

        Assert.Equal(Parse(latest), cutOff.LatestUtc);
        Assert.Equal(Parse(next), cutOff.NextAfter(Parse(now)));
    }

    private static DateTimeOffset Parse(string moment) => DateTimeOffset.Parse(moment, CultureInfo.InvariantCulture);
}
