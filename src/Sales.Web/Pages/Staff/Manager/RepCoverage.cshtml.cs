using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>What one rep owns and is a specialist at now, and which locations they gained and lost.</summary>
public sealed class RepCoverageModel(ManagerClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public string RepId { get; set; } = string.Empty;

    /// <summary>Whether to list every change instead of the latest.</summary>
    [BindProperty(SupportsGet = true)] public bool AllChanges { get; set; }

    public RepCoverageDetailsDto Details { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<RepCoverageDetailsDto> result = await ReadAccessAsync(
            api.GetRepCoverageAsync(RepId, AllChanges, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Details = result.Value;
        return Page();
    }
}
