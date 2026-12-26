namespace Sales.Web.Services;

/// <summary>A tip about a business that nobody has visited yet.</summary>
/// <param name="Description">What it is and where.</param>
/// <param name="Source">Who or what the tip came from.</param>
/// <param name="ActionableFrom">The first day on which the rep can follow it up, or null when that was at once.</param>
/// <param name="State">
///     "Active", "Scheduled" until <paramref name="ActionableFrom" />, "Stale" after a time without activity, "Dead"
///     once the rep closed it, or "Converted" once they visited it.
/// </param>
/// <param name="FollowedUpOn">The day on which the rep last followed it up, or null when they never did.</param>
/// <param name="WeeksQuiet">How many weeks nothing has happened for. Null unless it is stale.</param>
/// <param name="ClosedOn">Null unless it is dead.</param>
/// <param name="ClosedReason">Null unless it is dead.</param>
/// <param name="ConvertedOn">Null unless it is converted.</param>
/// <param name="Prospect">What it became. Null unless it is converted.</param>
public sealed record LeadDto(
    int Id,
    string Description,
    string Source,
    DateOnly? ActionableFrom,
    string State,
    DateOnly CapturedOn,
    DateOnly? FollowedUpOn,
    int? WeeksQuiet,
    DateOnly? ClosedOn,
    string? ClosedReason,
    DateOnly? ConvertedOn,
    ProspectDto? Prospect)
{
    public bool IsScheduled => State == "Scheduled";
    public bool IsStale => State == "Stale";
    public bool IsDead => State == "Dead";
    public bool IsConverted => State == "Converted";

    /// <summary>Whether the rep can visit it or follow it up now.</summary>
    public bool IsActionable => State is "Active" or "Stale";

    /// <summary>Such as "No activity for 9 weeks — follow up or archive". Null unless it is stale.</summary>
    public string? StaleText =>
        WeeksQuiet is { } weeks ? $"No activity for {weeks} {(weeks == 1 ? "week" : "weeks")} — follow up or archive" : null;

    /// <summary>Such as "Actionable from Mon 1 Feb 2027 · Added Sat 26 Dec 2026".</summary>
    public string DatesText => string.Join(" · ", new[]
    {
        ActionableText,
        $"Added {VisitDueDto.Format(CapturedOn)}",
        FollowedUpOn is { } day ? $"Followed up {VisitDueDto.Format(day)}" : null
    }.OfType<string>());

    /// <summary>Such as "Actionable from Mon 1 Feb 2027". Null when there is no such day.</summary>
    public string? ActionableText =>
        ActionableFrom is { } day ? $"Actionable from {VisitDueDto.Format(day)}" : null;
}

/// <param name="Today">The day in Ireland that this was read on.</param>
/// <param name="Leads">Newest first.</param>
public sealed record RepLeadsDto(DateOnly Today, LeadDto[] Leads);

/// <param name="SubmissionId">New for each lead, so that sending it twice saves it once.</param>
public sealed record CaptureLeadDto(Guid SubmissionId, string Description, string Source, DateOnly? ActionableFrom);
