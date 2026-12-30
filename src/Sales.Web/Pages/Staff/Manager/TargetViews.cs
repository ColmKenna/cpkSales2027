using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>The period of a page about targets, with links to the same page for another period or area.</summary>
/// <param name="Page">The page that the links go to.</param>
public sealed record TargetPeriodView(string Page, TargetPeriodInfoDto Period, bool Everywhere)
{
    /// <summary>What every link keeps besides the period and the area, such as the Range. A null value is left out.</summary>
    public Dictionary<string, string?> Keeps { get; init; } = [];

    /// <summary>The manager's area, which is empty when they have not chosen one. Null on a page that has no areas.</summary>
    public ScopeAreaDto[]? Area { get; init; }

    /// <summary>What a manager without an area sees all of.</summary>
    public string Subject { get; init; } = "reps";

    public Dictionary<string, string> At(string period, bool everywhere)
    {
        Dictionary<string, string> values = [];
        foreach ((string key, string? value) in Keeps)
            if (!string.IsNullOrEmpty(value))
                values[key] = value;
        values["period"] = period;
        if (everywhere)
            values["everywhere"] = "true";
        return values;
    }
}

/// <summary>The boxes for the value and units targets of each rep.</summary>
/// <param name="Posted">What the manager typed, or what is stored.</param>
/// <param name="NoTarget">What to say for a rep who has no target.</param>
public sealed record RepTargetFields(
    RepTargetRowDto[] Reps, List<TargetFormRows.TargetInputRow> Posted, string? PreviousTitle, string NoTarget);
