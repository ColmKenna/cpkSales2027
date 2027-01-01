using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     A location's type, Location Profiles and Master Location, the defaults that follow, its own Low Stock
///     Thresholds, which each have a page, whether it is closed
///     for a while or for good, and its contacts. Replacing the main contact or marking them inactive takes two steps: choosing it opens this page
///     with a question that names who is affected, and only the answer changes anything.
/// </summary>
public sealed class LocationDetailsModel(HeadOfficeCustomerClient api, HeadOfficeCatalogClient catalog) : ClosurePageModel
{
    private ClosureStateDto? _closure;

    [BindProperty(SupportsGet = true)] public int CustomerId { get; set; }

    [BindProperty(SupportsGet = true)] public int LocationId { get; set; }

    /// <summary>The SKU of the last Low Stock Threshold on the page before this one.</summary>
    [BindProperty(SupportsGet = true), StringLength(CatalogLimits.MaxSkuLength)]
    public string? After { get; set; }

    /// <summary>Words that the names and codes of the products to set a threshold for contain.</summary>
    [BindProperty(SupportsGet = true), StringLength(CatalogLimits.MaxNameLength)]
    public string? Find { get; set; }

    /// <summary>The contact chosen to become the main contact.</summary>
    [BindProperty(SupportsGet = true)] public int? NewMainId { get; set; }

    /// <summary>The main contact to ask about marking inactive.</summary>
    [BindProperty(SupportsGet = true)] public int? RetireId { get; set; }

    /// <summary>The active contact whose Contact Type to choose.</summary>
    [BindProperty(SupportsGet = true)] public int? TypingId { get; set; }

    /// <summary>Whether to ask about closing the location for good.</summary>
    [BindProperty(SupportsGet = true)] public bool Closing { get; set; }

    /// <summary>The Contact Type chosen for a new or an existing contact. Null means none.</summary>
    [BindProperty] public int? TypeId { get; set; }

    /// <summary>The main contact that the question named.</summary>
    [BindProperty] public int? ReplacesId { get; set; }

    [BindProperty] public int? ContactId { get; set; }

    // Not marked as required, because the page's other forms do not send it.
    [BindProperty, StringLength(CustomerDirectory.MaxNameLength)] public string? Name { get; set; }

    [BindProperty, StringLength(CustomerDirectory.MaxAddressLength, ErrorMessage = "Use at most {1} characters.")]
    public string? Address { get; set => field = CustomerDirectory.CleanAddress(value); }

    public string? ErrorMessage { get; private set; }

    public LocationDetailsDto Details { get; private set; } = null!;

    public LocationOverviewDto Overview { get; private set; } = null!;

    public ProductMatchesDto? Found { get; private set; }

    public override ClosureStateDto? Closure => _closure;

    public PermanentClosureDto PermanentClosure { get; private set; } = null!;

    private protected override bool IsClosedForGood => PermanentClosure.ClosedAt is not null;

    private protected override object LocationRoute => new { CustomerId, LocationId };

    public ContactDto? MainContact => FindContact(Details.MainContactId) ?? InactiveMain;

    /// <summary>The main contact while they are inactive, so that the location needs a replacement.</summary>
    public ContactDto? InactiveMain =>
        Array.Find(Details.InactiveContacts, contact => contact.Id == Details.MainContactId);

    /// <summary>
    ///     Who to ask about marking inactive, or null when nobody was chosen or they are not the active main contact.
    /// </summary>
    public ContactDto? Retiring => RetireId == Details.MainContactId ? FindContact(RetireId) : null;

    /// <summary>Who to choose a Contact Type for, or null when nobody was chosen.</summary>
    public ContactDto? Typing => FindContact(TypingId);

    /// <summary>Who to ask about, or null when nobody was chosen or they are the main contact already.</summary>
    public ContactDto? NewMain => NewMainId == Details.MainContactId ? null : FindContact(NewMainId);

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        ModelState.IsValid ? LoadAsync(cancellationToken) : Task.FromResult<IActionResult>(BadRequest());

    public Task<IActionResult> OnPostSetAddressAsync(string? replacesAddress, CancellationToken cancellationToken)
    {
        if (!ModelState.ContainsKey(nameof(Address)))
            return Task.FromResult<IActionResult>(BadRequest());
        if (!ModelState.IsValid)
            return LoadAsync(cancellationToken);

        return FinishPostAsync(
            api.SetLocationAddressAsync(CustomerId, LocationId, Address, replacesAddress, cancellationToken),
            nameof(Address),
            "Someone else changed the address. Check the current address above before saving again.",
            saved => saved.Address is null ? "Address removed." : "Address saved.",
            _ => RedirectToPage(new { CustomerId, LocationId }),
            cancellationToken);
    }

    public async Task<IActionResult> OnPostAddAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(Name))
            ModelState.AddModelError(nameof(Name), "Enter a name.");
        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        ApiCallResult<ContactDto> result = await ReadAccessAsync(
            api.AddContactAsync(CustomerId, LocationId, Name!, TypeId, cancellationToken));
        if (result.StatusCode == HttpStatusCode.BadRequest && TypeId is not null)
        {
            ModelState.AddModelError(nameof(TypeId), "This Contact Type was archived or deleted. Choose another.");
            return await LoadAsync(cancellationToken);
        }

        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(Name),
                "This customer already has a contact with this name. Link that person, or mark them active at one of " +
                "their locations if they are inactive. For someone else, add something that tells the two apart, " +
                "such as “John Byrne (Arklow)”.");
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is not { } contact)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Added {contact.Name}.";
        return RedirectToPage(new { CustomerId, LocationId });
    }

    public async Task<IActionResult> OnPostSetTypeAsync(CancellationToken cancellationToken)
    {
        // An unreadable type must not pass for none, which would remove what is saved.
        if (ContactId is not { } contactId || !ModelState.IsValid)
            return BadRequest();

        return await FinishPostAsync(
            api.SetContactTypeAsync(CustomerId, LocationId, contactId, TypeId, cancellationToken),
            contact => contact.Type is null
                ? $"{contact.Name} has no Contact Type now."
                : $"{contact.Name} now has the Contact Type {contact.Type.Name} at every location they are linked to.",
            _ => RedirectToPage(new { CustomerId, LocationId }),
            () =>
            {
                ErrorMessage = "Someone else has just archived or deleted that Contact Type, so nothing was saved. " +
                    "Choose another.";
                TypingId = contactId;

                // The question shows what is saved, and the form for a new contact starts empty again.
                ModelState.Remove(nameof(TypeId));
                TypeId = null;
            },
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

    /// <summary>Closes the location for good. Sending it twice is safe.</summary>
    public Task<IActionResult> OnPostCloseLocationAsync(CancellationToken cancellationToken) =>
        SetPermanentlyClosedAsync(true, cancellationToken);

    /// <summary>Makes a location that was closed for good active again. Sending it twice is safe.</summary>
    public Task<IActionResult> OnPostReopenLocationAsync(CancellationToken cancellationToken) =>
        SetPermanentlyClosedAsync(false, cancellationToken);

    private Task<IActionResult> SetPermanentlyClosedAsync(bool isClosed, CancellationToken cancellationToken) =>
        FinishPostAsync(
            api.SetPermanentlyClosedAsync(CustomerId, LocationId, isClosed, cancellationToken),
            _ => isClosed
                ? "The location is closed for good."
                : "The location is active again. Reps can record Calls and take Orders there.",
            _ => RedirectToPage(new { CustomerId, LocationId }),
            cancellationToken: cancellationToken);

    private protected override Task<ApiCallResult<SavedClosureDto>> SetClosureAsync(
        ClosedDaysDto? days, ClosedDaysDto? replaces, CancellationToken cancellationToken) =>
        api.SetClosureAsync(CustomerId, LocationId, days, replaces, cancellationToken);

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
        Task<ApiCallResult<LocationDetailsDto>> detailsTask = api.GetLocationAsync(CustomerId, LocationId, cancellationToken);
        Task<ApiCallResult<LocationOverviewDto>> overviewTask =
            api.GetLocationOverviewAsync(CustomerId, LocationId, After, cancellationToken);
        Task<ApiCallResult<ClosureStateDto>> closureTask = api.GetClosureAsync(CustomerId, LocationId, cancellationToken);
        Task<ApiCallResult<PermanentClosureDto>> permanentTask =
            api.GetPermanentClosureAsync(CustomerId, LocationId, cancellationToken);
        Task<ApiCallResult<FoundProductsDto>>? foundTask =
            string.IsNullOrWhiteSpace(Find) ? null : ThresholdProductSearch.FindAsync(catalog, Find, cancellationToken);
        await Task.WhenAll(detailsTask, overviewTask, closureTask, permanentTask, foundTask ?? Task.CompletedTask);

        (LocationDetailsDto? details, IActionResult? failure) = await ReadOrFailAsync(detailsTask);
        if (failure is not null)
            return failure;

        (LocationOverviewDto? overview, IActionResult? overviewFailure) = await ReadOrFailAsync(overviewTask);
        if (overviewFailure is not null)
            return overviewFailure;

        (ClosureStateDto? closure, IActionResult? closureFailure) = await ReadOrFailAsync(closureTask);
        if (closureFailure is not null)
            return closureFailure;

        if (foundTask is not null)
        {
            (FoundProductsDto? found, IActionResult? foundFailure) = await ReadOrFailAsync(foundTask);
            if (foundFailure is not null)
                return foundFailure;
            Found = found!.Products;
        }

        return await LoadPageAsync(
            permanentTask,
            permanent =>
            {
                Details = details!;
                if (!ModelState.ContainsKey(nameof(Address)))
                    Address = Details.Address;
                Overview = overview!;
                _closure = closure!;
                PermanentClosure = permanent;
            });
    }

    private ContactDto? FindContact(int? id) => Array.Find(Details.Contacts, contact => contact.Id == id);
}
