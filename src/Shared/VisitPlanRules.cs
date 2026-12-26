namespace Sales;

/// <summary>The rules that Sales.Api and Sales.Web share for when visits are due.</summary>
internal static class VisitPlanRules
{
    /// <summary>
    ///     The Cycle Start of every location that has none of its own. It is a Monday, so that Cycle Periods end on a
    ///     Sunday. Moving it moves the deadline of the visits at all of them.
    /// </summary>
    public static readonly DateOnly UsualCycleStart = new(2026, 1, 5);

    /// <summary>How many days before its deadline a visit is due soon.</summary>
    public const int DueSoonDays = 14;

    /// <summary>For how many days a manager sees a visit that a rep marked as missed.</summary>
    public const int MissedDays = 28;

    /// <summary>
    ///     Says what is wrong with a Cycle Start, or null when it can be saved. A day more than a year away is most
    ///     likely mistyped.
    /// </summary>
    /// <param name="everyWeeks">The Visit Frequency that the location gets of its own, or null for none.</param>
    /// <param name="saved">The Cycle Start that the location has, which can stay as it is.</param>
    public static string? FindCycleStartProblem(DateOnly? cycleStart, int? everyWeeks, DateOnly today, DateOnly? saved)
    {
        if (cycleStart is not { } day)
            return everyWeeks is null ? null : "Enter the day from which to count the weeks between visits.";
        return day != saved && (day < today.AddYears(-1) || day > today.AddYears(1))
            ? "The Cycle Start must be within a year from today."
            : null;
    }
}
