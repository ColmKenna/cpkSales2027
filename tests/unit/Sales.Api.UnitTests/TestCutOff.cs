using System.Globalization;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Features.Visits;

namespace Sales.Platform.IntegrationTests;

/// <summary>Order cut-offs for tests. Both projects compile this file.</summary>
internal static class TestCutOff
{
    /// <summary>A time twelve hours from now, so that the cut-off does not pass while a test runs.</summary>
    public static string FarAwayTime() =>
        BusinessCalendar.ToLocal(DateTimeOffset.UtcNow.AddHours(12)).ToString("HH:mm", CultureInfo.InvariantCulture);

    public static OrderCutOff FarAway() => new(
        Options.Create(new OrderCutOffOptions { Time = TimeOnly.Parse(FarAwayTime(), CultureInfo.InvariantCulture) }),
        TimeProvider.System);

    /// <summary>A daily cut-off on the hour, as it looks at a moment.</summary>
    public static OrderCutOff At(int hour, DateTimeOffset now, bool weekends = true) => At(hour, new FakeTimeProvider(now), weekends);

    public static OrderCutOff At(int hour, TimeProvider timeProvider, bool weekends = true) => new(
        Options.Create(new OrderCutOffOptions { Time = new TimeOnly(hour, 0), Weekends = weekends }), timeProvider);
}
