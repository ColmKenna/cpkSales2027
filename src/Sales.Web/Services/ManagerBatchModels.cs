namespace Sales.Web.Services;

public sealed record LocationFilterDto(string? Search, int? CountyId, int? TownId, int? ProfileId, int? TypeId);

public sealed record OwnedTownDto(int Id, string Name, int Locations);
public sealed record OwnedCountyDto(int Id, string Name, string Region, OwnedTownDto[] Towns);
public sealed record FilterChoiceDto(int Id, string Name);
public sealed record BatchLocationDto(CustomerDto Customer, LocationDto Location);

/// <param name="Owned">How many locations the rep owns in all.</param>
/// <param name="Matching">How many of them the filter lets through.</param>
/// <param name="Locations">Those locations. Empty when there are too many for one batch.</param>
/// <param name="OpenVisits">Those of them that wait for a visit, first due date first.</param>
public sealed record ReassignableLocationsDto(
    int Owned,
    int Matching,
    BatchLocationDto[] Locations,
    OpenVisitDto[] OpenVisits,
    OwnedCountyDto[] Counties,
    FilterChoiceDto[] Profiles,
    FilterChoiceDto[] Types);

/// <summary>The visit that a location waits for. One Call completes everything that is due there.</summary>
/// <param name="EndsOn">The first due date.</param>
/// <param name="ScheduledOn">The day that it is planned on, or null.</param>
/// <param name="HeldBy">Who makes it when that is not the location's rep. Otherwise null.</param>
public sealed record OpenVisitDto(
    int LocationId, DateOnly EndsOn, bool IsOverdue, DateOnly? ScheduledOn, string? HeldBy)
{
    /// <summary>Such as "Overdue since Sun 1 Nov 2026 · Scheduled for Tuesday 3 November · Emer makes it".</summary>
    public string Text => $"{(IsOverdue ? "Overdue since" : "By")} {VisitDueDto.Format(EndsOn)} · " +
        (ScheduledOn is { } day ? $"Scheduled for {VisitDueDto.Name(day)}" : "No day yet") +
        (HeldBy is null ? "" : $" · {HeldBy} makes it");
}

/// <summary>An open visit at a location that is about to go to another rep.</summary>
public sealed record MovingVisitDto(BatchLocationDto At, OpenVisitDto Visit);

/// <param name="Items">First due date first. Empty when there are too many to choose from one by one.</param>
public sealed record MovingVisitsDto(int Count, MovingVisitDto[] Items);

/// <summary>What the manager decided about open visits.</summary>
/// <param name="LeaveAt">The locations whose visits stay with the first rep when not all do.</param>
public sealed record VisitChoiceDto(bool LeaveAll, int[] LeaveAt);

/// <param name="Found">Null until a rep who holds something is chosen.</param>
public sealed record BatchFormDto(RepDto[] Holders, RepDto[] Reps, RepDto? From, ReassignableLocationsDto? Found);
public sealed record SavedBatchDto(int Id, RepDto To);

/// <param name="At">When the locations were reassigned, in Irish time.</param>
public sealed record BatchSummaryDto(
    int Id, string Name, string FromRep, string ToRep, DateTimeOffset At, int Locations);
public sealed record BatchPageDto(BatchSummaryDto[] Items, int? Next);

/// <param name="At">When the locations were returned, in Irish time.</param>
public sealed record ReversalSummaryDto(DateTimeOffset At, int Locations);
public sealed record BatchDetailsDto(
    BatchSummaryDto Batch, BatchLocationDto[] Locations, ReversalSummaryDto[] Reversals);

/// <summary>One location of a batch, and what returning it would do.</summary>
/// <param name="State">Unchanged, ChangedSince, AreaChanged, SameOwner or NotARep.</param>
/// <param name="Owner">Who owns it now, or null when it is unassigned.</param>
/// <param name="ReturnsTo">Who would own it, or null when it would be unassigned.</param>
/// <param name="Key">Sent back to return the location. Null when it cannot be returned.</param>
public sealed record BatchReturnDto(
    BatchLocationDto Item, string State, EffectiveOwnerDto? Owner, EffectiveOwnerDto? ReturnsTo, string? Key)
{
    /// <summary>The visit that would move to another rep with it, or null.</summary>
    public OpenVisitDto? Visit { get; init; }

    /// <summary>Whether that visit can stay with the rep who has it now, who has to be a rep still.</summary>
    public bool CanLeaveVisit { get; init; }

    public bool IsUnchanged => State == "Unchanged";
    public string OwnerText => Describe(Owner);
    public string ReturnsToText => Describe(ReturnsTo);

    private static string Describe(EffectiveOwnerDto? owner) => owner is null ? "nobody"
        : owner.ViaLevel == "Location" ? $"{owner.RepName} (assigned directly)"
        : $"{owner.RepName} (via {owner.ViaName})";
}

public sealed record BatchReturnsDto(BatchSummaryDto Batch, BatchReturnDto[] Locations);
