using Microsoft.Extensions.Options;

namespace Sales.Api.Features.Visits;

/// <summary>When the daily order cut-off is, from the <c>OrderCutOff</c> section of the configuration.</summary>
internal sealed class OrderCutOffOptions
{
    public const string SectionName = "OrderCutOff";

    /// <summary>The time on the clock in Ireland, in summer and in winter.</summary>
    public TimeOnly Time { get; set; } = new(17, 0);

    /// <summary>
    ///     Whether there is a cut-off on Saturdays and Sundays too. Without one, an order submitted after Friday's
    ///     cut-off waits for Monday's.
    /// </summary>
    public bool Weekends { get; set; } = true;
}

/// <summary>
///     Works out the moments at which pending orders are accepted. An order belongs to the first cut-off after it was
///     submitted, so one submitted at the exact moment of a cut-off waits for the next.
/// </summary>
internal sealed class OrderCutOff(IOptions<OrderCutOffOptions> options, TimeProvider timeProvider)
{
    /// <summary>The last cut-off that has passed. Orders submitted before it are due to be accepted.</summary>
    public DateTimeOffset LatestUtc
    {
        get
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            DateOnly day = DateOnly.FromDateTime(BusinessCalendar.ToLocal(now).DateTime);
            while (!HasCutOff(day) || On(day) > now)
                day = day.AddDays(-1);
            return On(day);
        }
    }

    /// <summary>The first cut-off after a moment.</summary>
    public DateTimeOffset NextAfter(DateTimeOffset moment)
    {
        DateOnly day = DateOnly.FromDateTime(BusinessCalendar.ToLocal(moment).DateTime);
        while (!HasCutOff(day) || On(day) <= moment)
            day = day.AddDays(1);
        return On(day);
    }

    /// <summary>Whether the cut-off has passed for an order, even if it is not marked as accepted yet.</summary>
    public bool HasPassedFor(LocationOrder order) =>
        order is { State: LocationOrderState.Pending, SubmittedAtUtc: { } submittedAt } && submittedAt < LatestUtc;

    private bool HasCutOff(DateOnly day) =>
        options.Value.Weekends || day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);

    private DateTimeOffset On(DateOnly day) => BusinessCalendar.At(day, options.Value.Time);
}
