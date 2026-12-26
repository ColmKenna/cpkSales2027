using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     Allocation View (H-10): shows Waiting Orders ranked Sole Blockers first then oldest first, computes a
///     complete-what-you-can Proposed Split, and recalculates live as Head Office adjusts lines or includes Incoming
///     delivery pools.
/// </summary>
public sealed class AllocateProductModel(HeadOfficeStockAllocationClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public Guid ProductId { get; set; }

    [BindProperty] public List<int> IncludedIncomingIds { get; set; } = [];

    [BindProperty] public Dictionary<int, string?> Allocations { get; set; } = [];

    [TempData] public string? StatusMessage { get; set; }

    public AllocationViewDto Allocation { get; private set; } = null!;
    public Dictionary<int, string> RowErrors { get; private set; } = [];
    public Dictionary<int, decimal> ParsedAllocations { get; private set; } = [];
    public decimal PoolAvailable { get; private set; }
    public decimal AllocatedTotal { get; private set; }
    public decimal PoolRemaining => PoolAvailable - AllocatedTotal;
    public int CompleteCount { get; private set; }
    public int StillShortCount { get; private set; }
    public bool IsOverAllocated => AllocatedTotal > PoolAvailable;
    public string LiveHeaderText => AllocationViewDto.FormatOrdersSummary(CompleteCount, StillShortCount);

    public async Task<IActionResult> OnGetAsync(int[]? includeIncoming, CancellationToken cancellationToken)
    {
        ApiCallResult<AllocationViewDto> result = await ReadAccessAsync(
            api.GetAllocationViewAsync(ProductId, includeIncoming, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        ApplyProposed(result.Value);
        return Page();
    }

    public async Task<IActionResult> OnPostProposedSplitAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<AllocationViewDto> result = await ReadAccessAsync(
            api.GetAllocationViewAsync(ProductId, IncludedIncomingIds, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        ModelState.Clear();
        ApplyProposed(result.Value);
        return Page();
    }

    public async Task<IActionResult> OnPostRecalculateAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<AllocationViewDto> result = await ReadAccessAsync(
            api.GetAllocationViewAsync(ProductId, IncludedIncomingIds, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Allocation = result.Value;
        IncludedIncomingIds = [.. Allocation.IncludedIncomingIds];
        PoolAvailable = Allocation.PoolAvailable;
        bool isEach = Allocation.Unit == Units.Each;

        foreach (AllocationWaitingOrderDto order in Allocation.Orders)
        {
            string? raw = Allocations.GetValueOrDefault(order.OrderId)?.Trim();
            decimal quantity = 0m;
            if (!string.IsNullOrEmpty(raw))
            {
                if (!decimal.TryParse(
                        raw,
                        NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture,
                        out quantity) ||
                    quantity < 0m ||
                    !Quantities.IsPrecise(quantity))
                {
                    SetRowError(order.OrderId,
                        $"Enter a quantity from 0 to {Units.Format(order.Outstanding)} with up to {Quantities.MaxDecimals} decimal places.");
                    quantity = 0m;
                }
                else if (isEach && !decimal.IsInteger(quantity))
                {
                    SetRowError(order.OrderId, "Enter a whole number for a product sold as Each.");
                    quantity = 0m;
                }
                else if (quantity > order.Outstanding)
                {
                    SetRowError(order.OrderId,
                        $"Cannot allocate more than {Units.Describe(order.Outstanding, Allocation.Unit)} outstanding.");
                }
            }
            else
            {
                Allocations[order.OrderId] = "0";
            }

            ParsedAllocations[order.OrderId] = quantity;
        }

        AllocatedTotal = ParsedAllocations.Values.Sum();
        CompleteCount = Allocation.Orders.Count(o => ParsedAllocations.GetValueOrDefault(o.OrderId) >= o.Outstanding);
        StillShortCount = Allocation.Orders.Length - CompleteCount;
        return Page();
    }

    private void ApplyProposed(AllocationViewDto view)
    {
        Allocation = view;
        IncludedIncomingIds = [.. view.IncludedIncomingIds];
        Allocations = view.Orders.ToDictionary(o => o.OrderId, o => (string?)Units.Format(o.ProposedQuantity));
        ParsedAllocations = view.Orders.ToDictionary(o => o.OrderId, o => o.ProposedQuantity);
        PoolAvailable = view.PoolAvailable;
        AllocatedTotal = view.Orders.Sum(o => o.ProposedQuantity);
        CompleteCount = view.CompleteOrderCount;
        StillShortCount = view.StillShortOrderCount;
    }

    private void SetRowError(int orderId, string message)
    {
        RowErrors[orderId] = message;
        ModelState.AddModelError($"Allocations[{orderId}]", message);
    }
}
