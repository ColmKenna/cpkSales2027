namespace Sales;

/// <summary>The rules that Sales.Api and Sales.Web share for the days on which a location is temporarily closed.</summary>
internal static class ClosureRules
{
    /// <summary>
    ///     Says what is wrong with the first and last day of a closure, or null when they can be saved. Days more than
    ///     a year away are most likely mistyped.
    /// </summary>
    /// <param name="savedStart">The first day of the closure that this one changes, which can stay as it is.</param>
    public static string? FindProblem(DateOnly startsOn, DateOnly endsOn, DateOnly today, DateOnly? savedStart)
    {
        if (endsOn < startsOn)
            return "The last day closed can't be before the first.";
        if (endsOn < today)
            return "The last day closed must be today or later.";
        if (endsOn > today.AddYears(1))
            return "The last day closed must be within a year from today. You can extend the closure later.";
        return startsOn < today.AddYears(-1) && startsOn != savedStart
            ? "The first day closed can't be more than a year ago."
            : null;
    }
}
