using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Customer;

/// <summary>
///     Shows what an earlier order would be today, and puts all of it or what the customer ticks on their order in progress.
///     They still place that themselves.
/// </summary>
public sealed class RepeatModel(BuyerClient api) : BuyerPageModel(api)
{
    /// <summary>A product as the page showed it.</summary>
    public sealed record ShownLine(Guid ProductId, string? Quantity, string? Unit, bool IsTicked);

    [BindProperty(SupportsGet = true)] public int OrderId { get; set; }

    public RepeatOrder Earlier { get; private set; } = null!;

    /// <summary>The order in progress for the same location.</summary>
    public BuyerOrder Order { get; private set; } = null!;

    /// <summary>What can go on the order in progress as it was ordered then.</summary>
    public RepeatLine[] Ready { get; private set; } = [];

    /// <summary>What is on the order in progress already, and keeps its quantity there.</summary>
    public RepeatLine[] OnOrder { get; private set; } = [];

    /// <summary>What can't be ordered as it was then.</summary>
    public RepeatLine[] Changed { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        BuyerReply<RepeatOrder> reply = await Api.CallAsync<RepeatOrder>(HttpContext, $"orders/{OrderId}/repeat");
        if (reply.Value is not { } earlier)
            return reply.Status == HttpStatusCode.Unauthorized ? RedirectToPage("./SignIn") : NotFound();
        if (await Api.SendAsync<BuyerOrder>(HttpContext, $"locations/{earlier.LocationId}/order") is not { } order)
            return NotFound();
        (Earlier, Order) = (earlier, order);
        OnOrder = [.. earlier.Lines.Where(line => order.Find(line.ProductId) is not null)];
        Ready = [.. earlier.Lines.Except(OnOrder).Where(line => line.UnitPrice is not null)];
        Changed = [.. earlier.Lines.Except(OnOrder).Where(line => line.UnitPrice is null)];
        return Page();
    }

    /// <summary>Puts products on the order in progress. Sending it twice is safe.</summary>
    /// <param name="all">Whether to add every product that the page showed, whatever is ticked.</param>
    public async Task<IActionResult> OnPostAddAsync(int locationId, ShownLine[] lines, bool all)
    {
        ShownLine[] chosen = [.. lines.Where(line => all || line.IsTicked)];
        if (chosen.Length == 0)
        {
            ModelState.AddModelError(nameof(lines), "Nothing was added. Tick the products that you want to order again.");
            return await OnGetAsync();
        }

        var added = chosen.Select(line => new { line.ProductId, Quantity = Units.Read(line.Quantity), Unit = line.Unit ?? Units.Each })
            .ToArray();
        if (added.Any(line => line.Quantity is null))
            return BadRequest();
        BuyerReply<ChangedOrderDto> reply = await Api.CallAsync<ChangedOrderDto>(
            HttpContext, $"locations/{locationId}/order/lines", new { lines = added });
        if (reply.Value is null)
            return Refuse(reply.Status, "Nothing was added.") ?? Again();
        StatusMessage = $"{(added.Length == 1 ? "1 product" : $"{added.Length} products")} from order number {OrderId} " +
            $"{(added.Length == 1 ? "is" : "are")} on your order now, at today's prices. Nothing is ordered until you place it.";
        return RedirectToPage("./Order", new { locationId });
    }

    /// <summary>Puts one product on the order in progress in a new quantity, such as a Replacement.</summary>
    public async Task<IActionResult> OnPostSetAsync(int locationId, Guid productId, string? quantity, string? unit) =>
        await SetLineAsync(locationId, productId, quantity, unit) ?? Again();

    private RedirectToPageResult Again() => RedirectToPage(new { OrderId });
}
