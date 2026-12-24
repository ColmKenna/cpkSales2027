using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Copies a Range into a new active one, so that a returning season starts from last year's products.</summary>
public sealed class CopyRangeModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    /// <summary>The Range to copy.</summary>
    [FromRoute] public int RangeId { get; set; }

    /// <summary>What to call the new Range.</summary>
    [BindProperty, Required(ErrorMessage = "Enter a name."),
     StringLength(CatalogLimits.MaxRangeNameLength, ErrorMessage = "Enter a name of up to {1} characters.")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Shown by the new Range's own page.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public RangeDto Source { get; private set; } = null!;

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        // Read first, because the message names the Range that was copied.
        IActionResult page = await LoadAsync(cancellationToken);
        if (Source is null || !ModelState.IsValid)
            return page;

        ApiCallResult<RangeDto> result = await ReadAccessAsync(api.CopyRangeAsync(RangeId, Name, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(Name), "An active Range already has this name. Enter another one.");
            return page;
        }

        if (result.Value is not { } copy)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Created {copy.Name} with {ProductCount.Describe(copy.ProductCount)} from {Source.Name}.";
        return RedirectToPage("./RangeDetails", new { rangeId = copy.Id });
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<RangeDetailsDto> result = await ReadAccessAsync(
            api.GetRangeAsync(RangeId, null, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Source = result.Value.Range;
        return Page();
    }
}
