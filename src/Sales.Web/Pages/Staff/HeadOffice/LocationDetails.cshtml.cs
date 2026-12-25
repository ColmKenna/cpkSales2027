using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     A location's type, Location Profiles and Master Location, the defaults that follow, and its contacts. Replacing
///     the main contact or marking them inactive takes two steps: choosing it opens this page with a question that
///     names who is affected, and only the answer changes anything.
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

    /// <summary>The main contact to ask about marking inactive.</summary>
    [BindProperty(SupportsGet = true)] public int? RetireId { get; set; }

    /// <summary>The main contact that the question named.</summary>
    [BindProperty] public int? ReplacesId { get; set; }

    [BindProperty] public int? ContactId { get; set; }

    // Not marked as required, because the page's other forms do not send it.
    [BindProperty, StringLength(CustomerDirectory.MaxNameLength)] public string? Name { get; set; }

    public string? ErrorMessage { get; private set; }

    public LocationDetailsDto Details { get; private set; } = null!;

    public LocationOverviewDto Overview { get; private set; } = null!;

    public ContactDto? MainContact => FindContact(Details.MainContactId) ?? InactiveMain;

    /// <summary>The main contact while they are inactive, so that the location needs a replacement.</summary>
    public ContactDto? InactiveMain =>
        Array.Find(Details.InactiveContacts, contact => contact.Id == Details.MainContactId);

    /// <summary>
    ///     Who to ask about marking inactive, or null when nobody was chosen or they are not the active main contact.
    /// </summary>
    public ContactDto? Retiring => RetireId == Details.MainContactId ? FindContact(RetireId) : null;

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

        return await FinishPostAsync(
            api.AddContactAsync(CustomerId, LocationId, Name!, cancellationToken),
            nameof(Name),
            "This customer already has a contact with this name. Link that person, or mark them active at one of " +
            "their locations if they are inactive. For someone else, add something that tells the two apart, " +
            "such as “John Byrne (Arklow)”.",
            contact => $"Added {contact.Name}.",
            _ => RedirectToPage(new { CustomerId, LocationId }),
            cancellationToken);
    }

    public async Task<IActionResult> OnPostLinkAsync(CancellationToken cancellationToken)
    {
        if (ContactId is not { } contactId)
        {
            ModelState.TryAddModelError(nameof(ContactId), "Choose a contact.");
            return await LoadAsync(cancellationToken);
        }

        return await FinishPostAsync(
            api.LinkContactAsync(CustomerId, LocationId, contactId, cancellationToken),
            contact => $"Linked {contact.Name}.",
            _ => RedirectToPage(new { CustomerId, LocationId }),
            () => ErrorMessage = "Someone else has just marked that contact inactive, so nobody was linked.",
            cancellationToken);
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

        if (result.Value is not { } contact)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"{contact.Name} is now the main contact.";
        return RedirectToPage(new { CustomerId, LocationId });
    }

    private async Task<IActionResult> SetActiveAsync(bool isActive, CancellationToken cancellationToken)
    {
        // An unreadable new main contact must not count as none.
        if (ContactId is not { } contactId || !ModelState.IsValid)
            return BadRequest();

        return await FinishPostAsync(
            api.SetContactActiveAsync(
                CustomerId, LocationId, contactId, isActive, isActive ? null : NewMainId, cancellationToken),
            change => isActive
                ? $"{change.Contact.Name} is active again at every location they are linked to."
                : change.InactiveText,
            _ => RedirectToPage(new { CustomerId, LocationId }),
            () =>
            {
                // Whoever they chose was for the old question, so the page does not ask about them again.
                NewMainId = null;
                ErrorMessage = "Someone else has just changed the main contact or marked the new one inactive, so " +
                    "nothing was saved. Check the contacts here and try again.";
            },
            cancellationToken);
    }

    private protected override async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        (LocationDetailsDto? details, IActionResult? failure) = await ReadOrFailAsync(
            api.GetLocationAsync(CustomerId, LocationId, cancellationToken));
        if (failure is not null)
            return failure;

        Details = details!;
        return await LoadPageAsync(
            api.GetLocationOverviewAsync(CustomerId, LocationId, After, cancellationToken),
            overview => Overview = overview);
    }

    private ContactDto? FindContact(int? id) => Array.Find(Details.Contacts, contact => contact.Id == id);
}
