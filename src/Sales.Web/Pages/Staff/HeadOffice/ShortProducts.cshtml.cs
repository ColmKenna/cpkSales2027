using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>The exception-only Short Products queue (H-08), ordered by pressure.</summary>
public sealed class ShortProductsModel(HeadOfficeStockAllocationClient api) : StaffDataPageModel
{
    [TempData] public string? StatusMessage { get; set; }

    public ShortProductQueueDto Queue { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<ShortProductQueueDto> result = await ReadAccessAsync(api.GetShortProductsAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Queue = result.Value;
        return Page();
    }
}
