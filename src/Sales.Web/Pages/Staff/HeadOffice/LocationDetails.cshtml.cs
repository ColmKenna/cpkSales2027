using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     A location's type, Location Profiles and Master Location, the defaults that follow, and its contacts. Replacing the main contact takes two steps: choosing the new one opens this
///     page with a question that names who would be replaced, and only the answer changes anything.
/// </summary>
public sealed class LocationDetailsModel(HeadOfficeCustomerClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int CustomerId { get; set; }

    [BindProperty(SupportsGet = true)] public int LocationId { get; set; }

    /// <summary>The SKU of the last Low Stock Threshold on the page before this one.</summary>
    [BindProperty(SupportsGet = true), StringLength(CatalogLimits.MaxSkuLength)]
    public string? After { get; set; }

    /// <summary>The contact chosen to become the main contact.</summary>
    [BindProperty(SupportsGet = true)] public int? NewMainId { get; set; }

    /// <summary>The main contact that the question named.</summary>
    [BindProperty] public int? ReplacesId { get; set; }

    [BindProperty] public int? ContactId { get; set; }

    // Not marked as required, because the page's other forms do not send it.
    [BindProperty, StringLength(CustomerDirectory.MaxNameLength)] public string? Name { get; set; }

    /// <summary>Also set by the page that changes the setup.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    public LocationDetailsDto Details { get; private set; } = null!;

    public LocationOverviewDto Overview { get; private set; } = null!;

    public ContactDto? MainContact => FindContact(Details.MainContactId);

    /// <summary>Who to ask about, or null when nobody was chosen or they are the main contact already.</summary>
    public ContactDto? NewMain => NewMainId == Details.MainContactId ? null : FindContact(NewMainId);

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        ModelState.IsValid ? LoadAsync(cancellationToken) : Task.FromResult<IActionResult>(BadRequest());

    public async Task<IActionResult> OnPostAddAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(Name))
            ModelState.AddModelError(nameof(Name), "Enter a name.");
        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        ApiCallResult<ContactDto> result = await ReadAccessAsync(
            api.AddContactAsync(CustomerId, LocationId, Name!, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(Name),
                "This customer already has a contact with this name. Link that person, or mark them active at one of " +
                "their locations if they are inactive. For someone else, add something that tells the two apart, " +
                "such as “John Byrne (Arklow)”.");
            return await LoadAsync(cancellationToken);
        }

        return Finish(result, contact => $"Added {contact.Name}.");
    }

    public async Task<IActionResult> OnPostLinkAsync(CancellationToken cancellationToken)
    {
        if (ContactId is not { } contactId)
        {
            ModelState.TryAddModelError(nameof(ContactId), "Choose a contact.");
            return await LoadAsync(cancellationToken);
        }

        ApiCallResult<ContactDto> result = await ReadAccessAsync(
            api.LinkContactAsync(CustomerId, LocationId, contactId, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ErrorMessage = "Someone else has just marked that contact inactive, so nobody was linked.";
            return await LoadAsync(cancellationToken);
        }

        return Finish(result, contact => $"Linked {contact.Name}.");
    }

    public Task<IActionResult> OnPostMarkInactiveAsync(CancellationToken cancellationToken) =>
        SetActiveAsync(false, cancellationToken);

    public Task<IActionResult> OnPostMarkActiveAsync(CancellationToken cancellationToken) =>
        SetActiveAsync(true, cancellationToken);

    public async Task<IActionResult> OnPostReplaceMainAsync(CancellationToken cancellationToken)
    {
        if (NewMainId is not { } newMainId || ReplacesId is not { } replacesId)
            return BadRequest();

        ApiCallResult<ContactDto> result = await ReadAccessAsync(
            api.ReplaceMainContactAsync(CustomerId, LocationId, newMainId, replacesId, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            IActionResult page = await LoadAsync(cancellationToken);
            ErrorMessage = Array.Exists(Details?.InactiveContacts ?? [], contact => contact.Id == newMainId)
                ? "Someone else has just marked that contact inactive, so nothing was replaced."
                : "Someone else has just changed the main contact, so nothing was replaced.";
            return page;
        }

        return Finish(result, contact => $"{contact.Name} is now the main contact.");
    }

    private async Task<IActionResult> SetActiveAsync(bool isActive, CancellationToken cancellationToken)
    {
        if (ContactId is not { } contactId)
            return BadRequest();

        ApiCallResult<ContactDto> result = await ReadAccessAsync(
            api.SetContactActiveAsync(CustomerId, LocationId, contactId, isActive, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ErrorMessage = "That person is the main contact of a location, so they stay active. " +
                "Choose another main contact there first.";
            return await LoadAsync(cancellationToken);
        }

        return Finish(result, contact => isActive
            ? $"{contact.Name} is active again at every location they are linked to."
            : $"{contact.Name} is now inactive at every location they are linked to.");
    }

    private IActionResult Finish(ApiCallResult<ContactDto> result, Func<ContactDto, string> describe)
    {
        if (result.Value is not { } contact)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = describe(contact);
        return RedirectToPage(new { CustomerId, LocationId });
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<LocationDetailsDto> result = await ReadAccessAsync(
            api.GetLocationAsync(CustomerId, LocationId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        ApiCallResult<LocationOverviewDto> overview = await ReadAccessAsync(
            api.GetLocationOverviewAsync(CustomerId, LocationId, After, cancellationToken));
        if (overview.Value is null)
            return StaffAccessFilter.Failure(overview.StatusCode);

        Details = result.Value;
        Overview = overview.Value;
        return Page();
    }

    private ContactDto? FindContact(int? id) => Array.Find(Details.Contacts, contact => contact.Id == id);
}
