using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Customer;

public sealed class IndexModel(BuyerClient api) : PageModel
{
    public BuyerAccount? Account { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        Account = await api.SendAsync<BuyerAccount>(HttpContext, "account");
        return Account == null ? RedirectToPage("./SignIn") : Page();
    }

    public async Task<IActionResult> OnPostSignOutAsync()
    {
        Response.Cookies.Delete(BuyerClient.Cookie, new CookieOptions { Secure = true, Path = "/" });
        await api.SendAsync<object>(HttpContext, "sign-out", new { });
        return RedirectToPage("./SignIn");
    }
}
