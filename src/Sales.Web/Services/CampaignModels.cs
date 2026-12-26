using System.Globalization;

namespace Sales.Web.Services;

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

/// <summary>A Due Reason Type in the list that managers maintain.</summary>
/// <param name="Campaigns">How many campaigns have it, whatever became of their visits.</param>
/// <param name="OneOffs">How many single one-off visits have it, whatever became of them.</param>
public sealed record MaintainedReasonTypeDto(DueReasonTypeDto Type, bool IsArchived, int Campaigns, int OneOffs)
{
    /// <summary>Such as "Used by 2 campaigns and 1 one-off visit".</summary>
    public string UseText
    {
        get
        {
            string[] uses =
            [
                .. new[] { (Count: Campaigns, One: "campaign"), (Count: OneOffs, One: "one-off visit") }
                    .Where(use => use.Count > 0)
                    .Select(use => $"{use.Count} {use.One}{(use.Count == 1 ? null : "s")}")
            ];
            return uses.Length == 0 ? "Not used" : $"Used by {string.Join(" and ", uses)}";
        }
    }
}

/// <summary>What everybody who sees one of a Visit Campaign's visits reads about it.</summary>
/// <param name="Reason">Why the due date matters, or null.</param>
public sealed record CampaignDto(int Id, string Name, string? Reason, DueReasonTypeDto? ReasonType)
{
    /// <summary>Such as "Order deadline: Autumn range order deadline". Null when the manager gave no reason.</summary>
    public string? ReasonText => DueReasonTypeDto.Describe(ReasonType, Reason);
}

/// <summary>Somebody who can make a campaign's visit at a location.</summary>
/// <param name="IsRep">Whether they are a rep still.</param>
public sealed record CampaignRepDto(string Id, string Name, bool IsRep)
{
    public string Label => IsRep ? Name : $"{Name} (no longer a rep)";
}

/// <summary>A location that a campaign can be for.</summary>
/// <param name="Owner">The Primary Rep, or null while it is unassigned.</param>
/// <param name="Specialists">Those who fit the campaign here. The owner can be one of them.</param>
/// <param name="Closure">When it is closed for a while, now or later, or null.</param>
public sealed record CampaignLocationDto(
    CustomerDto Customer,
    LocationDto Location,
    CampaignRepDto? Owner,
    CampaignRepDto[] Specialists,
    ClosedDaysDto? Closure)
{
    /// <summary>Whether somebody has to become its Primary Rep before it can have a visit.</summary>
    public bool NeedsOwner => Owner is null && Specialists.Length == 0;

    /// <summary>Whether the manager has to choose between several specialists.</summary>
    public bool NeedsChoice => Specialists.Length > 1;

    /// <summary>Who makes the visit unless the manager says otherwise. Null when they have to choose.</summary>
    public CampaignRepDto? UsualRep => Specialists.Length == 0 ? Owner : Specialists.Length == 1 ? Specialists[0] : null;

    /// <summary>The specialists, and the owner when that is somebody else.</summary>
    public IEnumerable<CampaignRepDto> Choices =>
        Owner is null || Specialists.Any(rep => rep.Id == Owner.Id) ? Specialists : [.. Specialists, Owner];
}

/// <param name="HasArea">Whether the manager has chosen what they look after.</param>
/// <param name="Matching">How many open locations the filter lets through.</param>
/// <param name="Locations">Those locations. Empty when there are too many for one campaign.</param>
public sealed record CampaignChoicesDto(
    DateOnly Today,
    bool HasArea,
    int Matching,
    CampaignLocationDto[] Locations,
    FilterChoiceDto[] Types,
    DueReasonTypeDto[] ReasonTypes);

public sealed record CampaignFormDto(RepDto[] Reps, ScopeChoicesDto Scope, CampaignChoicesDto Choices);

public sealed record CampaignFilterDto(
    string? Search, bool MyArea, int? RegionId, int? CountyId, int? ProfileId, int? TypeId, int? BrandId);

/// <param name="Id">Null for one that is not saved yet.</param>
public sealed record CampaignOutcomeDto(string Name, bool CompletesVisit, int? Id = null)
{
    public string EffectText => CompletesVisit ? "Completes the visit" : "The visit stays due";
}

/// <summary>A campaign that a call to a location can have an outcome for.</summary>
/// <param name="EndsOn">When its visit there is due.</param>
/// <param name="RoutedTo">Who makes the visit instead of the location's rep. Null when that is the location's rep or the reader.</param>
/// <param name="IsWaiting">Whether the visit is still to be made. Otherwise a call can't have an outcome for it any more.</param>
public sealed record CallCampaignDto(
    CampaignDto Campaign,
    DateOnly EndsOn,
    bool IsOverdue,
    string? RoutedTo,
    bool IsWaiting,
    CampaignOutcomeDto[] Outcomes)
{
    /// <summary>Such as "Due by Fri 16 Oct 2026. Aoife makes this visit."</summary>
    public string DueText => DescribeDue(EndsOn, IsOverdue, RoutedTo);

    internal static string DescribeDue(DateOnly endsOn, bool isOverdue, string? routedTo) =>
        $"{(isOverdue ? "Overdue since" : "Due by")} {VisitDueDto.Format(endsOn)}." +
        (routedTo is null ? null : $" {routedTo} makes this visit.");
}

/// <summary>The outcomes of one campaign to choose from on a call.</summary>
/// <param name="Note">What to know about the campaign's visit.</param>
/// <param name="ChosenId">Null for no outcome.</param>
public sealed record OutcomeChoice(CampaignDto Campaign, string Note, CampaignOutcomeDto[] Outcomes, int? ChosenId)
{
    /// <summary>The name of the form field that has the choice.</summary>
    public string Field => FieldFor(Campaign.Id);

    public static string FieldFor(int campaignId) =>
        string.Create(CultureInfo.InvariantCulture, $"Outcomes[{campaignId}]");
}

/// <param name="AssignsLocation">Whether the rep becomes the location's Primary Rep, because it has none.</param>
public sealed record NewCampaignVisitDto(int LocationId, string RepId, bool AssignsLocation);

/// <param name="Key">New for each campaign, so that sending it twice creates it once.</param>
public sealed record NewCampaignDto(
    Guid Key,
    string Name,
    DateOnly StartsOn,
    DateOnly EndsOn,
    string? Reason,
    int? ReasonTypeId,
    IReadOnlyList<CampaignOutcomeDto> Outcomes,
    int? BrandId,
    IReadOnlyList<NewCampaignVisitDto> Visits);

public sealed record SavedCampaignDto(int Id);

/// <summary>How far a campaign is.</summary>
/// <param name="Visits">How many visits it asks for, without those that were cancelled.</param>
/// <param name="Overdue">How many are still open after their due date.</param>
public sealed record CampaignProgressDto(int Visits, int Done, int Overdue, int Missed, int Cancelled)
{
    /// <summary>Such as "22 of 38 done".</summary>
    public string DoneText => $"{Done} of {Visits} done";

    /// <summary>Such as "5 to do, 2 overdue, 1 missed, 1 cancelled". Without a part that has no visits. Null when none has.</summary>
    public string? RestText
    {
        get
        {
            string[] parts =
            [
                .. new[]
                    {
                        (Count: Visits - Done - Overdue - Missed, Label: "to do"),
                        (Count: Overdue, Label: "overdue"),
                        (Count: Missed, Label: "missed"),
                        (Count: Cancelled, Label: "cancelled")
                    }
                    .Where(part => part.Count > 0)
                    .Select(part => $"{part.Count} {part.Label}")
            ];
            return parts.Length == 0 ? null : string.Join(", ", parts);
        }
    }

    public static CampaignProgressDto Count(IReadOnlyCollection<CampaignVisitDto> visits) => new(
        visits.Count(visit => visit.State != "Cancelled"),
        visits.Count(visit => visit.State == "Done"),
        visits.Count(visit => visit.IsOverdue),
        visits.Count(visit => visit.State == "Missed"),
        visits.Count(visit => visit.State == "Cancelled"));
}

/// <param name="EndsOn">When its visits are due. One can be due later because its rep is off.</param>
public sealed record CampaignListItemDto(
    int Id, string Name, DateOnly StartsOn, DateOnly EndsOn, CampaignProgressDto Progress)
{
    /// <summary>Such as "Mon 5 Oct 2026 to Fri 30 Oct 2026".</summary>
    public string WindowText => $"{VisitDueDto.Format(StartsOn)} to {VisitDueDto.Format(EndsOn)}";
}

public sealed record CampaignPageDto(CampaignListItemDto[] Items, int? Next);

/// <param name="RepId">Who makes or made the visit, or null when nobody does.</param>
/// <param name="State">Open, Done, Missed or Cancelled.</param>
/// <param name="IsOverdue">Whether it is still open after its due date.</param>
/// <param name="ScheduledOn">The day that the rep plans to make it on, while it is open.</param>
/// <param name="OutcomeId">The latest outcome that a rep recorded for it, or null.</param>
/// <param name="IsCancelledByManager">Whether a manager cancelled it. Otherwise it was the location that closed.</param>
public sealed record CampaignVisitDto(
    int Id,
    CustomerDto Customer,
    LocationDto Location,
    string? RepId,
    string? RepName,
    DateOnly EndsOn,
    string State,
    bool IsOverdue,
    DateOnly? ScheduledOn,
    int? OutcomeId,
    string? MissedReason,
    bool IsCancelledByManager)
{
    public bool IsOpen => State == "Open";

    /// <summary>Such as "Overdue since Fri 16 Oct 2026", "Done" or "Missed: Shop was shut".</summary>
    public string StateText => State switch
    {
        "Open" => $"{(IsOverdue ? "Overdue since" : "Due by")} {VisitDueDto.Format(EndsOn)}",
        "Missed" when MissedReason is not null => $"Missed: {MissedReason}",
        "Cancelled" => IsCancelledByManager ? "Cancelled by a manager" : "Cancelled: the Location closed for good",
        _ => State
    };

    /// <summary>Such as "Scheduled for Mon 12 Oct 2026". Null when the visit is not open.</summary>
    public string? DayText => !IsOpen ? null
        : ScheduledOn is { } day ? $"Scheduled for {VisitDueDto.Format(day)}"
        : "No day yet";
}

/// <summary>A campaign's visits that are one rep's, or nobody's.</summary>
public sealed record CampaignRepVisits(string? RepId, string Name, CampaignVisitDto[] Visits)
{
    public CampaignProgressDto Progress { get; } = CampaignProgressDto.Count(Visits);
}

/// <param name="Today">The day in Ireland that this was read on.</param>
public sealed record CampaignDetailsDto(
    DateOnly Today,
    CampaignListItemDto Campaign,
    CampaignDto About,
    CampaignOutcomeDto[] Outcomes,
    CampaignVisitDto[] Visits)
{
    public int OpenCount => Visits.Count(visit => visit.IsOpen);

    /// <summary>
    ///     How many visits have each outcome now, in the order of the Outcome List, and last how many have none (null).
    ///     Together they are all visits that were not cancelled.
    /// </summary>
    public IEnumerable<(CampaignOutcomeDto? Outcome, int Count)> OutcomeCounts =>
        Outcomes.Append(null).Select(outcome =>
            (outcome, Visits.Count(visit => visit.State != "Cancelled" && visit.OutcomeId == outcome?.Id)));

    /// <summary>The visits by rep, by name. Those that nobody has come first.</summary>
    public IEnumerable<CampaignRepVisits> ByRep => Visits
        .GroupBy(visit => visit.RepId)
        .Select(rep => new CampaignRepVisits(
            rep.Key, rep.First().RepName ?? TeamVisitDetailsDto.NoRep, [.. rep]))
        .OrderBy(rep => rep.RepId is not null)
        .ThenBy(rep => rep.Name, StringComparer.CurrentCultureIgnoreCase)
        .ThenBy(rep => rep.RepId, StringComparer.Ordinal);

    public string? FindOutcome(CampaignVisitDto visit) =>
        Array.Find(Outcomes, outcome => outcome.Id == visit.OutcomeId)?.Name;
}

/// <param name="Count">How many open visits a campaign has, which have the new due date or a later one of their own.</param>
public sealed record ExtendedVisitsDto(int Count);

/// <param name="Count">How many of the visits are cancelled now.</param>
/// <param name="Skipped">How many were left as they are.</param>
public sealed record CancelledVisitsDto(int Count, int Skipped);
