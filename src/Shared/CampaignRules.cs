namespace Sales;

/// <summary>The rules that Sales.Api and Sales.Web share for Visit Campaigns.</summary>
internal static class CampaignRules
{
    public const int MaxNameLength = 100;

    /// <summary>For the Due Reason.</summary>
    public const int MaxReasonLength = 200;

    /// <summary>For the name of a Due Reason Type.</summary>
    public const int MaxReasonTypeNameLength = 50;

    public const int MaxOutcomes = 6;
    public const int MaxOutcomeLength = 60;

    /// <summary>The most locations in one campaign. A manager reviews all of them on one page.</summary>
    public const int MaxLocations = 1000;

    /// <summary>
    ///     Says what is wrong with a Due Window, or null when it can be saved. Days more than a year away are most likely
    ///     mistyped.
    /// </summary>
    public static string? FindWindowProblem(DateOnly? startsOn, DateOnly? endsOn, DateOnly today) =>
        startsOn is not { } first ? "Enter the first day of the Due Window."
        : endsOn is not { } last ? "Enter the last day of the Due Window."
        : first < today ? "The first day can't be in the past."
        : last < first ? "The last day can't be before the first."
        : last > today.AddYears(1) ? "The last day must be within a year from today."
        : null;

    /// <summary>Says why a campaign can't get a later deadline, or null when it can.</summary>
    /// <param name="current">The deadline that it has now.</param>
    public static string? FindExtensionProblem(DateOnly endsOn, DateOnly current, DateOnly today) =>
        endsOn <= current ? "The new due date must be later than the one now."
        : endsOn < today ? "The new due date can't be in the past."
        : endsOn > today.AddYears(1) ? "The new due date must be within a year from today."
        : null;

    /// <summary>
    ///     Says what is wrong with an Outcome List, or null when it can be saved. Without an outcome that completes the
    ///     visit, no visit of the campaign could ever be done.
    /// </summary>
    /// <param name="outcomes">Each one's name and whether it completes the visit.</param>
    public static string? FindOutcomesProblem(IReadOnlyCollection<(string? Name, bool CompletesVisit)> outcomes) =>
        outcomes.Count > MaxOutcomes ? $"Enter at most {MaxOutcomes} outcomes."
        : outcomes.Any(outcome => string.IsNullOrWhiteSpace(outcome.Name)) ? "Enter a name for each outcome."
        : outcomes.Any(outcome => outcome.Name!.Trim().Length > MaxOutcomeLength)
            ? $"Use at most {MaxOutcomeLength} characters for an outcome."
        : outcomes.DistinctBy(outcome => outcome.Name!.Trim(), StringComparer.OrdinalIgnoreCase).Count() < outcomes.Count
            ? "Enter each outcome once."
        : !outcomes.Any(outcome => outcome.CompletesVisit) ? "Enter at least one outcome that completes the visit."
        : null;
}
