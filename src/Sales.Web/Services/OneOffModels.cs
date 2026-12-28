namespace Sales.Web.Services;

/// <summary>What a manager sees while they ask for a one-off visit at a location.</summary>
/// <param name="OwnerId">The Primary Rep, or null while there is none.</param>
/// <param name="Closure">When the location is closed for a while, now or later, or null.</param>
/// <param name="Minutes">Its Visit Duration, or null when nobody has said.</param>
/// <param name="VisitsDue">The open visits there that have begun or begin soon, first due date first.</param>
public sealed record OneOffDetailsDto(
    DateOnly Today,
    CustomerDto Customer,
    LocationDto Location,
    string? OwnerId,
    string? OwnerName,
    ClosedDaysDto? Closure,
    int? Minutes,
    VisitDueDto[] VisitsDue,
    DueReasonTypeDto[] ReasonTypes);

public sealed record OneOffFormDto(RepDto[] Reps, OneOffDetailsDto Details);

/// <param name="Key">New for each visit, so that sending it twice creates it once.</param>
/// <param name="SeenOwnerId">The Primary Rep that the manager saw, or null when there was none.</param>
public sealed record NewOneOffDto(
    Guid Key,
    string RepId,
    string? SeenOwnerId,
    DateOnly StartsOn,
    DateOnly EndsOn,
    string? Reason,
    int? ReasonTypeId,
    DateOnly? SuggestedOn,
    int? Minutes);

public sealed record SavedOneOffDto(int Id);
