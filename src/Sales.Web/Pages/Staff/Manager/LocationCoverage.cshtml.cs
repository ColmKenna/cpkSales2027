using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>
///     How often one location is visited, who owns it, through which assignment, who is a specialist there, and who was
///     assigned before.
/// </summary>
public sealed class LocationCoverageModel(ManagerClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int Id { get; set; }

    /// <summary>What was changed about the visits. The pages that change them set it too.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    public LocationCoverageDto Coverage { get; private set; } = null!;

    public CoveredPlaceDto Location => Coverage.Path[^1];

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        ModelState.IsValid ? LoadAsync(cancellationToken) : Task.FromResult<IActionResult>(BadRequest());

    /// <summary>Cancels a single one-off visit. Sending it twice is safe.</summary>
    public async Task<IActionResult> OnPostCancelOneOffAsync(int visitId, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<SavedOneOffDto> result = await ReadAccessAsync(api.CancelOneOffAsync(Id, visitId, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            IActionResult page = await LoadAsync(cancellationToken);
            if (page is PageResult)
                ErrorMessage = "This visit is not open any more, so nothing was cancelled. These are the visits now.";
            return page;
        }

        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = "The one-off visit is cancelled.";
        return RedirectToPage(new { Id });
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<LocationCoverageDto> result = await ReadAccessAsync(
            api.GetLocationCoverageAsync(Id, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Coverage = result.Value;
        return Page();
    }
}
