namespace Sales.Api.Features.Visits;

/// <summary>Decides which day it is for the reps, who all work in Ireland. Times are stored in UTC.</summary>
internal sealed class BusinessCalendar(TimeProvider timeProvider)
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Dublin");

    public DateTimeOffset Now => timeProvider.GetUtcNow();

    public DateOnly Today => DayOf(Now);

    /// <summary>The day that it was for the reps at a moment.</summary>
    public static DateOnly DayOf(DateTimeOffset moment) => DateOnly.FromDateTime(ToLocal(moment).DateTime);

    /// <summary>The first moment of a day. A day lasts 23 or 25 hours when the clocks change.</summary>
    public static DateTimeOffset StartOf(DateOnly day) => At(day, TimeOnly.MinValue);

    /// <summary>The moment when the reps' clocks show a time on a day.</summary>
    public static DateTimeOffset At(DateOnly day, TimeOnly time)
    {
        DateTime local = day.ToDateTime(time);
        return new DateTimeOffset(local, Zone.GetUtcOffset(local)).ToUniversalTime();
    }

    /// <summary>The same moment with the offset that the reps' clocks have then.</summary>
    public static DateTimeOffset ToLocal(DateTimeOffset moment) => TimeZoneInfo.ConvertTime(moment, Zone);
}
