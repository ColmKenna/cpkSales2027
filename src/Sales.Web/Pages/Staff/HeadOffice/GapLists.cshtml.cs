using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     The locations that miss something, one gap at a time. Choosing one opens a form beneath it that fixes the gap, and
///     saving comes back to the same place in the list. Only a Sales Manager can choose a rep, as in their own area.
/// </summary>
public sealed class GapListsModel(HeadOfficeCustomerClient api, ManagerClient manager) : StaffDataPageModel
{
    private const string LocationLevel = "location";

    /// <summary>Which list to show. The first one when it is left out.</summary>
    [BindProperty(SupportsGet = true)] public string? Gap { get; set; }

    [BindProperty(SupportsGet = true)] public int? After { get; set; }

    /// <summary>The location to fix.</summary>
    [BindProperty(SupportsGet = true)] public int? Fix { get; set; }

    [BindProperty] public int CustomerId { get; set; }

    [BindProperty] public int? ContactId { get; set; }

    /// <summary>The inactive main contact that the form named.</summary>
    [BindProperty] public int? ReplacesId { get; set; }

    // Not marked as required, because the page's other forms do not send these.
    [BindProperty, StringLength(CustomerDirectory.MaxNameLength)] public string? Name { get; set; }

    [BindProperty] public int[] ProfileIds { get; set; } = [];

    [BindProperty] public string? RepId { get; set; }

    [BindProperty, StringLength(100)] public string? Position { get; set; }

    /// <summary>Whether they have seen that the position is far from the town.</summary>
    [BindProperty] public bool IsConfirmed { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    public LocationGapDto Current { get; private set; } = LocationGapDto.InactiveMainContact;

    public LocationGapPageDto Listed { get; private set; } = null!;

    /// <summary>Whether the reader is a Sales Manager too.</summary>
    public bool CanAssignReps { get; private set; }

    /// <summary>The location whose form is open, or null when none is.</summary>
    public LocationWithGapDto? Fixing { get; private set; }

    /// <summary>What the form for a main contact offers.</summary>
    public LocationDetailsDto? Contacts { get; private set; }

    /// <summary>What the form for Location Profiles offers.</summary>
    public LocationSetupChoicesDto? Setup { get; private set; }

    /// <summary>What the form for a rep offers.</summary>
    public AssignmentFormDto? Assignment { get; private set; }

    /// <summary>Why the position must be confirmed before it is saved, or null when nothing is asked.</summary>
    public FarReadingDto? Far { get; private set; }

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        IsReadable() ? LoadAsync(cancellationToken) : Task.FromResult<IActionResult>(NotFound());

    public async Task<IActionResult> OnPostContactAsync(CancellationToken cancellationToken)
    {
        if (!IsReadable() || Fix is not { } locationId || ReplacesId is not { } replacesId)
            return BadRequest();

        bool isNew = !string.IsNullOrWhiteSpace(Name);
        if (!ModelState.IsValid || isNew == ContactId.HasValue)
            return await RefuseAsync(
                !ModelState.IsValid ? $"Enter a name of at most {CustomerDirectory.MaxNameLength} characters."
                    : isNew ? "Choose a contact or enter a new name, not both."
                    : "Choose a contact or enter a new name.",
                cancellationToken);

        // A new main contact must be linked to the location first. Linking someone again changes nothing.
        ApiCallResult<ContactDto> linked = await ReadAccessAsync(isNew
            ? api.AddContactAsync(CustomerId, locationId, Name!, null, cancellationToken)
            : api.LinkContactAsync(CustomerId, locationId, ContactId!.Value, cancellationToken));
        if (linked.StatusCode == HttpStatusCode.Conflict)
            return await RefuseAsync(
                isNew
                    ? "This customer already has a contact with this name. Choose them from the list. If they aren't " +
                      "there, they are inactive: open the Location to mark them active."
                    : "Someone else has just marked that contact inactive, so nothing was replaced.",
                cancellationToken);
        if (linked.Value is not { } contact)
            return StaffAccessFilter.Failure(linked.StatusCode);

        ApiCallResult<ContactDto> replaced = await ReadAccessAsync(
            api.ReplaceMainContactAsync(CustomerId, locationId, contact.Id, replacesId, cancellationToken));
        if (replaced.StatusCode == HttpStatusCode.Conflict)
        {
            Name = null;
            return await RefuseAsync(
                $"The contacts have just been changed by someone else, so {contact.Name} is not the main contact.",
                cancellationToken);
        }

        return await FinishAsync(replaced, main => $"{main.Name} is now the main contact", cancellationToken);
    }

    public async Task<IActionResult> OnPostProfilesAsync(CancellationToken cancellationToken)
    {
        if (!IsReadable() || !ModelState.IsValid || Fix is not { } locationId)
            return BadRequest();
        if (ProfileIds.Length == 0)
            return await RefuseAsync("Choose at least one Location Profile.", cancellationToken);

        ApiCallResult<LocationSetupChoicesDto> choices = await ReadAccessAsync(
            api.GetLocationSetupAsync(CustomerId, locationId, cancellationToken));
        if (choices.Value is not { } setup)
            return StaffAccessFilter.Failure(choices.StatusCode);

        // Only the profiles change here, and only while there are none, so nobody's choice is replaced unseen.
        if (setup.Saved.ProfileIds.Length > 0)
            return await RefuseAsync(
                "Someone else has just chosen its Location Profiles, so nothing was saved.", cancellationToken);

        ApiCallResult<LocationSetupDto> result = await ReadAccessAsync(api.SetLocationSetupAsync(
            CustomerId, locationId, setup.Saved with { ProfileIds = ProfileIds }, setup.Saved, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
            return await RefuseAsync(
                "Someone else has just changed this Location, so nothing was saved. Try again.", cancellationToken);

        return await FinishAsync(
            result,
            saved => string.Join(", ", setup.Profiles
                .Where(profile => saved.ProfileIds.Contains(profile.Id)).Select(profile => profile.Name)) + " saved",
            cancellationToken);
    }

    public async Task<IActionResult> OnPostRepAsync(CancellationToken cancellationToken)
    {
        if (!IsReadable() || !ModelState.IsValid || Fix is not { } locationId)
            return BadRequest();
        if (string.IsNullOrEmpty(RepId))
            return await RefuseAsync("Choose a rep.", cancellationToken);

        // It belongs to nobody, so one location moves from no rep. Anything else means that it has a rep by now.
        ApiCallResult<AssignedPlaceDto> result = await ReadAccessAsync(manager.AssignTerritoryAsync(
            LocationLevel, locationId, RepId, [new ExpectedMoveDto(null, 1)], cancellationToken));
        return result.StatusCode switch
        {
            HttpStatusCode.Conflict => await RefuseAsync(
                "Someone else has just assigned a rep, so nothing was changed.", cancellationToken),
            HttpStatusCode.BadRequest => await RefuseAsync(
                "This person is no longer a rep. Choose someone else.", cancellationToken),
            _ => await FinishAsync(result, assigned => $"assigned to {assigned.Rep.Name}", cancellationToken)
        };
    }

    public async Task<IActionResult> OnPostPositionAsync(CancellationToken cancellationToken)
    {
        if (!IsReadable() || Fix is not { } locationId)
            return BadRequest();
        if (!ModelState.IsValid || PositionDto.Parse(Position ?? string.Empty) is not { } position)
            return await RefuseAsync(
                "Enter the latitude, a comma and the longitude, such as 52.9329, -6.2244.", cancellationToken);

        ApiCallResult<CapturedPositionDto> result = await ReadAccessAsync(
            api.EnterPositionAsync(CustomerId, locationId, position, IsConfirmed, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
            return await RefuseAsync(
                "Someone else has just set its position, so yours was not saved.", cancellationToken);
        if (result.Value?.Far is { } far)
        {
            Far = far;
            return await LoadAsync(cancellationToken);
        }

        return await FinishAsync(result, _ => $"position {position} saved", cancellationToken);
    }

    private bool IsReadable()
    {
        if (Gap is null)
            return true;
        if (LocationGapDto.All.FirstOrDefault(gap => gap.Id == Gap) is not { } gap)
            return false;

        Current = gap;
        return true;
    }

    /// <summary>Shows the form again with what was wrong, or only says so when the location has left the list.</summary>
    private Task<IActionResult> RefuseAsync(string problem, CancellationToken cancellationToken)
    {
        ErrorMessage = problem;
        return LoadAsync(cancellationToken);
    }

    /// <param name="describe">What was done, to follow the location's name.</param>
    private async Task<IActionResult> FinishAsync<T>(
        ApiCallResult<T> result, Func<T, string> describe, CancellationToken cancellationToken) where T : class
    {
        if (result.Value is not { } value)
            return StaffAccessFilter.Failure(result.StatusCode);

        ApiCallResult<LocationDetailsDto> saved = await ReadAccessAsync(
            api.GetLocationAsync(CustomerId, Fix!.Value, cancellationToken));
        StatusMessage = $"{saved.Value?.Location.FullName ?? "Saved"}: {describe(value)}.";
        return RedirectToPage(new { Gap = Current.Id, After, Fix = (int?)null });
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<LocationGapPageDto> result = await ReadAccessAsync(
            api.GetLocationGapsAsync(Current.Id, After, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Listed = result.Value;
        CanAssignReps = result.StaffRoles?.Contains(StaffRoles.Manager) == true;
        if (Fix is null)
            return Page();

        Fixing = Array.Find(Listed.Items, item => item.Location.Id == Fix);
        if (Fixing is null)
        {
            ErrorMessage ??= "That Location is not on this page of the list any more. Someone else may have fixed it.";
            return Page();
        }

        return await LoadFormAsync(Fixing, cancellationToken) is { } failure ? failure : Page();
    }

    /// <summary>Reads what the open form offers. Returns what to answer with when that fails.</summary>
    private async Task<IActionResult?> LoadFormAsync(LocationWithGapDto item, CancellationToken cancellationToken)
    {
        (int customerId, int locationId) = (item.Customer.Id, item.Location.Id);
        if (Current == LocationGapDto.InactiveMainContact)
        {
            ApiCallResult<LocationDetailsDto> contacts = await ReadAccessAsync(
                api.GetLocationAsync(customerId, locationId, cancellationToken));
            Contacts = contacts.Value;
            return Contacts is null ? StaffAccessFilter.Failure(contacts.StatusCode) : null;
        }

        if (Current == LocationGapDto.NoProfile)
        {
            ApiCallResult<LocationSetupChoicesDto> setup = await ReadAccessAsync(
                api.GetLocationSetupAsync(customerId, locationId, cancellationToken));
            Setup = setup.Value;
            return Setup is null ? StaffAccessFilter.Failure(setup.StatusCode) : null;
        }

        if (Current == LocationGapDto.NoRep && CanAssignReps)
        {
            ApiCallResult<AssignmentFormDto> assignment = await ReadAccessAsync(
                manager.GetAssignmentAsync(LocationLevel, locationId, repId: null, cancellationToken));
            Assignment = assignment.Value;
            return Assignment is null ? StaffAccessFilter.Failure(assignment.StatusCode) : null;
        }

        return null;
    }
}
