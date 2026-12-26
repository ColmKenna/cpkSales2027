using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     Allocation View (H-10): shows Waiting Orders (newly arrived since draft first, then Sole Blockers, then oldest),
///     computes a complete-what-you-can Proposed Split or resumes a saved Draft Allocation, and recalculates live.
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

        ApplyView(result.Value);
        return Page();
    }

    public async Task<IActionResult> OnPostProposedSplitAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<AllocationViewDto> result = await ReadAccessAsync(
            api.GetAllocationViewAsync(ProductId, IncludedIncomingIds, cancellationToken, ignoreDraft: true));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        ModelState.Clear();
        ApplyView(result.Value);
        return Page();
    }

    public async Task<IActionResult> OnPostRecalculateAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<AllocationViewDto> result = await ReadAccessAsync(
            api.GetAllocationViewAsync(ProductId, IncludedIncomingIds, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        ParseAndCompute(result.Value);
        return Page();
    }

    public async Task<IActionResult> OnPostSaveDraftAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<AllocationViewDto> result = await ReadAccessAsync(
            api.GetAllocationViewAsync(ProductId, IncludedIncomingIds, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        ParseAndCompute(result.Value);
        if (RowErrors.Count > 0)
            return Page();

        List<ReleaseAllocationEntryDto> entries =
            [.. Allocation.Orders.Select(o => new ReleaseAllocationEntryDto(o.OrderId, ParsedAllocations.GetValueOrDefault(o.OrderId)))];
        ApiCallResult<SavedAllocationDraftDto> save = await ReadAccessAsync(
            api.SaveDraftAsync(ProductId, entries, IncludedIncomingIds, cancellationToken));
        if (save.StatusCode == HttpStatusCode.BadRequest)
        {
            ModelState.AddModelError(string.Empty, "Could not save draft allocation. Check quantities and try again.");
            return Page();
        }

        if (save.Value is null)
            return StaffAccessFilter.Failure(save.StatusCode);

        StatusMessage = "Draft allocation saved.";
        return RedirectToPage(new { ProductId });
    }

    public async Task<IActionResult> OnPostDiscardDraftAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<DiscardedAllocationDraftDto> result = await ReadAccessAsync(
            api.DiscardDraftAsync(ProductId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = "Draft allocation discarded.";
        return RedirectToPage(new { ProductId });
    }

    private void ApplyView(AllocationViewDto view)
    {
        Allocation = view;
        IncludedIncomingIds = [.. view.IncludedIncomingIds];
        Allocations = view.Orders.ToDictionary(o => o.OrderId, o => (string?)Units.Format(o.EffectiveQuantity));
        ParsedAllocations = view.Orders.ToDictionary(o => o.OrderId, o => o.EffectiveQuantity);
        PoolAvailable = view.PoolAvailable;
        AllocatedTotal = view.Orders.Sum(o => o.EffectiveQuantity);
        CompleteCount = view.Orders.Count(o => o.EffectiveQuantity >= o.Outstanding);
        StillShortCount = view.Orders.Length - CompleteCount;
    }

    private void ParseAndCompute(AllocationViewDto view)
    {
        Allocation = view;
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
    }

    private void SetRowError(int orderId, string message)
    {
        RowErrors[orderId] = message;
        ModelState.AddModelError($"Allocations[{orderId}]", message);
    }
}
