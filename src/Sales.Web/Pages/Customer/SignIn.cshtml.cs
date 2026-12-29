using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Sales.Web.Services;

namespace Sales.Web.Pages.Customer;

[EnableRateLimiting("customer-login")]
public sealed class SignInModel(BuyerClient api) : PageModel
{
    public bool Failed { get; private set; }
    public bool RateLimited { get; private set; }

    public async Task<IActionResult> OnPostAsync([FromForm] int contactId, [FromForm] string? password)
    {
        HttpStatusCode status = await api.StartAsync(HttpContext, "sign-in", new { contactId, password });
        if (status == HttpStatusCode.OK)
            return RedirectToPage("./Index");
        if (status == HttpStatusCode.TooManyRequests)
        {
            RateLimited = true;
            PageResult page = Page();
            page.StatusCode = StatusCodes.Status429TooManyRequests;
            return page;
        }
        Failed = true;
        return Page();
    }
}
