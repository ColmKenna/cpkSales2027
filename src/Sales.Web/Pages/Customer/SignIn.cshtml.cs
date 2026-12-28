using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Sales.Web.Services;

namespace Sales.Web.Pages.Customer;

[EnableRateLimiting("customer-login")]
public sealed class SignInModel(BuyerClient api) : PageModel
{
    public bool Failed { get; private set; }

    public async Task<IActionResult> OnPostAsync([FromForm] int contactId, [FromForm] string? password)
    {
        if (await api.StartAsync(HttpContext, "sign-in", new { contactId, password }))
            return RedirectToPage("./Index");
        Failed = true;
        return Page();
    }
}
