namespace Sales;

/// <summary>The rules that Sales.Api and Sales.Web share for a single one-off visit.</summary>
internal static class OneOffRules
{
    /// <summary>Says why a manager can't suggest a day, or null when they can.</summary>
    /// <param name="startsOn">The first day of the Due Window.</param>
    /// <param name="endsOn">Its last day.</param>
    public static string? FindSuggestedDayProblem(DateOnly suggestedOn, DateOnly startsOn, DateOnly endsOn) =>
        suggestedOn < startsOn || suggestedOn > endsOn ? "The Suggested Day must be in the Due Window." : null;
}
