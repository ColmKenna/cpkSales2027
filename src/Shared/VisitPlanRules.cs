namespace Sales;

/// <summary>The rules that Sales.Api and Sales.Web share for the day on which a location's visit cycle starts.</summary>
internal static class VisitPlanRules
{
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
