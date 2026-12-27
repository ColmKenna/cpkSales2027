using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Customer;

/// <summary>What the customer's pages share that change the order in progress.</summary>
public abstract class BuyerPageModel(BuyerClient api) : PageModel
{
    [TempData] public string? StatusMessage { get; set; }
    [TempData] public string? ErrorMessage { get; set; }

    private protected BuyerClient Api => api;

    /// <summary>
    ///     Puts a product on the order, or changes how much of it is there. It leaves a message for the page that opens next,
    ///     and returns where to go when that is not back to the page.
    /// </summary>
    private protected async Task<IActionResult?> SetLineAsync(int locationId, Guid productId, string? quantity, string? unit)
    {
        if (Units.Read(quantity) is not { } amount)
        {
            ErrorMessage = "Nothing was changed. Enter a number for the quantity.";
            return null;
        }

        BuyerReply<ChangedOrderDto> reply = await api.CallAsync<ChangedOrderDto>(
            HttpContext, $"locations/{locationId}/order/lines/{productId}", new { quantity = amount, unit = unit ?? Units.Each });
        return Report(reply, "Your order was updated.");
    }

    private protected async Task<IActionResult?> RemoveLineAsync(int locationId, Guid productId) => Report(
        await api.CallAsync<ChangedOrderDto>(
            HttpContext, $"locations/{locationId}/order/lines/{productId}/removal", new { }),
        "The product was removed from your order.");

    private protected IActionResult? Report(BuyerReply<ChangedOrderDto> reply, string done)
    {
        if (reply.Value is { } changed)
        {
            StatusMessage = string.Join(" ", (changed.LostOffers ?? []).Select(offer => offer.LostText).Prepend(done));
            return null;
        }

        return Refuse(reply.Status, "Nothing was changed.");
    }

    /// <summary>Says why a change was refused.</summary>
    private protected IActionResult? Refuse(HttpStatusCode status, string outcome)
    {
        if (status == HttpStatusCode.Unauthorized)
            return RedirectToPage("./SignIn");
        if (status == HttpStatusCode.NotFound)
            return NotFound();
        ErrorMessage = $"{outcome} " + status switch
        {
            HttpStatusCode.BadRequest =>
                $"Check the quantity, which can be up to {CallLimits.MaxOrderQuantity}. An order can have up to {CallLimits.MaxOrderLines} products.",
            HttpStatusCode.UnprocessableEntity => "A product can't be ordered now. Its details are up to date below.",
            HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict =>
                "The order, a price or an offer changed after you opened the page. Check it as it is now, then try again.",
            _ => "Something went wrong. Please try again."
        };
        return null;
    }
}
