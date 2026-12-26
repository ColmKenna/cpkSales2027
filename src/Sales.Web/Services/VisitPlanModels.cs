using System.Globalization;

namespace Sales.Web.Services;

/// <summary>What a Sales Manager set for one location itself. Null leaves that part to its Location Profiles.</summary>
/// <param name="CycleStart">The day on which the first Cycle Period begins.</param>
public sealed record VisitPlanDto(int? EveryWeeks, int? Minutes, DateOnly? CycleStart)
{
    public bool IsEmpty => EveryWeeks is null && Minutes is null && CycleStart is null;
}

/// <summary>The visits that a location should get.</summary>
/// <param name="ProfileEveryWeeks">The Visit Frequency that its Location Profiles settle on, or null.</param>
/// <param name="ProfileMinutes">The Visit Duration that its Location Profiles settle on, or null.</param>
/// <param name="Own">What is set for the location itself, which beats both.</param>
public sealed record LocationVisitsDto(
    ResolvedDefaultDto<int>? ProfileEveryWeeks, ResolvedDefaultDto<int>? ProfileMinutes, VisitPlanDto Own)
{
    /// <summary>Such as "Every 2 weeks (set for this Location)" or "Every 4 weeks (from Large pharmacy)".</summary>
    public string FrequencyText =>
        Describe(Own.EveryWeeks, ProfileEveryWeeks, LocationProfileDto.DescribeFrequency);

    public string DurationText => Describe(Own.Minutes, ProfileMinutes, LocationProfileDto.DescribeDuration);

    /// <summary>What the Location Profiles ask for, whether or not something else is set for the location.</summary>
    public string ProfileFrequencyText =>
        Describe(null, ProfileEveryWeeks, LocationProfileDto.DescribeFrequency);

    public string ProfileDurationText => Describe(null, ProfileMinutes, LocationProfileDto.DescribeDuration);

    /// <summary>Such as "Mon 5 Oct 2026". A location without its own shares one, which matters once it has a frequency.</summary>
    public string CycleStartText =>
        Own.CycleStart is { } own ? VisitDueDto.Format(own)
        : Own.EveryWeeks is null && ProfileEveryWeeks is null ? "Not set"
        : $"{UsualCycleStartText} (the usual one)";

    public static string UsualCycleStartText => VisitDueDto.Format(VisitPlanRules.UsualCycleStart);

    private static string Describe(int? own, ResolvedDefaultDto<int>? fromProfiles, Func<int?, string> describe) =>
        own is not null ? $"{describe(own)} (set for this Location)"
        : fromProfiles is null ? describe(null)
        : $"{describe(fromProfiles.Value)} ({fromProfiles.FromText})";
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
}

/// <param name="Today">The day in Ireland that this was read on.</param>
public sealed record VisitPlanDetailsDto(
    CustomerDto Customer, LocationDto Location, DateOnly Today, LocationVisitsDto Visits);
