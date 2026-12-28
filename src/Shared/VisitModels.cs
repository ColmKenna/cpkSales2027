using System.Globalization;

namespace Sales;

/// <summary>A kind of reason for asking for a visit.</summary>
/// <param name="Icon">One of <see cref="Icons" />.</param>
/// <param name="Colour">One of <see cref="Colours" />.</param>
public sealed record DueReasonTypeDto(int Id, string Name, string Icon, string Colour)
{
    /// <summary>What a manager can choose from. <c>_ReasonIcon</c> draws each icon, and staff.css has the colours.</summary>
    internal static readonly string[] Icons = ["Clock", "Star", "Tag", "Warning", "Calendar", "Box", "Speech", "Flag"];

    internal static readonly string[] Colours = ["Red", "Amber", "Green", "Blue", "Purple", "Grey"];

    /// <summary>Puts a type and a reason together. Either can be null.</summary>
    internal static string? Describe(DueReasonTypeDto? type, string? reason) => type is null ? reason
        : reason is null ? type.Name
        : $"{type.Name}: {reason}";
}

/// <summary>What everybody who sees one of a Visit Campaign's visits reads about it.</summary>
/// <param name="Reason">Why the due date matters, or null.</param>
public sealed record CampaignDto(int Id, string Name, string? Reason, DueReasonTypeDto? ReasonType)
{
    /// <summary>Such as "Order deadline: Autumn range order deadline". Null when the manager gave no reason.</summary>
    public string? ReasonText => DueReasonTypeDto.Describe(ReasonType, Reason);
}

/// <summary>What everybody who sees a single one-off visit reads about it.</summary>
/// <param name="Id">The visit.</param>
/// <param name="Reason">Why the due date matters, or null.</param>
/// <param name="SuggestedOn">The day that the manager recommends, or null.</param>
/// <param name="Minutes">How long the manager expects it to take, or null for the location's Visit Duration.</param>
public sealed record OneOffDto(
    int Id, string? Reason, DueReasonTypeDto? ReasonType, DateOnly? SuggestedOn = null, int? Minutes = null)
{
    /// <summary>Such as "Order deadline: Autumn range order deadline". Null when the manager gave no reason.</summary>
    public string? ReasonText => DueReasonTypeDto.Describe(ReasonType, Reason);

    /// <summary>Such as "Suggested Day: Tue 13 Oct 2026". Null when the manager suggested none.</summary>
    public string? SuggestedText => SuggestedOn is { } day ? $"Suggested Day: {VisitDueDto.Format(day)}" : null;
}

/// <summary>A visit that a location should get in one Cycle Period, or in the Due Window that a manager gave it.</summary>
/// <param name="State">Open, Done, Missed or Cancelled.</param>
/// <param name="IsOverdue">Whether it is still open after its last day.</param>
/// <param name="FinishedBy">The rep that it was left with when the location changed hands. Null when that is the reader.</param>
/// <param name="InheritedFrom">Who had it before the location changed hands, while it is open. Otherwise null.</param>
/// <param name="RoutedTo">Who makes it instead of the location's rep. Null when that is the location's rep or the reader.</param>
/// <param name="Campaign">The campaign that it is for, or null.</param>
/// <param name="OneOff">What a manager asked for, when it is a single one-off. Otherwise null.</param>
public sealed record VisitDueDto(
    DateOnly StartsOn,
    DateOnly EndsOn,
    string State,
    bool IsOverdue,
    string? FinishedBy = null,
    string? InheritedFrom = null,
    string? RoutedTo = null,
    CampaignDto? Campaign = null,
    OneOffDto? OneOff = null)
{
    /// <summary>Such as "Colm finishes this visit" or "Inherited from Colm". Null when it is simply the location's rep's.</summary>
    public string? HandoverText => RoutedTo is not null ? $"{RoutedTo} makes this visit"
        : FinishedBy is not null ? $"{FinishedBy} finishes this visit"
        : InheritedFrom is not null ? DescribeInherited(InheritedFrom)
        : null;

    internal static string DescribeInherited(string fromRepName) => $"Inherited from {fromRepName}";

    public string PeriodText => $"{Format(StartsOn)} to {Format(EndsOn)}";

    public string StateText => IsOverdue ? "Overdue" : State;

    /// <summary>Such as "By Sun 1 Nov 2026" or "Overdue since Sun 1 Nov 2026".</summary>
    public string DeadlineText => $"{(IsOverdue ? "Overdue since" : "By")} {Format(EndsOn)}";

    internal static string Format(DateOnly day) => day.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>Such as "Tuesday 22 December".</summary>
    internal static string Name(DateOnly day) => day.ToString("dddd d MMMM", CultureInfo.InvariantCulture);
}
