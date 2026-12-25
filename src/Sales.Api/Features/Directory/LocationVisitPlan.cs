namespace Sales.Api.Features.Directory;

/// <summary>
///     What a Sales Manager set about the visits to one location. A frequency or duration here beats whatever the
///     location's profiles ask for. A location for which nothing is set has none of these.
/// </summary>
internal sealed class LocationVisitPlan
{
    public required int LocationId { get; init; }

    /// <summary>The Visit Frequency in weeks, or null to follow the profiles.</summary>
    public int? EveryWeeks { get; set; }

    /// <summary>The Visit Duration, or null to follow the profiles.</summary>
    public int? Minutes { get; set; }

    /// <summary>
    ///     The day in Ireland on which the first Cycle Period begins. It counts for a frequency from the profiles too,
    ///     and is always there with a frequency of the location's own. Without one, the cycle starts on
    ///     <see cref="VisitPlanRules.UsualCycleStart" />.
    /// </summary>
    public DateOnly? CycleStart { get; set; }

    /// <summary>The Sales Manager who last changed it.</summary>
    public required string ChangedById { get; set; }

    public required DateTimeOffset ChangedAtUtc { get; set; }
}

/// <summary>What is set for one location itself. All of it is null when nothing is.</summary>
internal sealed record VisitPlan(int? EveryWeeks, int? Minutes, DateOnly? CycleStart)
{
    public static VisitPlan None { get; } = new(null, null, null);
}

/// <summary>The visits that a location should get.</summary>
/// <param name="ProfileEveryWeeks">The Visit Frequency that its profiles settle on, or null when none sets it.</param>
/// <param name="ProfileMinutes">The Visit Duration that its profiles settle on, or null when none sets it.</param>
/// <param name="Own">What is set for the location itself.</param>
internal sealed record LocationVisits(
    ResolvedDefault<int>? ProfileEveryWeeks, ResolvedDefault<int>? ProfileMinutes, VisitPlan Own)
{
    /// <summary>The Visit Frequency that applies, or null when the location is not visited regularly.</summary>
    public int? EveryWeeks => Own.EveryWeeks ?? ProfileEveryWeeks?.Value;

    /// <summary>The Visit Duration that applies, or null when nobody has said.</summary>
    public int? Minutes => Own.Minutes ?? ProfileMinutes?.Value;
}
