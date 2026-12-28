using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Customer;

public sealed class IndexModel(BuyerClient api) : BuyerPageModel(api)
{
    public BuyerAccount? Account { get; private set; }

    [BindProperty(SupportsGet = true)] public string? Search { get; set; }
    [BindProperty(SupportsGet = true)] public int? CategoryId { get; set; }
    [BindProperty(SupportsGet = true)] public bool All { get; set; }
    [BindProperty(SupportsGet = true)] public bool Browse { get; set; }
    [BindProperty(SupportsGet = true)] public int Number { get; set; } = 1;
    public BuyerCatalogue? Catalogue { get; private set; }

    /// <summary>What is on the order for the selected location already.</summary>
    public BuyerOrder? Order { get; private set; }

    public BuyerLocation? Selected { get; private set; }

    /// <summary>The orders that are not processed yet: those for the selected location, or all of them without one.</summary>
    public WaitingOrder[] Waiting { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(int? locationId)
    {
        Account = await Api.SendAsync<BuyerAccount>(HttpContext, "account");
        if (Account == null)
            return RedirectToPage("./SignIn");
        if (!ModelState.IsValid)
            return BadRequest();
        Selected = locationId == null && Account.Locations.Length == 1
            ? Account.Locations[0] : Account.Locations.SingleOrDefault(l => l.Id == locationId);
        if (locationId != null && Selected == null)
            return NotFound();
        if (Selected == null)
        {
            Waiting = await Api.SendAsync<WaitingOrder[]>(HttpContext, "orders/waiting") ?? [];
            return Page();
        }

        if (Search?.Length > 120 || Number is < 1 or > 100000)
            return BadRequest();
        string path = Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(
            $"locations/{Selected.Id}/products", new Dictionary<string, string?>
            {
                ["search"] = Search, ["categoryId"] = CategoryId?.ToString(),
                ["all"] = All.ToString(), ["browse"] = Browse.ToString(), ["page"] = Number.ToString()
            });

        var pending = Api.SendAsync<WaitingOrder[]>(HttpContext, "orders/waiting");
        var catalogue = Api.SendAsync<BuyerCatalogue>(HttpContext, path);
        var order = Api.SendAsync<BuyerOrder>(HttpContext, $"locations/{Selected.Id}/order");
        await Task.WhenAll(pending, catalogue, order);

        Waiting = [.. (await pending ?? []).Where(item => item.LocationId == Selected.Id)];
        Catalogue = await catalogue;
        Order = await order;
        return Catalogue == null || Order == null ? NotFound() : Page();
    }

    public async Task<IActionResult> OnPostSetAsync(int locationId, Guid productId, string? quantity, string? unit) =>
        await SetLineAsync(locationId, productId, quantity, unit) ??
        RedirectToPage(null, null, new { locationId, Search, CategoryId, All, Browse, Number }, $"product-{productId}");

    public async Task<IActionResult> OnPostSignOutAsync()
    {
        Response.Cookies.Delete(BuyerClient.Cookie, new CookieOptions { Secure = true, Path = "/" });
        await Api.SendAsync<object>(HttpContext, "sign-out", new { });
        return RedirectToPage("./SignIn");
    }
}
