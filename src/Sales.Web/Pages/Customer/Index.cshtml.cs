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
    public BuyerChain? Chain { get; private set; }
    [BindProperty(SupportsGet = true)] public int[] Branches { get; set; } = [];

    public async Task<IActionResult> OnGetAsync(int? locationId, int? chainId)
    {
        Account = await Api.SendAsync<BuyerAccount>(HttpContext, "account");
        if (Account == null)
            return RedirectToPage("./SignIn");
        if (!ModelState.IsValid || locationId != null && chainId != null)
            return BadRequest();
        if (chainId != null)
        {
            Chain = Account.Chains.SingleOrDefault(c => c.Id == chainId);
            if (Chain == null || Branches.Any(id => !Account.Locations.Any(l => l.Id == id && l.ChainId == chainId)))
                return NotFound();
            Branches = Branches.Distinct().ToArray();
        }
        else
        {
            if (Branches.Length != 0)
                return BadRequest();
            Selected = locationId == null && Account.Locations.Length == 1
                ? Account.Locations[0] : Account.Locations.SingleOrDefault(l => l.Id == locationId);
            if (locationId != null && Selected == null)
                return NotFound();
            if (Selected != null)
            {
                if (Search?.Length > 120 || Number is < 1 or > 100000)
                    return BadRequest();
                string path = Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(
                    $"locations/{Selected.Id}/products", new Dictionary<string, string?>
                    {
                        ["search"] = Search, ["categoryId"] = CategoryId?.ToString(),
                        ["all"] = All.ToString(), ["browse"] = Browse.ToString(), ["page"] = Number.ToString()
                    });
                Catalogue = await Api.SendAsync<BuyerCatalogue>(HttpContext, path);
                Order = await Api.SendAsync<BuyerOrder>(HttpContext, $"locations/{Selected.Id}/order");
                if (Catalogue == null || Order == null)
                    return NotFound();
            }
        }
        return Page();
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
