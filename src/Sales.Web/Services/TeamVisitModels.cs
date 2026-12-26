namespace Sales.Web.Services;

/// <summary>One line of the overview: how much needs attention at a rep, in a region, or where there is no rep.</summary>
/// <param name="RepId">Null for a region, and for the visits that nobody has.</param>
/// <param name="RegionId">Null unless the line is for a region.</param>
/// <param name="ToDecide">How many wait for a manager's decision because the rep is off.</param>
/// <param name="DueSoon">How many are due soon and not overdue.</param>
/// <param name="OverDays">On how many days more is planned than fits.</param>
/// <param name="Handovers">How many a rep has still to finish at locations that are somebody else's now.</param>
public sealed record TeamVisitCountsDto(
    string? RepId,
    int? RegionId,
    string? Name,
    int Overdue,
    int Missed,
    int ToDecide,
    int DueSoon,
    int OverDays,
    int Handovers)
{
    public string Title => Name ?? TeamVisitDetailsDto.NoRep;
}

/// <param name="Area">What the manager looks after. Empty until they choose, and then everything counts.</param>
/// <param name="Unassigned">How many open locations nobody owns, in the same places as the counts.</param>
/// <param name="Rows">What needs the most attention first.</param>
public sealed record TeamVisitOverviewDto(ScopeAreaDto[] Area, int Unassigned, TeamVisitCountsDto[] Rows);

/// <summary>A visit that a manager may have to do something about.</summary>
/// <param name="RepName">Who makes it, or null when nobody does. For one that was missed, who said so.</param>
/// <param name="EndsOn">Its due date, or the first one when a Call would complete several visits due.</param>
/// <param name="ScheduledOn">The day that the rep plans to make it on, or null.</param>
/// <param name="Campaign">The campaign that it is for, or null.</param>
/// <param name="OneOff">What a manager asked for, when it is a single one-off. Otherwise null.</param>
public sealed record TeamVisitDto(
    int LocationId,
    string Location,
    string Town,
    string County,
    string? RepName,
    DateOnly EndsOn,
    DateOnly? ScheduledOn,
    CampaignDto? Campaign = null,
    OneOffDto? OneOff = null)
{
    public string DayText => ScheduledOn is { } day ? $"Scheduled for {VisitDueDto.Format(day)}" : "No day yet";
}

/// <param name="IsKept">Whether the rep said in the Cycle End Digest that they still mean to make it.</param>
public sealed record OverdueVisitDto(TeamVisitDto Visit, bool IsKept);

/// <param name="MarkedOn">The day on which the rep marked it as missed.</param>
public sealed record MissedVisitDto(TeamVisitDto Visit, DateOnly MarkedOn, string? Reason);

public sealed record VisitToDecideDto(TeamVisitDto Visit, int AbsenceId);

/// <param name="OwnerName">Who owns the location now, or null when nobody does.</param>
public sealed record PendingHandoverDto(TeamVisitDto Visit, string? OwnerName);

/// <summary>A day on which a rep has more planned than fits.</summary>
/// <param name="Minutes">What the visits take, with travel.</param>
/// <param name="WithoutDuration">How many of the visits count for their travel only.</param>
public sealed record OverDayDto(string RepName, DateOnly Day, int Minutes, int WorkingDayMinutes, int WithoutDuration)
{
    public DayLoad Load => new(Minutes, WorkingDayMinutes, WithoutDuration);
}

/// <summary>What is behind one line of the overview, first due date first.</summary>
/// <param name="Name">The rep or the region, or null for the visits that nobody has.</param>
public sealed record TeamVisitDetailsDto(
    string? Name,
    OverdueVisitDto[] Overdue,
    MissedVisitDto[] Missed,
    VisitToDecideDto[] ToDecide,
    TeamVisitDto[] DueSoon,
    OverDayDto[] OverDays,
    PendingHandoverDto[] Handovers)
{
    public const string NoRep = "No rep";

    /// <summary>For how long a visit that was marked as missed is shown.</summary>
    public const int MissedWeeks = VisitPlanRules.MissedDays / 7;

    public string Title => Name ?? NoRep;

    public bool IsEmpty => Overdue.Length + Missed.Length + ToDecide.Length + DueSoon.Length + OverDays.Length +
        Handovers.Length == 0;
}
