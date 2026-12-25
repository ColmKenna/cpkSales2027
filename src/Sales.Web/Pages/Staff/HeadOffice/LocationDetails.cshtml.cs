using System.ComponentModel.DataAnnotations;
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

        return await FinishPostAsync(
            api.AddContactAsync(CustomerId, LocationId, Name!, cancellationToken),
            nameof(Name),
            "This customer already has a contact with this name. Link that person, or add something that " +
            "tells the two apart, such as “John Byrne (Arklow)”.",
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
            _ => RedirectToPage(new { CustomerId, LocationId }));
    }

    public async Task<IActionResult> OnPostReplaceMainAsync(CancellationToken cancellationToken)
    {
        if (NewMainId is not { } newMainId || ReplacesId is not { } replacesId)
            return BadRequest();

        return await FinishPostAsync(
            api.ReplaceMainContactAsync(CustomerId, LocationId, newMainId, replacesId, cancellationToken),
            contact => $"{contact.Name} is now the main contact.",
            _ => RedirectToPage(new { CustomerId, LocationId }),
            () => ErrorMessage = "Someone else has just changed the main contact, so nothing was replaced.",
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
