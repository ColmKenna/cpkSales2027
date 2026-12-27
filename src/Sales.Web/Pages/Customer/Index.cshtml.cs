using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Customer;

public sealed class IndexModel(BuyerClient api) : PageModel
{
    public BuyerAccount? Account { get; private set; }

    [BindProperty(SupportsGet = true)] public string? Search { get; set; }
    [BindProperty(SupportsGet = true)] public int? CategoryId { get; set; }
    [BindProperty(SupportsGet = true)] public bool All { get; set; }
    [BindProperty(SupportsGet = true)] public bool Browse { get; set; }
    [BindProperty(SupportsGet = true)] public int Number { get; set; } = 1;
    public BuyerCatalogue? Catalogue { get; private set; }

    public BuyerLocation? Selected { get; private set; }
    public BuyerChain? Chain { get; private set; }
    [BindProperty(SupportsGet = true)] public int[] Branches { get; set; } = [];

    public async Task<IActionResult> OnGetAsync(int? locationId, int? chainId)
    {
        Account = await api.SendAsync<BuyerAccount>(HttpContext, "account");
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
                Catalogue = await api.SendAsync<BuyerCatalogue>(HttpContext, path);
                if (Catalogue == null)
                    return NotFound();
            }
        }
        return Page();
    }

    public async Task<IActionResult> OnPostSignOutAsync()
    {
        Response.Cookies.Delete(BuyerClient.Cookie, new CookieOptions { Secure = true, Path = "/" });
        await api.SendAsync<object>(HttpContext, "sign-out", new { });
        return RedirectToPage("./SignIn");
    }
}
