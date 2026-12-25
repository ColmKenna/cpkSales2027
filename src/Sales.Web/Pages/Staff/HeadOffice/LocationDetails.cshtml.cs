using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     A location's type, Location Profiles and Master Location, the defaults that follow, whether it is closed
///     for a while or for good, and its contacts. Replacing the main contact or marking them inactive takes two steps: choosing it opens this page
///     with a question that names who is affected, and only the answer changes anything.
/// </summary>
public sealed class LocationDetailsModel(HeadOfficeCustomerClient api) : ClosurePageModel
{
    private ClosureStateDto? _closure;

    [BindProperty(SupportsGet = true)] public int CustomerId { get; set; }

    [BindProperty(SupportsGet = true)] public int LocationId { get; set; }

    /// <summary>The SKU of the last Low Stock Threshold on the page before this one.</summary>
    [BindProperty(SupportsGet = true), StringLength(CatalogLimits.MaxSkuLength)]
    public string? After { get; set; }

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

    /// <summary>Also set by the page that changes the setup.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    public LocationDetailsDto Details { get; private set; } = null!;

    public LocationOverviewDto Overview { get; private set; } = null!;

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

        return Finish(result, contact => $"Added {contact.Name}.");
    }

    public async Task<IActionResult> OnPostSetTypeAsync(CancellationToken cancellationToken)
    {
        // An unreadable type must not pass for none, which would remove what is saved.
        if (ContactId is not { } contactId || !ModelState.IsValid)
            return BadRequest();

        ApiCallResult<ContactDto> result = await ReadAccessAsync(
            api.SetContactTypeAsync(CustomerId, LocationId, contactId, TypeId, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ErrorMessage = "Someone else has just archived or deleted that Contact Type, so nothing was saved. " +
                "Choose another.";
            TypingId = contactId;

            // The question shows what is saved, and the form for a new contact starts empty again.
            ModelState.Remove(nameof(TypeId));
            TypeId = null;
            return await LoadAsync(cancellationToken);
        }

        return Finish(result, contact => contact.Type is null
            ? $"{contact.Name} has no Contact Type now."
            : $"{contact.Name} now has the Contact Type {contact.Type.Name} at every location they are linked to.");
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

    /// <summary>Closes the location for good. Sending it twice is safe.</summary>
    public Task<IActionResult> OnPostCloseLocationAsync(CancellationToken cancellationToken) =>
        SetPermanentlyClosedAsync(true, cancellationToken);

    /// <summary>Makes a location that was closed for good active again. Sending it twice is safe.</summary>
    public Task<IActionResult> OnPostReopenLocationAsync(CancellationToken cancellationToken) =>
        SetPermanentlyClosedAsync(false, cancellationToken);

    private async Task<IActionResult> SetPermanentlyClosedAsync(bool isClosed, CancellationToken cancellationToken) =>
        Finish(
            await ReadAccessAsync(api.SetPermanentlyClosedAsync(CustomerId, LocationId, isClosed, cancellationToken)),
            _ => isClosed
                ? "The location is closed for good."
                : "The location is active again. Reps can record Calls and take Orders there.");

    private protected override Task<ApiCallResult<SavedClosureDto>> SetClosureAsync(
        ClosedDaysDto? days, ClosedDaysDto? replaces, CancellationToken cancellationToken) =>
        api.SetClosureAsync(CustomerId, LocationId, days, replaces, cancellationToken);

    private async Task<IActionResult> SetActiveAsync(bool isActive, CancellationToken cancellationToken)
    {
        // An unreadable new main contact must not count as none.
        if (ContactId is not { } contactId || !ModelState.IsValid)
            return BadRequest();

        ApiCallResult<ContactActiveChangeDto> result = await ReadAccessAsync(
            api.SetContactActiveAsync(
                CustomerId, LocationId, contactId, isActive, isActive ? null : NewMainId, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            // Whoever they chose was for the old question, so the page does not ask about them again.
            NewMainId = null;
            ErrorMessage = "Someone else has just changed the main contact or marked the new one inactive, so nothing " +
                "was saved. Check the contacts here and try again.";
            return await LoadAsync(cancellationToken);
        }

        return Finish(result, change => isActive
            ? $"{change.Contact.Name} is active again at every location they are linked to."
            : change.InactiveText);
    }

    private IActionResult Finish<T>(ApiCallResult<T> result, Func<T, string> describe) where T : class
    {
        if (result.Value is not { } value)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = describe(value);
        return RedirectToPage(new { CustomerId, LocationId });
    }

    private protected override async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<LocationDetailsDto> result = await ReadAccessAsync(
            api.GetLocationAsync(CustomerId, LocationId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        ApiCallResult<LocationOverviewDto> overview = await ReadAccessAsync(
            api.GetLocationOverviewAsync(CustomerId, LocationId, After, cancellationToken));
        if (overview.Value is null)
            return StaffAccessFilter.Failure(overview.StatusCode);

        ApiCallResult<ClosureStateDto> closure = await ReadAccessAsync(
            api.GetClosureAsync(CustomerId, LocationId, cancellationToken));
        if (closure.Value is null)
            return StaffAccessFilter.Failure(closure.StatusCode);

        ApiCallResult<PermanentClosureDto> permanent = await ReadAccessAsync(
            api.GetPermanentClosureAsync(CustomerId, LocationId, cancellationToken));
        if (permanent.Value is null)
            return StaffAccessFilter.Failure(permanent.StatusCode);

        Details = result.Value;
        Overview = overview.Value;
        _closure = closure.Value;
        PermanentClosure = permanent.Value;
        return Page();
    }

    private ContactDto? FindContact(int? id) => Array.Find(Details.Contacts, contact => contact.Id == id);
}
