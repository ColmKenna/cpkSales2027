using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Customer;

public sealed class OrderModel(BuyerClient api) : BuyerPageModel(api)
{
    /// <summary>A line as the page showed it.</summary>
    public sealed record SeenLine(Guid ProductId, string? Quantity, string? UnitPrice);

    /// <summary>An offer as the page showed it.</summary>
    public sealed record SeenOffer(int PromotionId, string? Quantity, string? Discount);

    [BindProperty(SupportsGet = true)] public int LocationId { get; set; }

    public BuyerLocation Location { get; private set; } = null!;
    public BuyerOrder Order { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync()
    {
        var accountTask = Api.SendAsync<BuyerAccount>(HttpContext, "account");
        var orderTask = Api.SendAsync<BuyerOrder>(HttpContext, $"locations/{LocationId}/order");
        await Task.WhenAll(accountTask, orderTask).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        HttpContext.RequestAborted.ThrowIfCancellationRequested();

        // Only surface a failed order read if the buyer can see this location.
        if (await accountTask is not { } account)
            return RedirectToPage("./SignIn");
        if (Array.Find(account.Locations, location => location.Id == LocationId) is not { } place ||
            await orderTask is not { } order)
            return NotFound();
        (Location, Order) = (place, order);
        return Page();
    }

    public async Task<IActionResult> OnPostSetAsync(Guid productId, string? quantity, string? unit) =>
        await SetLineAsync(LocationId, productId, quantity, unit) ?? Again();

    public async Task<IActionResult> OnPostRemoveAsync(Guid productId) =>
        await RemoveLineAsync(LocationId, productId) ?? Again();

    public async Task<IActionResult> OnPostPlaceAsync(int orderId, SeenLine[] lines, SeenOffer[] offers)
    {
        ReviewedLineDto[] reviewed =
        [
            .. lines.Select(line => (line.ProductId, Quantity: Units.Read(line.Quantity), Price: ReadAmount(line.UnitPrice)))
                .Where(line => line is { Quantity: not null, Price: not null })
                .Select(line => new ReviewedLineDto(line.ProductId, line.Quantity!.Value, line.Price!.Value))
        ];
        ReviewedOfferDto[] reviewedOffers =
        [
            .. offers.Select(offer => (offer.PromotionId, Quantity: Units.Read(offer.Quantity), Discount: ReadAmount(offer.Discount)))
                .Where(offer => offer is { Quantity: not null, Discount: not null })
                .Select(offer => new ReviewedOfferDto(offer.PromotionId, offer.Quantity!.Value, offer.Discount!.Value))
        ];
        if (reviewed.Length == 0 || reviewed.Length != lines.Length || reviewedOffers.Length != offers.Length)
            return BadRequest();

        BuyerReply<PlacedOrder> reply = await Api.CallAsync<PlacedOrder>(
            HttpContext, $"locations/{LocationId}/order/{orderId}/placement", new { lines = reviewed, offers = reviewedOffers });
        if (reply.Value is not { } placed)
            return Refuse(reply.Status, "Your order was not placed.") ?? Again();
        return RedirectToPage("./PlacedOrder", new { orderId = placed.Id, isNew = true });
    }

    private RedirectToPageResult Again() => RedirectToPage(new { LocationId });

    private static decimal? ReadAmount(string? text) =>
        decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal amount) ? amount : null;
}
