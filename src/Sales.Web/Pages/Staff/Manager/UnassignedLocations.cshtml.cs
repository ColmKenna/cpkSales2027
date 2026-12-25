using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>
///     The locations without a rep, by town, starting with the manager's own area. Choosing a town or a location opens a form
///     beneath it, and assigning comes back to the same place in the list.
/// </summary>
public sealed class UnassignedLocationsModel(ManagerClient api) : StaffDataPageModel
{
    /// <summary>Whether to list the locations outside the manager's area too.</summary>
    [BindProperty(SupportsGet = true)] public bool Everywhere { get; set; }

    [BindProperty(SupportsGet = true)] public int? After { get; set; }

    /// <summary>The town or location to assign, such as "Town-5".</summary>
    [BindProperty(SupportsGet = true)] public string? Assign { get; set; }

    [BindProperty] public string? RepId { get; set; }

    /// <summary>How many locations the form said would go to the rep.</summary>
    [BindProperty] public int Count { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    public UnassignedLocationPageDto Listed { get; private set; } = null!;

    /// <summary>The town or location whose form is open, or null when none is.</summary>
    public PlaceKeyDto? Assigning { get; private set; }

    /// <summary>Who the open form offers.</summary>
    public RepDto[] Reps { get; private set; } = [];

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        ModelState.IsValid && (Assign is null || ReadPlace() is not null)
            ? LoadAsync(cancellationToken)
            : Task.FromResult<IActionResult>(NotFound());

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || ReadPlace() is not { } place || Count < 1)
            return BadRequest();
        if (string.IsNullOrEmpty(RepId))
            return await RefuseAsync("Choose a rep.", cancellationToken);

        // They all belong to nobody. When others would move too, someone has assigned or added one since.
        ApiCallResult<AssignedPlaceDto> result = await ReadAccessAsync(api.AssignTerritoryAsync(
            place.Level.ToLowerInvariant(), place.Id, RepId, [new ExpectedMoveDto(null, Count)], cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
            return await RefuseAsync(
                "The Locations here or their reps have just changed, so nothing was assigned.", cancellationToken);
        if (result.StatusCode == HttpStatusCode.BadRequest)
            return await RefuseAsync("This person is no longer a rep. Choose someone else.", cancellationToken);
        if (result.Value is not { } assigned)
            return StaffAccessFilter.Failure(result.StatusCode);

        string name = assigned.Path[^1].Name;
        StatusMessage = place.Level == "Town"
            ? $"Assigned {name} to {assigned.Rep.Name}: {TransferAreasModel.CountLocations(Count)}."
            : $"Assigned {name}, {assigned.Path[^2].Name} to {assigned.Rep.Name}.";
        return RedirectToPage(new { Everywhere = Everywhere ? "true" : null, After, Assign = (string?)null });
    }

    private PlaceKeyDto? ReadPlace() =>
        Assign is not null && PlaceKeyDto.Parse(Assign) is { Level: "Town" or "Location" } place ? place : null;

    /// <summary>Shows the form again with what was wrong, or only says so when the place has left the list.</summary>
    private Task<IActionResult> RefuseAsync(string problem, CancellationToken cancellationToken)
    {
        ErrorMessage = problem;
        return LoadAsync(cancellationToken);
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<UnassignedLocationPageDto> result = await ReadAccessAsync(
            api.GetUnassignedLocationsAsync(Everywhere, After, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Listed = result.Value;
        if (ReadPlace() is not { } place)
            return Page();

        bool isListed = Array.Exists(Listed.Towns, town => place.Level == "Town"
            ? town.Town.Id == place.Id
            : Array.Exists(town.Locations, item => item.Location.Id == place.Id));
        if (!isListed)
        {
            ErrorMessage ??= "That is not on this page of the list any more. Someone else may have assigned it.";
            return Page();
        }

        ApiCallResult<AssignmentFormDto> form = await ReadAccessAsync(
            api.GetAssignmentAsync(place.Level.ToLowerInvariant(), place.Id, repId: null, cancellationToken));
        if (form.Value is null)
            return StaffAccessFilter.Failure(form.StatusCode);

        Assigning = place;
        Reps = form.Value.Reps;
        return Page();
    }
}
