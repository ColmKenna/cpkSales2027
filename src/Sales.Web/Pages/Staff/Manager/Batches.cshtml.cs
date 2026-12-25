using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>The named batches in which locations were reassigned, latest first.</summary>
public sealed class BatchesModel(ManagerClient api) : StaffDataPageModel
{
    /// <summary>The last batch on the page before this one.</summary>
    [BindProperty(SupportsGet = true)] public int? After { get; set; }

    public BatchPageDto Listed { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<BatchPageDto> result = await ReadAccessAsync(api.GetBatchesAsync(After, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Listed = result.Value;
        return Page();
    }
}
