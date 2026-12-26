using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>What is behind one line of the overview: a rep, a region, or the visits that nobody has.</summary>
public sealed class TeamVisitsModel(ManagerClient api) : StaffDataPageModel
{
    /// <summary>How many of each are in view. The others open beneath them.</summary>
    public const int First = 10;

    [BindProperty(SupportsGet = true)] public string? RepId { get; set; }

    [BindProperty(SupportsGet = true)] public int? RegionId { get; set; }

    /// <summary>Whether to list what is outside the manager's area too.</summary>
    [BindProperty(SupportsGet = true)] public bool Everywhere { get; set; }

    public TeamVisitDetailsDto Details { get; private set; } = null!;

    /// <summary>Whether to say whose visit each is.</summary>
    public bool ShowsRep => RegionId is not null;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || (RepId is not null && RegionId is not null))
            return NotFound();

        ApiCallResult<TeamVisitDetailsDto> result = await ReadAccessAsync(
            api.GetTeamVisitDetailsAsync(RepId, RegionId, Everywhere, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Details = result.Value;
        return Page();
    }
}

/// <summary>A visit in a list, with what there is to say about it.</summary>
/// <param name="Lines">Beneath the location. Null ones are left out.</param>
/// <param name="AbsenceId">The absence whose decisions it leads to, or null.</param>
public sealed record TeamVisitItem(TeamVisitDto Visit, string?[] Lines, int? AbsenceId = null);

/// <summary>One of the lists of <see cref="TeamVisitsModel" />.</summary>
/// <param name="Id">What the overview's counts lead to.</param>
public sealed record TeamVisitList(string Id, string Title, string? Help, TeamVisitItem[] Items);
