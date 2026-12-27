using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Customer;

public sealed class IndexModel(BuyerClient api) : PageModel
{
    public BuyerAccount? Account { get; private set; }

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
