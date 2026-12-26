using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     Moves a town to another county in two steps: choosing a county opens this page with what would happen to the
///     town's locations and their reps, and only confirming it changes anything.
/// </summary>
public sealed class MoveTownModel(HeadOfficeGeographyClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int TownId { get; set; }

    /// <summary>The chosen county.</summary>
    [BindProperty(SupportsGet = true)] public int? CountyId { get; set; }

    /// <summary>What the page showed, sent back so that nothing else happens.</summary>
    [BindProperty] public AgreedTownMoveDto? Agreed { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    public TownMoveFormDto Form { get; private set; } = null!;

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        ModelState.IsValid ? LoadAsync(cancellationToken) : Task.FromResult<IActionResult>(BadRequest());

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || CountyId is not { } countyId || Agreed is null)
            return BadRequest();

        ApiCallResult<TownDetailsDto> result = await ReadAccessAsync(
            api.MoveTownAsync(TownId, countyId, Agreed, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ErrorMessage = "The Locations, their reps or the county's towns have changed, so nothing was moved. Check the move below.";
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is not { } moved)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Moved {moved.Town.Name} to {moved.Town.County}.";
        return RedirectToPage("./TownDetails", new { TownId });
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<TownMoveFormDto> result = await ReadAccessAsync(
            api.PreviewTownMoveAsync(TownId, CountyId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Form = result.Value;
        return Page();
    }
}
