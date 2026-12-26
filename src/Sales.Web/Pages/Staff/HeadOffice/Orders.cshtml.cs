using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>The orders that reps have submitted, one state at a time, with the last submitted first.</summary>
public sealed class OrdersModel(HeadOfficeOrdersClient api) : StaffDataPageModel
{
    /// <summary>Accepted comes first, because those are the orders for the warehouse.</summary>
    internal static readonly string[] States = ["Accepted", "Pending", "Held", "Rejected", "Cancelled"];

    [BindProperty(SupportsGet = true)] public string? State { get; set; }
    [BindProperty(SupportsGet = true)] public int? After { get; set; }

    public HeadOfficeOrderListDto Orders { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        State ??= States[0];
        if (!ModelState.IsValid || !States.Contains(State, StringComparer.Ordinal))
            return BadRequest();

        ApiCallResult<HeadOfficeOrderListDto> result = await ReadAccessAsync(
            api.GetHeadOfficeOrdersAsync(State, After, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Orders = result.Value;
        return Page();
    }
}
