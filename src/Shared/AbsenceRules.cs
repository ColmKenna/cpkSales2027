namespace Sales;

/// <summary>The rules that Sales.Api and Sales.Web share for the days on which a rep is off.</summary>
internal static class AbsenceRules
{
    /// <summary>
    ///     Says what is wrong with an absence, or null when it can be saved. Days more than a year away are most likely
    ///     mistyped.
    /// </summary>
    /// <param name="minutesOff">How much of one day the rep is off, or null for whole days.</param>
    /// <param name="workingDayMinutes">How long the rep works on a day.</param>
    public static string? FindProblem(
        DateOnly startsOn, DateOnly endsOn, int? minutesOff, DateOnly today, int workingDayMinutes)
    {
        if (endsOn < startsOn)
            return "The last day off can't be before the first.";
        if (endsOn < today)
            return "The last day off must be today or later.";
        if (endsOn > today.AddYears(1))
            return "The last day off must be within a year from today. You can extend the absence later.";
        if (startsOn < today.AddYears(-1))
            return "The first day off can't be more than a year ago.";
        if (minutesOff is not { } minutes)
            return null;

        return startsOn != endsOn ? "Hours off are for part of one day. Leave them empty for several whole days."
            : minutes <= 0 || minutes % 15 != 0 ? "Enter the hours off in quarters of an hour, such as 3.75 or 4."
            : minutes >= workingDayMinutes ? "That is the rep's whole Working Day. Leave the hours empty for a day off."
            : null;
    }
}
