using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Sales.Web.Services;

namespace Sales.Web.Pages.Customer;

/// <summary>
///     Lists every order for the customer's locations, whoever placed it, with how much of it was sent. Orders for several
///     branches that were made together open as one, unless the list is for one location.
/// </summary>
public sealed class HistoryModel(BuyerClient api) : BuyerPageModel(api)
{
    /// <summary>Lists only the orders for this location.</summary>
    [BindProperty(SupportsGet = true)] public int? LocationId { get; set; }

    /// <summary>The order to continue after.</summary>
    [BindProperty(SupportsGet = true)] public int? After { get; set; }

    public BuyerLocation[] Locations { get; private set; } = [];

    public OrderHistory History { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync()
    {
        if (!ModelState.IsValid)
            return BadRequest();

        var accountTask = Api.SendAsync<BuyerAccount>(HttpContext, "account");
        var historyTask = Api.CallAsync<OrderHistory>(
            HttpContext, QueryHelpers.AddQueryString("orders", new Dictionary<string, string?>
            {
                ["locationId"] = LocationId?.ToString(), ["after"] = After?.ToString()
            }));
        await Task.WhenAll(accountTask, historyTask).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        HttpContext.RequestAborted.ThrowIfCancellationRequested();

        if (await accountTask is not { } account)
            return RedirectToPage("./SignIn");
        Locations = account.Locations;

        BuyerReply<OrderHistory> reply = await historyTask;
        if (reply.Value is not { } history)
            return reply.Status == HttpStatusCode.Unauthorized ? RedirectToPage("./SignIn") : NotFound();
        History = history;
        return Page();
    }
}
