using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Sales.Web.Services;

namespace Sales.Web.Pages.Customer;

/// <summary>
///     Shows an order for one of the customer's locations with what was sent of it and how to reach us, and confirms it right
///     after they placed it. Until its cut-off they can change or cancel their own order here, as far as that is allowed.
/// </summary>
public sealed class PlacedOrderModel(BuyerClient api) : BuyerPageModel(api)
{
    [BindProperty(SupportsGet = true)] public int OrderId { get; set; }

    /// <summary>Whether the customer comes from placing it.</summary>
    [BindProperty(SupportsGet = true)] public bool IsNew { get; set; }

    /// <summary>Whether the customer is asked to confirm that the order should be cancelled.</summary>
    [BindProperty(SupportsGet = true)] public bool Confirm { get; set; }

    /// <summary>What to look for to add to the order.</summary>
    [BindProperty(SupportsGet = true)] public string? Search { get; set; }

    public BuyerPlacedOrder Placed { get; private set; } = null!;

    /// <summary>What was found that can be added. Null without a search.</summary>
    public BuyerProduct[]? Found { get; private set; }

    /// <summary>Whether more was found than the page shows.</summary>
    public bool HasMore { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!ModelState.IsValid || Search?.Length > CatalogLimits.MaxNameLength)
            return BadRequest();
        BuyerReply<BuyerPlacedOrder> reply = await Api.CallAsync<BuyerPlacedOrder>(HttpContext, $"orders/{OrderId}");
        if (reply.Value is not { } placed)
            return reply.Status == HttpStatusCode.Unauthorized ? RedirectToPage("./SignIn") : NotFound();
        Placed = placed;
        if (!placed.CanChange || string.IsNullOrWhiteSpace(Search))
            return Page();

        if (await Api.SendAsync<BuyerCatalogue>(HttpContext, QueryHelpers.AddQueryString(
                $"locations/{placed.LocationId}/products", "search", Search)) is not { } catalogue)
            return NotFound();
        Found =
        [
            .. catalogue.Items.Select(match => match.Product)
                .Where(product => product.IsOrderable && placed.Order.Find(product.Id) is null)
        ];
        HasMore = catalogue.More;
        return Page();
    }

    /// <summary>Changes how much of a product is ordered, or adds one at the prices that the page showed.</summary>
    public async Task<IActionResult> OnPostSetAsync(Guid productId, string? quantity, string? unit, string? seen)
    {
        if (Units.Read(quantity) is not { } amount)
        {
            ErrorMessage = "Nothing was changed. Enter a number for the quantity.";
            return Again();
        }

        return Finish(
            await Api.CallAsync<ChangedOrderDto>(HttpContext, $"orders/{OrderId}/lines/{productId}",
                new { quantity = amount, unit = unit ?? Units.Each, seen = SeenPrices.Read(seen) }),
            "Your order was updated.");
    }

    public async Task<IActionResult> OnPostRemoveAsync(Guid productId) => Finish(
        await Api.CallAsync<ChangedOrderDto>(HttpContext, $"orders/{OrderId}/lines/{productId}/removal", new { }),
        "The product was removed from your order.");

    /// <summary>Cancels the order. Sending it twice is safe.</summary>
    public async Task<IActionResult> OnPostCancelAsync() => Finish(
        await Api.CallAsync<ChangedOrderDto>(HttpContext, $"orders/{OrderId}/cancellation", new { }),
        "Your order was cancelled.");

    private IActionResult Finish(BuyerReply<ChangedOrderDto> reply, string done)
    {
        ErrorMessage = reply.Status switch
        {
            HttpStatusCode.Conflict => "Nothing was changed, because this order can't be changed online any more.",
            HttpStatusCode.BadRequest =>
                $"Nothing was changed. Check the quantity, which can be up to {CallLimits.MaxOrderQuantity}. An order needs at least 1 product and can have up to {CallLimits.MaxOrderLines}.",
            _ => null
        };
        return ErrorMessage is null ? Report(reply, done) ?? Again() : Again();
    }

    private RedirectToPageResult Again() => RedirectToPage(new { OrderId });
}
