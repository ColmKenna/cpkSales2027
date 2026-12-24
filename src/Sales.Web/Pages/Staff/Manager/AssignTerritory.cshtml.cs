using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>
///     Assigns a rep to one place in two steps: choosing a rep opens this page with the impact of the
///     assignment, and only confirming it changes anything.
/// </summary>
public sealed class AssignTerritoryModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public string Level { get; set; } = string.Empty;

    [BindProperty(SupportsGet = true)] public int Id { get; set; }

    /// <summary>The chosen rep.</summary>
    [BindProperty(SupportsGet = true)] public string? RepId { get; set; }

    /// <summary>The moves that the page showed, sent back so that nothing else is moved.</summary>
    [BindProperty] public List<ExpectedMoveDto> Moving { get; set; } = [];

    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    public AssignmentFormDto Form { get; private set; } = null!;

    public CoveredPlaceDto Place => Form.Path[^1];

    /// <summary>Whether the chosen rep is assigned to this very place, rather than through a broader one.</summary>
    public bool IsAssignedAlready => Place.IsAssignedDirectly && Place.Owner?.RepId == Form.Rep?.Id;

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        ModelState.IsValid ? LoadAsync(cancellationToken) : Task.FromResult<IActionResult>(BadRequest());

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || RepId is null)
            return BadRequest();

        ApiCallResult<AssignedPlaceDto> result = await ReadAccessAsync(
            api.AssignTerritoryAsync(Level, Id, RepId, Moving, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ErrorMessage = "The Locations or their owners have changed, so nothing was assigned. Check the new impact below.";
            return await LoadAsync(cancellationToken);
        }

        // Someone who has just stopped being a rep. Loading the page again says so.
        if (result.StatusCode == HttpStatusCode.BadRequest)
            return await LoadAsync(cancellationToken);

        if (result.Value is not { } assigned)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Assigned {assigned.Path[^1].Name} to {assigned.Rep.Name}.";
        return RedirectToPage("./Territories", TerritoriesModel.RouteTo(assigned.Path[..^1]));
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<AssignmentFormDto> result = await ReadAccessAsync(
            api.GetAssignmentAsync(Level, Id, RepId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Form = result.Value;
        if (!string.IsNullOrEmpty(RepId) && Form.Rep is null)
            ModelState.AddModelError(nameof(RepId), "This person is no longer a rep. Choose someone else.");
        return Page();
    }
}
