using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>Searches the locations that are assigned to the signed-in rep.</summary>
public sealed class LocationsModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true), StringLength(CustomerDirectory.MaxNameLength)] public string? Search { get; set; }

    /// <summary>The last location on the previous page.</summary>
    [BindProperty(SupportsGet = true)] public int? After { get; set; }

    public RepLocationMatchesDto Matches { get; private set; } = null!;

    public string Summary => Matches.Items.Length switch
    {
        0 when !string.IsNullOrWhiteSpace(Search) => $"No assigned locations match '{Search}'",
        0 => "No Locations are assigned to you",
        1 => "1 Location",
        int count when After is not null || Matches.Next is not null => $"Showing {count} Locations",
        int count => $"{count} Locations"
    };

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<RepLocationMatchesDto> result = await ReadAccessAsync(
            api.FindRepLocationsAsync(Search, After, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Matches = result.Value;
        return Page();
    }
}
