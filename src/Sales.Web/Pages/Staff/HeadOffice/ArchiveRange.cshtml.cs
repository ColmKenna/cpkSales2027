using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Shows which products would go off sale with a Range, and archives it once the reader confirms.</summary>
public sealed class ArchiveRangeModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    [FromRoute] public int RangeId { get; set; }

    /// <summary>The numbers that the page showed, sent back so that nothing else goes off sale.</summary>
    [BindProperty] public int Unavailable { get; set; }

    [BindProperty] public int StayOnSale { get; set; }

    /// <summary>Shown by the Range's own page.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    public RangeArchivePreviewDto Preview { get; private set; } = null!;

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => ShowAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<RangeDto> result = await ReadAccessAsync(api.ArchiveRangeAsync(
            RangeId, new RangeArchiveImpactDto(Unavailable, StayOnSale), cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ErrorMessage = "The products have changed, so nothing was archived. Check what happens below.";
            return await ShowAsync(cancellationToken);
        }

        if (result.Value is not { } range)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = Unavailable switch
        {
            0 => $"Archived {range.Name}. No product went off sale.",
            1 => $"Archived {range.Name}. 1 product is now Unavailable.",
            _ => $"Archived {range.Name}. {Unavailable} products are now Unavailable."
        };
        return RedirectToPage("./RangeDetails", new { RangeId });
    }

    private async Task<IActionResult> ShowAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<RangeArchivePreviewDto> result = await ReadAccessAsync(
            api.PreviewRangeArchiveAsync(RangeId, cancellationToken));

        // Someone else archived it first, or the reader came back to this page afterwards.
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            StatusMessage = "This Range was archived already, so nothing changed.";
            return RedirectToPage("./RangeDetails", new { RangeId });
        }

        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Preview = result.Value;
        return Page();
    }
}
