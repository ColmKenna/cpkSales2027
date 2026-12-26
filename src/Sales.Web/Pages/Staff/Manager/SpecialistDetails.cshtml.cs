using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>One specialist assignment with the locations that it matches now, and the way to end it.</summary>
public sealed class SpecialistDetailsModel(ManagerClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int Id { get; set; }

    /// <summary>Whether the manager is asked to confirm that it should end.</summary>
    [BindProperty(SupportsGet = true)] public bool Confirm { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    public SpecialistDetailsDto Details { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<SpecialistDetailsDto> result = await ReadAccessAsync(api.GetSpecialistAsync(Id, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Details = result.Value;
        return Page();
    }

    public async Task<IActionResult> OnPostEndAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<SpecialistSummaryDto> result = await ReadAccessAsync(api.EndSpecialistAsync(Id, cancellationToken));
        if (result.Value is not { } ended)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"{ended.RepName} is no longer a Specialist for this scope.";
        return RedirectToPage("./SpecialistDetails", new { id = Id });
    }
}
