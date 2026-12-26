namespace Sales.Web.Services;

/// <summary>A business that a rep visited and that is not a customer.</summary>
public sealed record ProspectDto(int Id, string Name, TownDto Town)
{
    /// <summary>Such as "Main Street Pharmacy in Arklow, Wicklow".</summary>
    public string Text => $"{Name} in {Town.Name}, {Town.County}";
}

/// <param name="Towns">The towns that the lead's text ends with.</param>
public sealed record ProspectStartDto(LeadDto Lead, TownMatchesDto Towns);

/// <param name="SubmissionId">New for each prospect, so that sending it twice saves it once.</param>
/// <param name="LeadId">The lead that the rep visited.</param>
public sealed record CreateProspectDto(Guid SubmissionId, int LeadId, string Name, int TownId, string? Notes);
