namespace Sales;

/// <summary>The rules that Sales.Api and Sales.Web share for the day on which a rep can schedule a visit.</summary>
internal static class VisitDayRules
{
    /// <summary>
    ///     Says why a visit can't be scheduled on a day, or null when it can. A day after the deadline is allowed, but
    ///     the rep has to confirm it.
    /// </summary>
    /// <param name="startsOn">The day on which the visit is first due. One made before that doesn't count for it.</param>
    /// <param name="isOff">Whether the rep is off for the whole day.</param>
    /// <param name="closedFrom">The first day on which the location is temporarily closed, or null when it isn't.</param>
    /// <param name="closedUntil">The last day of that closure.</param>
    /// <param name="coverEndsOn">The last day on which the rep covers the visit, or null when it is their own.</param>
    public static string? FindProblem(
        DateOnly day,
        DateOnly today,
        DateOnly startsOn,
        bool isOff,
        DateOnly? closedFrom,
        DateOnly? closedUntil,
        DateOnly? coverEndsOn) =>
        day < today ? "This day has passed."
        : day > today.AddYears(1) ? "This day is more than a year away."
        : day < startsOn ? "The visit is not due yet on this day."
        : day > coverEndsOn ? "Your cover for this visit ends before this day."
        : isOff ? "You are off on this day."
        : day >= closedFrom && day <= closedUntil ? "The Location is temporarily closed on this day."
        : null;
}
