namespace Sales.Web.Services;

/// <summary>A tip about a business that nobody has visited yet.</summary>
/// <param name="Description">What it is and where.</param>
/// <param name="Source">Who or what the tip came from.</param>
/// <param name="ActionableFrom">The first day on which the rep can follow it up, or null when that was at once.</param>
/// <param name="State">"Active", or "Scheduled" until <paramref name="ActionableFrom" />.</param>
public sealed record LeadDto(
    int Id, string Description, string Source, DateOnly? ActionableFrom, string State, DateOnly CapturedOn)
{
    public bool IsScheduled => State == "Scheduled";

    /// <summary>Such as "Actionable from Mon 1 Feb 2027". Null when there is no such day.</summary>
    public string? ActionableText =>
        ActionableFrom is { } day ? $"Actionable from {VisitDueDto.Format(day)}" : null;
}

/// <param name="Today">The day in Ireland that this was read on.</param>
/// <param name="Leads">Newest first.</param>
public sealed record RepLeadsDto(DateOnly Today, LeadDto[] Leads);

/// <param name="SubmissionId">New for each lead, so that sending it twice saves it once.</param>
public sealed record CaptureLeadDto(Guid SubmissionId, string Description, string Source, DateOnly? ActionableFrom);
