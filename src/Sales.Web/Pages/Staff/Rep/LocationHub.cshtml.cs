using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>One location, for the rep who owns it or used to.</summary>
public sealed class LocationHubModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int LocationId { get; set; }

    /// <summary>Set by the pages that record a call or submit an order.</summary>
    [TempData] public string? StatusMessage { get; set; }

    /// <summary>Set by the page that builds an order, when it can no longer be changed.</summary>
    [TempData] public string? ProblemMessage { get; set; }

    public RepLocationDto Hub { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<RepLocationDto> result = await ReadAccessAsync(
            api.GetRepLocationAsync(LocationId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Hub = result.Value;
        return Page();
    }
}
