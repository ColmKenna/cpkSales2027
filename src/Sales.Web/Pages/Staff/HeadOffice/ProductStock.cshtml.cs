using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Stock Entry (H-09): records warehouse On Hand stock and dated Incoming deliveries in the product's Unit of Measure.</summary>
public sealed class ProductStockModel(HeadOfficeStockAllocationClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public Guid ProductId { get; set; }

    [BindProperty] public string? OnHand { get; set; }

    [BindProperty] public string? IncomingQuantity { get; set; }

    [BindProperty] public DateOnly? ExpectedOn { get; set; }

    [BindProperty] public string? IncomingNote { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    [TempData] public string? ProblemMessage { get; set; }

    public ProductStockStateDto Stock { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        IActionResult page = await LoadAsync(cancellationToken);
        if (page is PageResult)
            OnHand = Stock.OnHand is { } quantity ? Units.Format(quantity) : null;
        return page;
    }

    public async Task<IActionResult> OnPostOnHandAsync(CancellationToken cancellationToken)
    {
        if (!decimal.TryParse(
                OnHand?.Trim(),
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out decimal quantity) ||
            quantity < 0m ||
            quantity > StockLimits.MaxOnHand ||
            !Quantities.IsPrecise(quantity))
        {
            ModelState.AddModelError(
                nameof(OnHand),
                $"Enter a quantity from 0 to {StockLimits.MaxOnHand:0} with up to {Quantities.MaxDecimals} decimal places.");
            return await LoadAsync(cancellationToken);
        }

        ApiCallResult<ProductStockStateDto> result = await ReadAccessAsync(
            api.SetOnHandAsync(ProductId, quantity, cancellationToken));
        if (result.StatusCode == HttpStatusCode.BadRequest)
        {
            ModelState.AddModelError(nameof(OnHand), "Enter a whole number for a product sold as Each.");
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is not { } saved)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"On Hand for {saved.Name} is now {Units.Describe(saved.OnHand!.Value, saved.Unit)}.";
        return RedirectToPage(new { ProductId });
    }

    public async Task<IActionResult> OnPostAddIncomingAsync(CancellationToken cancellationToken)
    {
        if (!decimal.TryParse(
                IncomingQuantity?.Trim(),
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out decimal quantity) ||
            quantity <= 0m ||
            quantity > StockLimits.MaxIncomingQuantity ||
            !Quantities.IsPrecise(quantity))
        {
            ModelState.AddModelError(
                nameof(IncomingQuantity),
                $"Enter a quantity above 0 up to {StockLimits.MaxIncomingQuantity:0} with up to {Quantities.MaxDecimals} decimal places.");
        }

        if (ExpectedOn is not { } expectedOn)
            ModelState.AddModelError(nameof(ExpectedOn), "Choose the expected arrival date.");

        string? note = string.IsNullOrWhiteSpace(IncomingNote) ? null : IncomingNote.Trim();
        if (note is { Length: > StockLimits.MaxIncomingNoteLength })
            ModelState.AddModelError(
                nameof(IncomingNote), $"Enter a note of up to {StockLimits.MaxIncomingNoteLength} characters.");

        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        ApiCallResult<IncomingDeliveryDto> result = await ReadAccessAsync(
            api.AddIncomingAsync(ProductId, quantity, ExpectedOn!.Value, note, cancellationToken));
        if (result.StatusCode == HttpStatusCode.BadRequest)
        {
            ModelState.AddModelError(nameof(IncomingQuantity), "Enter a whole number for a product sold as Each.");
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is not { } added)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage =
            $"Recorded incoming delivery of {Units.Describe(added.Quantity, added.Unit)} arriving {added.ExpectedOn.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}.";
        return RedirectToPage(new { ProductId });
    }

    public async Task<IActionResult> OnPostRemoveIncomingAsync(int incomingId, CancellationToken cancellationToken)
    {
        ApiCallResult<RemovedIncomingDto> result = await ReadAccessAsync(
            api.RemoveIncomingAsync(ProductId, incomingId, cancellationToken));
        if (result.StatusCode == HttpStatusCode.NotFound)
        {
            ProblemMessage = "That incoming delivery was already removed.";
            return RedirectToPage(new { ProductId });
        }

        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = "Removed the incoming delivery.";
        return RedirectToPage(new { ProductId });
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<ProductStockStateDto> result = await ReadAccessAsync(
            api.GetProductStockAsync(ProductId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Stock = result.Value;
        return Page();
    }
}
