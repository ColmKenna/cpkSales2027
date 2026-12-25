using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>What the signed-in rep has recorded today, and what was not supplied on their orders.</summary>
public sealed class HomeModel(RepClient api) : StaffDataPageModel
{
    /// <summary>Whether the orders that lost products are in view, and not only their number.</summary>
    [BindProperty(SupportsGet = true)] public bool ShowNotSupplied { get; set; }

    public RepHomeDto Home { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<RepHomeDto> result = await ReadAccessAsync(api.GetRepHomeAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Home = result.Value;
        return Page();
    }

    /// <summary>Records that the rep told the customer what was not supplied. Sending it twice is safe.</summary>
    public async Task<IActionResult> OnPostToldAsync(int locationId, int orderId, CancellationToken cancellationToken) =>
        ShowAgain(orderId, await ReadAccessAsync(api.TellNotSuppliedAsync(locationId, orderId, cancellationToken)));

    /// <summary>Takes it back. Sending it twice is safe.</summary>
    public async Task<IActionResult> OnPostUndoAsync(int locationId, int orderId, CancellationToken cancellationToken) =>
        ShowAgain(orderId, await ReadAccessAsync(api.UndoToldAsync(locationId, orderId, cancellationToken)));

    private IActionResult ShowAgain(int orderId, ApiCallResult<ChangedOrderDto> result) =>
        result.Value is null
            ? StaffAccessFilter.Failure(result.StatusCode)
            : RedirectToPage(null, null, new { ShowNotSupplied = true }, $"not-supplied-{orderId}");
}
