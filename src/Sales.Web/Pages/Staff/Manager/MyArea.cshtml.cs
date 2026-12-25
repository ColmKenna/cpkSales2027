using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>The regions and counties that the signed-in manager looks after. Each manager chooses their own.</summary>
public sealed class MyAreaModel(ManagerClient api) : StaffDataPageModel
{
    /// <summary>What is ticked, such as "County-5".</summary>
    [BindProperty] public List<string> Places { get; set; } = [];

    [TempData] public string? StatusMessage { get; set; }

    public ManagedAreaChoicesDto Choices { get; private set; } = null!;

    public bool IsTicked(ScopeAreaDto area) => Choices.Chosen.Contains(new PlaceKeyDto(area.Level, area.Id));

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<ManagedAreaChoicesDto> result = await ReadAccessAsync(api.GetManagedAreaAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Choices = result.Value;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        PlaceKeyDto?[] places = [.. Places.Select(PlaceKeyDto.Parse)];
        if (!ModelState.IsValid || places.Contains(null))
            return BadRequest();

        ApiCallResult<ManagedAreaChoicesDto> result = await ReadAccessAsync(
            api.SetManagedAreaAsync([.. places.OfType<PlaceKeyDto>()], cancellationToken));
        if (result.Value is not { } saved)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = saved.Chosen.Length == 0 ? "You have no area now, so every Location is listed." : "Your area is saved.";
        return RedirectToPage("./UnassignedLocations");
    }
}
