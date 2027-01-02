using System.Net;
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
    public bool RateLimited { get; private set; }
    public string? Problem { get; private set; }

    public void OnGet() => Checking = true;

    public async Task<IActionResult> OnPostAsync(int contactId, [FromForm] string? operation, [FromForm] string? password)
    {
        if (operation == "accept")
        {
            BuyerReply<InvitationStatus> accept = await api.AcceptInvitationAsync(
                HttpContext, new { contactId, Code, password });
            if (accept.Status == HttpStatusCode.OK)
                return RedirectToPage("./Index");
            if (accept.Status == HttpStatusCode.TooManyRequests)
                return TooManyRequestsPage();
            if (accept.Status == HttpStatusCode.BadRequest && accept.Value is { } status)
            {
                Expired = status.Expired;
                Requested = status.RenewalRequested;
                if (!Expired)
                    Problem = "Use 12 to 128 characters with at least one non-space character.";
                return Page();
            }
            Invalid = true;
            return Page();
        }

        BuyerReply<InvitationStatus> reply = await api.CallAsync<InvitationStatus>(
            HttpContext, operation == "renew" ? "invitation/renew" : "invitation/check", new { contactId, Code });
        if (reply.Status == HttpStatusCode.TooManyRequests)
            return TooManyRequestsPage();
        Invalid = reply.Value == null;
        Expired = reply.Value?.Expired == true;
        Requested = reply.Value?.RenewalRequested == true;
        return Page();
    }

    private PageResult TooManyRequestsPage()
    {
        RateLimited = true;
        PageResult page = Page();
        page.StatusCode = StatusCodes.Status429TooManyRequests;
        return page;
    }
}
