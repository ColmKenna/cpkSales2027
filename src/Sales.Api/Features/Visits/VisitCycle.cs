namespace Sales.Api.Features.Visits;

/// <summary>The first and the last day of a Cycle Period, both days in Ireland.</summary>
internal readonly record struct CyclePeriod(DateOnly StartsOn, DateOnly EndsOn);

/// <summary>
///     Divides the calendar into Cycle Periods. They follow from the Cycle Start and the Visit Frequency alone, so they
///     stay where they are however early or late a visit happens.
/// </summary>
internal static class VisitCycle
{
    /// <summary>How far ahead visits are generated: every period that begins within this many weeks.</summary>
    public const int HorizonWeeks = 12;

    /// <summary>Lists the period that a day is in, if the cycle has started by then, and those that begin after it.</summary>
    public static IEnumerable<CyclePeriod> PeriodsFrom(DateOnly today, DateOnly cycleStart, int everyWeeks)
    {
        int length = everyWeeks * 7;
        int passed = Math.Max(0, today.DayNumber - cycleStart.DayNumber) / length;
        DateOnly horizon = today.AddDays(HorizonWeeks * 7);
        for (DateOnly start = cycleStart.AddDays(passed * length); start <= horizon; start = start.AddDays(length))
            yield return new CyclePeriod(start, start.AddDays(length - 1));
    }
}
