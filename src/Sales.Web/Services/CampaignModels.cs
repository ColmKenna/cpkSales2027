namespace Sales.Web.Services;

/// <summary>A kind of reason for asking for a visit.</summary>
/// <param name="Icon">Clock, Star, Tag or Warning.</param>
/// <param name="Colour">Red, Amber, Green or Purple.</param>
public sealed record DueReasonTypeDto(int Id, string Name, string Icon, string Colour);

/// <summary>What everybody who sees one of a Visit Campaign's visits reads about it.</summary>
/// <param name="Reason">Why the due date matters, or null.</param>
public sealed record CampaignDto(int Id, string Name, string? Reason, DueReasonTypeDto? ReasonType)
{
    /// <summary>Such as "Order deadline: Autumn range order deadline". Null when the manager gave no reason.</summary>
    public string? ReasonText => ReasonType is null ? Reason
        : Reason is null ? ReasonType.Name
        : $"{ReasonType.Name}: {Reason}";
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

public sealed record CampaignOutcomeDto(string Name, bool CompletesVisit)
{
    public string EffectText => CompletesVisit ? "Completes the visit" : "The visit stays due";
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

/// <param name="Visits">How many visits it was created with.</param>
public sealed record CampaignListItemDto(int Id, string Name, DateOnly StartsOn, DateOnly EndsOn, int Visits)
{
    /// <summary>Such as "Mon 5 Oct 2026 to Fri 30 Oct 2026".</summary>
    public string WindowText => $"{VisitDueDto.Format(StartsOn)} to {VisitDueDto.Format(EndsOn)}";
}

public sealed record CampaignPageDto(CampaignListItemDto[] Items, int? Next);

/// <param name="RepName">Who makes the visit, or null when nobody does.</param>
public sealed record CampaignVisitDto(CustomerDto Customer, LocationDto Location, string? RepName);

public sealed record CampaignDetailsDto(
    CampaignListItemDto Campaign, CampaignDto About, CampaignOutcomeDto[] Outcomes, CampaignVisitDto[] Visits);
