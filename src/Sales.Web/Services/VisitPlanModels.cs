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

/// <param name="Today">The day in Ireland that this was read on.</param>
public sealed record VisitPlanDetailsDto(
    CustomerDto Customer, LocationDto Location, DateOnly Today, LocationVisitsDto Visits);
