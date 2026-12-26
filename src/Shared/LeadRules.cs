namespace Sales;

/// <summary>The rules that Sales.Api and Sales.Web share for Leads.</summary>
internal static class LeadRules
{
    /// <summary>For what the Lead is about, for where it came from and for why it was closed.</summary>
    public const int MaxTextLength = 200;

    /// <summary>
    ///     Says what is wrong with the day from which a rep can follow up a new Lead, or null when it can be saved. Days
    ///     more than two years away are most likely mistyped.
    /// </summary>
    public static string? FindActionableFromProblem(DateOnly actionableFrom, DateOnly today) =>
        actionableFrom < today ? "The day can't be in the past. Leave it empty for a Lead that you can follow up now."
        : actionableFrom > today.AddYears(2) ? "The day must be within two years from today."
        : null;
}
