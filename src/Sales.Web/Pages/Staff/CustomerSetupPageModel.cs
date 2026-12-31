using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff;

public abstract class CustomerSetupPageModel(CustomerAccessClient api, bool manager) : StaffDataPageModel
{
    public OrderingContact[] Contacts { get; private set; } = [];
    public bool Manager => manager;
    public string? Problem { get; private set; }

    /// <summary>The contact whose email address the problem is about.</summary>
    public int? ProblemContactId { get; private set; }

    public async Task<IActionResult> OnGetAsync(int locationId, CancellationToken token)
    {
        var result = await ReadAccessAsync(api.ContactsAsync(manager, locationId, token));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);
        Contacts = result.Value;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int locationId, [FromForm] int contactId, [FromForm] string? email,
        CancellationToken token)
    {
        var result = await ReadAccessAsync(api.SetupAsync(manager, locationId, contactId, email, token));
        if (result.Value is not null)
        {
            StatusMessage = manager ? "Invitation sent." : "Request sent for approval.";
            return RedirectToPage(new { locationId });
        }
        Problem = result.StatusCode switch
        {
            HttpStatusCode.Conflict => "This contact already has a request or account.",
            HttpStatusCode.BadRequest => "Enter one valid email address.",
            HttpStatusCode.ServiceUnavailable => "Email delivery failed. Check the address and try again.",
            _ => null
        };
        ProblemContactId = contactId;
        return Problem == null ? StaffAccessFilter.Failure(result.StatusCode) : await OnGetAsync(locationId, token);
    }
}
