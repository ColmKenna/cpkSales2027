using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Sales.Web.Services;

namespace Sales.Web.Pages.Customer;

[EnableRateLimiting("customer-login")]
public sealed class InvitationModel(BuyerClient api) : PageModel
{
    [BindProperty] public string? Code { get; set; }
    public bool Checking { get; private set; }
    public bool Expired { get; private set; }
    public bool Requested { get; private set; }
    public bool Invalid { get; private set; }
    public string? Problem { get; private set; }

    public void OnGet() => Checking = true;

    public async Task<IActionResult> OnPostAsync(int contactId, [FromForm] string? operation, [FromForm] string? password)
    {
        var input = new { contactId, Code };
        if (operation == "accept" &&
            await api.StartAsync(HttpContext, "invitation/accept", new { contactId, Code, password }))
            return RedirectToPage("./Index");

        var status = await api.SendAsync<InvitationStatus>(HttpContext,
            operation == "renew" ? "invitation/renew" : "invitation/check", input);
        Invalid = status == null;
        Expired = status?.Expired == true;
        Requested = status?.RenewalRequested == true;
        if (!Invalid && !Expired && operation == "accept")
            Problem = "Use 12 to 128 characters with at least one non-space character.";
        return Page();
    }
}
