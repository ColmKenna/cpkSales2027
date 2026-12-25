using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Orders;

[Authorize]
public sealed class IndexModel(
    SalesPublicApiClient publicApiClient,
    SalesAuthorizedApiClient authorizedApiClient) : PageModel
{
    public IReadOnlyList<PublicCatalogItemDto> CatalogItems { get; private set; } = [];
    public IReadOnlyList<OrderDto> Orders { get; private set; } = [];
    public string? ErrorMessage { get; private set; }
    public string? NextCatalogCursor { get; private set; }

    [BindProperty(SupportsGet = true)]
    public string? CatalogCursor { get; set; }

    [TempData]
    public string? StatusMessage { get; set; }

    [BindProperty]
    public Guid SelectedCatalogItemId { get; set; }

    [BindProperty]
    public decimal Quantity { get; set; } = 1;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        await LoadDataAsync(cancellationToken);
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (SelectedCatalogItemId == Guid.Empty)
            ModelState.AddModelError(nameof(SelectedCatalogItemId), "Select a catalog item.");

        if (Quantity is <= 0 or > 1000)
            ModelState.AddModelError(nameof(Quantity), "Quantity must be above 0 and at most 1000.");

        if (!ModelState.IsValid)
        {
            await LoadDataAsync(cancellationToken);
            return Page();
        }

        ApiCallResult<OrderDto> createResult = await authorizedApiClient.CreateOrderAsync(
            new CreateOrderDto(SelectedCatalogItemId, Quantity),
            cancellationToken);

        if (!createResult.Succeeded)
        {
            ErrorMessage = createResult.ErrorMessage;
            await LoadDataAsync(cancellationToken);

            // The API checks the quantity against the item's minimum and step but does not say more than that.
            PublicCatalogItemDto? item = CatalogItems.FirstOrDefault(i => i.Id == SelectedCatalogItemId);
            if (createResult.StatusCode == HttpStatusCode.BadRequest && item is { IsOrderable: false })
            {
                ErrorMessage = null;
                ModelState.AddModelError(
                    nameof(SelectedCatalogItemId), $"{item.Label} can't be ordered now. Choose another item.");
            }
            else if (createResult.StatusCode == HttpStatusCode.BadRequest &&
                item?.Measure.FindProblem(Quantity) is { } problem)
            {
                ErrorMessage = null;
                ModelState.AddModelError(nameof(Quantity), $"{problem}.");
            }

            return Page();
        }

        StatusMessage = $"Order {createResult.Value!.Id} created for {createResult.Value.ItemName}.";
        return RedirectToPage();
    }

    private async Task LoadDataAsync(CancellationToken cancellationToken)
    {
        string? normalizedCatalogCursor = string.IsNullOrWhiteSpace(CatalogCursor) ? null : CatalogCursor;
        CatalogCursor = normalizedCatalogCursor;

        Task<ApiCallResult<CatalogPageDto>> catalogTask = publicApiClient.GetCatalogPageAsync(
            SalesPublicApiClient.DefaultCatalogPageLimit,
            normalizedCatalogCursor,
            cancellationToken);
        Task<ApiCallResult<IReadOnlyList<OrderDto>>> ordersTask = authorizedApiClient.GetOrdersAsync(cancellationToken);

        await Task.WhenAll(catalogTask, ordersTask);

        ApiCallResult<CatalogPageDto> catalogResult = await catalogTask;
        ApiCallResult<IReadOnlyList<OrderDto>> ordersResult = await ordersTask;

        CatalogItems = catalogResult.Value?.Items ?? [];
        NextCatalogCursor = catalogResult.Value?.NextCursor;
        Orders = ordersResult.Value ?? [];
        ErrorMessage ??= ordersResult.ErrorMessage ?? catalogResult.ErrorMessage;

        bool hasCatalogItemError = ModelState.TryGetValue(nameof(SelectedCatalogItemId), out var catalogItemState)
            && catalogItemState.Errors.Count > 0;

        if (!hasCatalogItemError && SelectedCatalogItemId == Guid.Empty &&
            CatalogItems.FirstOrDefault(item => item.IsOrderable) is { } first)
            SelectedCatalogItemId = first.Id;
    }
}
