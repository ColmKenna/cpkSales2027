using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Where Head Office starts: what waits for a decision, and the way to everything else.</summary>
public sealed class WorklistModel(
    HeadOfficeRangeClient ranges,
    HeadOfficeDuplicateClient duplicates,
    HeadOfficeOrdersClient orders,
    HeadOfficeStockAllocationClient stockAllocation) : StaffDataPageModel
{
    /// <summary>What was decided last.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public WaitingRangeProposalsDto Proposals { get; private set; } = null!;
    public WaitingDuplicatesDto Duplicates { get; private set; } = null!;
    public HeldOrderQueueDto HeldOrders { get; private set; } = null!;
    public ShortProductQueueDto ShortProducts { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        Task<ApiCallResult<WaitingRangeProposalsDto>> proposals = ranges.GetWaitingProposalsAsync(cancellationToken);
        Task<ApiCallResult<HeldOrderQueueDto>> held = orders.GetHeldOrdersAsync(cancellationToken);
        Task<ApiCallResult<ShortProductQueueDto>> shorts = stockAllocation.GetShortProductsAsync(cancellationToken);
        ApiCallResult<WaitingDuplicatesDto> prospects = await ReadAccessAsync(duplicates.GetWaitingAsync(cancellationToken));
        ApiCallResult<WaitingRangeProposalsDto> result = await ReadAccessAsync(proposals);
        ApiCallResult<HeldOrderQueueDto> heldResult = await ReadAccessAsync(held);
        ApiCallResult<ShortProductQueueDto> shortResult = await ReadAccessAsync(shorts);
        if (result.Value is null || prospects.Value is null || heldResult.Value is null || shortResult.Value is null)
            return StaffAccessFilter.Failure(
                result.Value is null ? result.StatusCode
                : prospects.Value is null ? prospects.StatusCode
                : heldResult.Value is null ? heldResult.StatusCode
                : shortResult.StatusCode);

        (Proposals, Duplicates, HeldOrders, ShortProducts) = (result.Value, prospects.Value, heldResult.Value, shortResult.Value);
        return Page();
    }
}
