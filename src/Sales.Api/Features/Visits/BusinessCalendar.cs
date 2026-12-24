namespace Sales.Api.Features.Visits;

/// <summary>Decides which day it is for the reps, who all work in Ireland. Times are stored in UTC.</summary>
internal sealed class BusinessCalendar(TimeProvider timeProvider)
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Dublin");

    public DateOnly Today => DateOnly.FromDateTime(ToLocal(timeProvider.GetUtcNow()).DateTime);

    /// <summary>The first moment of a day. A day lasts 23 or 25 hours when the clocks change.</summary>
    public static DateTimeOffset StartOf(DateOnly day)
    {
        DateTime midnight = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(midnight, Zone.GetUtcOffset(midnight)).ToUniversalTime();
    }

    /// <summary>The same moment with the offset that the reps' clocks have then.</summary>
    public static DateTimeOffset ToLocal(DateTimeOffset moment) => TimeZoneInfo.ConvertTime(moment, Zone);
}
