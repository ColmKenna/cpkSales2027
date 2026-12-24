using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     A submitted order. Nothing here accepts it or changes its lines, because the order cut-off accepts orders
///     and Head Office never edits them.
/// </summary>
public sealed class OrderDetailsModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int OrderId { get; set; }

    public HeadOfficeOrderDetailsDto Order { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<HeadOfficeOrderDetailsDto> result = await ReadAccessAsync(
            api.GetHeadOfficeOrderAsync(OrderId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Order = result.Value;
        return Page();
    }
}
