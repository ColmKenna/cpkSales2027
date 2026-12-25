using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>
///     A submitted order and its state now. The rep who took it can open it, and so can the location's rep now. A
///     draft opens in <see cref="OrderEntryModel" /> instead.
/// </summary>
public sealed class SavedOrderModel(RepClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int LocationId { get; set; }
    [BindProperty(SupportsGet = true)] public int OrderId { get; set; }

    /// <summary>Set by the page that builds an order, when it can no longer be changed.</summary>
    [TempData] public string? ProblemMessage { get; set; }

    public SavedOrderRecordDto Order { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<SavedOrderRecordDto> result = await ReadAccessAsync(
            api.GetSavedOrderAsync(LocationId, OrderId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Order = result.Value;
        return Page();
    }

    /// <summary>Records that the rep told the customer what was not supplied. Sending it twice is safe.</summary>
    public async Task<IActionResult> OnPostToldAsync(CancellationToken cancellationToken) =>
        ShowAgain(await ReadAccessAsync(api.TellNotSuppliedAsync(LocationId, OrderId, cancellationToken)));

    /// <summary>Takes it back. Sending it twice is safe.</summary>
    public async Task<IActionResult> OnPostUndoAsync(CancellationToken cancellationToken) =>
        ShowAgain(await ReadAccessAsync(api.UndoToldAsync(LocationId, OrderId, cancellationToken)));

    private IActionResult ShowAgain(ApiCallResult<ChangedOrderDto> result) =>
        result.Value is null
            ? StaffAccessFilter.Failure(result.StatusCode)
            : RedirectToPage(null, null, new { LocationId, OrderId }, "not-supplied");
}
