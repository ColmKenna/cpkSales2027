using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     Release Confirmation (H-11): previews a batch or single-order Partial Release, surfaces Closed-location and
///     Run-out Remaining cap exceptions before release, and confirms queuing allocated stock to the warehouse.
/// </summary>
public sealed class ReleaseAllocationModel(HeadOfficeStockAllocationClient api) : StaffDataPageModel
{
    public sealed class ReleaseLineInput
    {
        public int OrderId { get; set; }
        public decimal Quantity { get; set; }
    }

    [BindProperty(SupportsGet = true)] public Guid ProductId { get; set; }

    [BindProperty] public Guid SubmissionId { get; set; }

    [BindProperty] public int? SingleOrderId { get; set; }

    [BindProperty] public List<int> IncludedIncomingIds { get; set; } = [];

    [BindProperty] public Dictionary<int, string?> Allocations { get; set; } = [];

    [BindProperty] public List<ReleaseLineInput> Lines { get; set; } = [];

    [TempData] public string? StatusMessage { get; set; }

    public string? SyntaxError { get; private set; }
    public ReleaseAllocationPreviewDto? Preview { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<AllocationViewDto> result = await ReadAccessAsync(
            api.GetAllocationViewAsync(ProductId, null, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        return RedirectToPage("./AllocateProduct", new { ProductId });
    }

    public async Task<IActionResult> OnPostPreviewAsync(int? singleOrderId, CancellationToken cancellationToken)
    {
        SingleOrderId = singleOrderId;
        List<ReleaseAllocationEntryDto> entries = [];

        IEnumerable<KeyValuePair<int, string?>> source = singleOrderId is { } onlyId
            ? [new KeyValuePair<int, string?>(onlyId, Allocations.GetValueOrDefault(onlyId))]
            : Allocations;

        foreach ((int orderId, string? rawValue) in source)
        {
            string? raw = rawValue?.Trim();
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
                    SyntaxError = $"Order {orderId} has an invalid allocation quantity. Go back and enter a non-negative number with up to {Quantities.MaxDecimals} decimal places.";
                    return Page();
                }
            }

            entries.Add(new ReleaseAllocationEntryDto(orderId, quantity));
        }

        ApiCallResult<ReleaseAllocationPreviewDto> result = await ReadAccessAsync(
            api.PreviewReleaseAsync(ProductId, entries, IncludedIncomingIds, singleOrderId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Preview = result.Value;
        SubmissionId = Guid.CreateVersion7();
        IncludedIncomingIds = [.. Preview.IncludedIncomingIds];
        Lines = [.. Preview.Lines.Select(l => new ReleaseLineInput { OrderId = l.OrderId, Quantity = l.ToRelease })];
        return Page();
    }

    public async Task<IActionResult> OnPostConfirmAsync(CancellationToken cancellationToken)
    {
        if (SubmissionId == Guid.Empty)
            return BadRequest();

        List<ReleaseAllocationEntryDto> entries =
            [.. Lines.Select(l => new ReleaseAllocationEntryDto(l.OrderId, l.Quantity))];

        ApiCallResult<ReleaseOutcomeDto> result = await ReadAccessAsync(
            api.ConfirmReleaseAsync(ProductId, SubmissionId, entries, IncludedIncomingIds, SingleOrderId, cancellationToken));
        if (result.StatusCode == System.Net.HttpStatusCode.BadRequest)
        {
            SyntaxError = "One or more allocation quantities are invalid for this product's Unit of Measure. Return to Allocation View and try again.";
            return Page();
        }

        if (result.Value is not { } outcome)
            return StaffAccessFilter.Failure(result.StatusCode);

        if (!outcome.Released)
        {
            Preview = outcome.Preview;
            if (Preview is not null)
            {
                IncludedIncomingIds = [.. Preview.IncludedIncomingIds];
                Lines = [.. Preview.Lines.Select(l => new ReleaseLineInput { OrderId = l.OrderId, Quantity = l.ToRelease })];
            }

            return Page();
        }

        string unit = outcome.Preview?.Unit ?? Units.Each;
        string name = outcome.Preview?.Name ?? "product";
        StatusMessage = $"Released {Units.Describe(outcome.TotalReleased, unit)} of {name} to the warehouse.";
        bool hasRemaining = outcome.Preview?.Lines.Any(l => l.RemainingWaiting > 0m) == true;
        return hasRemaining
            ? RedirectToPage("./AllocateProduct", new { ProductId })
            : RedirectToPage("./ShortProducts");
    }
}
