namespace Sales;

/// <summary>A visit that nobody made by its last day.</summary>
/// <param name="ScheduledOn">The day that the rep plans to make it on, or null when they have none.</param>
/// <param name="CoveringFor">The location's owner, when the rep covers the visit for them.</param>
/// <param name="IsLeft">Whether the location is somebody else's now, and the visit was left with the rep to finish.</param>
/// <param name="Decision">KeepOverdue, Missed, or null while the rep has not decided.</param>
/// <param name="Reason">Why it was missed, when the rep said so.</param>
/// <param name="Campaign">The campaign that it is for, or null.</param>
/// <param name="OneOff">What a manager asked for, when it is a single one-off. Otherwise null.</param>
public sealed record EndedVisitDto(
    int Id,
    LocationDto Location,
    string Customer,
    DateOnly EndsOn,
    DateOnly? ScheduledOn,
    string? CoveringFor,
    bool IsLeft,
    string? Decision,
    string? Reason,
    CampaignDto? Campaign = null,
    OneOffDto? OneOff = null)
{
    public bool IsMissed => Decision == "Missed";

    /// <summary>Such as "Due by Sun 20 Dec 2026 · Scheduled for Tuesday 29 December", or "Due today".</summary>
    public string Describe(DateOnly today) =>
        (EndsOn == today ? "Due today" : $"Due by {VisitDueDto.Format(EndsOn)}") +
        (ScheduledOn is { } day ? $" · Scheduled for {VisitDueDto.Name(day)}" : "");
}

/// <param name="Today">The day in Ireland that this was read on.</param>
/// <param name="Day">The Sunday that the digest is for.</param>
/// <param name="Waiting">The visits that the rep has not decided about, first due date first.</param>
/// <param name="Decided">Those that they decided about and can still decide otherwise about.</param>
public sealed record CycleEndDigestDto(
    DateOnly Today, DateOnly Day, EndedVisitDto[] Waiting, EndedVisitDto[] Decided)
{
    /// <summary>Such as "1 visit was not made in time."</summary>
    public static string DescribeWaiting(int count) =>
        $"{(count == 1 ? "1 visit was" : $"{count} visits were")} not made in time.";

    /// <summary>Such as "1 visit" or "6 visits".</summary>
    public static string CountVisits(int count) => count == 1 ? "1 visit" : $"{count} visits";

    /// <summary>The visits that ended since the last digest.</summary>
    public IEnumerable<EndedVisitDto> New => Waiting.Where(visit => visit.EndsOn > Day.AddDays(-7));

    /// <summary>Finds a visit of either kind, or null.</summary>
    internal EndedVisitDto? Find(int visitId) => Waiting.Concat(Decided).FirstOrDefault(visit => visit.Id == visitId);

    /// <summary>The visits that an earlier digest had too.</summary>
    public IEnumerable<EndedVisitDto> StillOpen => Waiting.Where(visit => visit.EndsOn <= Day.AddDays(-7));
}
