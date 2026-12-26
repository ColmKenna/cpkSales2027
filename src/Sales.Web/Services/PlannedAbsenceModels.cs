namespace Sales.Web.Services;

/// <summary>The first and the last day on which a rep is off.</summary>
/// <param name="MinutesOff">How much of that one day the rep is off, or null for whole days.</param>
public sealed record AbsentDaysDto(DateOnly StartsOn, DateOnly EndsOn, int? MinutesOff)
{
    /// <summary>Such as "Mon 12 Oct 2026 to Wed 14 Oct 2026", "Mon 12 Oct 2026" or "4h on Mon 12 Oct 2026".</summary>
    public string Text =>
        MinutesOff is { } minutes ? $"{DayLoad.Format(minutes)} on {VisitDueDto.Format(StartsOn)}"
        : StartsOn == EndsOn ? VisitDueDto.Format(StartsOn)
        : $"{VisitDueDto.Format(StartsOn)} to {VisitDueDto.Format(EndsOn)}";
}

/// <param name="WorkingDayMinutes">How long the rep works on a day.</param>
public sealed record AbsenceRepDto(string Id, string Name, string? Email, int WorkingDayMinutes);

/// <param name="AffectedVisits">How many visits the rep can't make as planned, decided ones included.</param>
/// <param name="UndecidedVisits">How many of them need a manager's decision.</param>
/// <param name="CoveredVisits">How many of them another rep still covers.</param>
public sealed record RepAbsenceDto(
    int Id, string RepName, AbsentDaysDto Days, int AffectedVisits, int UndecidedVisits, int CoveredVisits)
{
    /// <summary>Whether the rep was off before today, so that ending it keeps those days.</summary>
    public bool HasBegun(DateOnly today) => Days.StartsOn < today;

    /// <summary>Whether it is only listed because a visit still needs a decision or is still covered.</summary>
    public bool HasEnded(DateOnly today) => Days.EndsOn < today;
}

/// <param name="Today">The day in Ireland that this was read on.</param>
/// <param name="Absences">
///     Those that have not ended, first day first, and those that ended and still need a decision or have a cover.
/// </param>
public sealed record AbsencePageDto(DateOnly Today, AbsenceRepDto[] Reps, RepAbsenceDto[] Absences);

/// <summary>What became of an absence that a manager recorded.</summary>
/// <param name="Days">What is recorded now, or null when nothing was saved because an absence overlaps.</param>
/// <param name="VisitsOffTheirDay">How many visits lost their day and need another.</param>
/// <param name="Existing">The absences that overlap.</param>
/// <param name="Extended">What they would become together, or null when they have all of the days already.</param>
public sealed record RecordedAbsenceDto(
    string RepName,
    AbsentDaysDto? Days,
    int VisitsOffTheirDay,
    AbsentDaysDto[] Existing,
    AbsentDaysDto? Extended);

/// <param name="IsRemoved">Whether nothing is left of it, because it had not begun before today.</param>
public sealed record EndedAbsenceDto(int Id, bool IsRemoved);

/// <summary>A visit due that a rep's absence affects.</summary>
/// <param name="EndsOn">Its due date without the extension that was decided for this absence.</param>
/// <param name="WasScheduledOn">The day off that it was scheduled on, or null.</param>
/// <param name="ScheduledOn">The day that the rep has chosen since, or null while it needs one.</param>
/// <param name="Decision">Extend, Keep, Cover, or null while nobody has decided.</param>
/// <param name="CoverEndsOn">The last day on which the covering rep can make it, or null when nobody covers.</param>
/// <param name="SuggestedExtension">The due date that it gets when the manager chooses no other.</param>
/// <param name="NeedsDecision">
///     Whether nobody has decided, the absence has grown past the new due date, or the covering rep is off themselves.
/// </param>
/// <param name="Campaign">The campaign that it is for, or null.</param>
/// <param name="OneOff">What a manager asked for, when it is a single one-off. Otherwise null.</param>
public sealed record AffectedVisitDto(
    int Id,
    LocationDto Location,
    DateOnly StartsOn,
    DateOnly EndsOn,
    DateOnly? WasScheduledOn,
    DateOnly? ScheduledOn,
    string? Decision,
    DateOnly? ExtendedTo,
    string? CoveringRepId,
    string? CoveringRepName,
    DateOnly? CoverEndsOn,
    DateOnly SuggestedExtension,
    bool NeedsDecision,
    CampaignDto? Campaign = null,
    OneOffDto? OneOff = null)
{
    /// <summary>Such as "Due by Wed 14 Oct 2026 · Was scheduled for Mon 12 Oct 2026".</summary>
    public string PlanText => $"Due by {VisitDueDto.Format(EndsOn)}" +
        (WasScheduledOn is { } lost ? $" · Was scheduled for {VisitDueDto.Format(lost)}" : "") +
        (ScheduledOn is { } day ? $" · Now scheduled for {VisitDueDto.Format(day)}" : "");

    /// <summary>What was decided, or that nobody has.</summary>
    public string DecisionText => Decision switch
    {
        null => "Needs a decision",
        "Extend" when NeedsDecision =>
            $"Needs a decision: it was extended to {VisitDueDto.Format(ExtendedTo!.Value)}, but the absence is longer now",
        "Extend" => $"Extended to {VisitDueDto.Format(ExtendedTo!.Value)}",
        "Cover" when NeedsDecision =>
            $"Needs a decision: {CoveringRepName} was to cover, but is off until {VisitDueDto.Format(CoverEndsOn!.Value)} themselves",
        "Cover" => $"{CoveringRepName} covers, until {VisitDueDto.Format(CoverEndsOn!.Value)}",
        _ => "The due date stays"
    };
}

/// <summary>An absence with the visits that it affects, first due date first.</summary>
/// <param name="Today">The day in Ireland that this was read on.</param>
public sealed record AbsenceDecisionsDto(
    DateOnly Today, int Id, string RepId, string RepName, AbsentDaysDto Days, AffectedVisitDto[] Visits)
{
    public int UndecidedCount => Visits.Count(visit => visit.NeedsDecision);
}

/// <param name="DaysOff">When they are off for whole days themselves, now or later, first day first.</param>
public sealed record CoveringRepDto(string Id, string Name, string? Email, AbsentDaysDto[] DaysOff)
{
    /// <summary>Such as "Aoife (aoife@example.com) · off Mon 12 Oct 2026 to Wed 14 Oct 2026".</summary>
    public string Label => new RepDto(Id, Name, Email).Label +
        (DaysOff.Length == 0 ? "" : $" · off {string.Join("; ", DaysOff.Select(days => days.Text))}");
}

/// <param name="Reps">Who can cover: every current rep but the one who is off.</param>
public sealed record AbsenceVisitPageDto(AbsenceDecisionsDto Absence, CoveringRepDto[] Reps);

/// <param name="Count">How many visits have the decision now.</param>
/// <param name="Skipped">How many of the chosen visits were left as they are.</param>
public sealed record DecidedVisitsDto(int Count, int Skipped);
