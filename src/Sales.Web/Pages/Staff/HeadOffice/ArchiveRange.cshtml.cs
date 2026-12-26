using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     Shows which products would go off sale with a Range, links what replaces them, and archives it once the reader
///     confirms.
/// </summary>
public sealed class ArchiveRangeModel(
    HeadOfficeRangeClient api, HeadOfficeCatalogClient catalog) : ReplacementPageModel(catalog)
{
    [FromRoute] public int RangeId { get; set; }

    /// <summary>The numbers that the page showed, sent back so that nothing else goes off sale.</summary>
    [BindProperty] public int Unavailable { get; set; }

    [BindProperty] public int StayOnSale { get; set; }

    public string? ErrorMessage { get; private set; }

    public RangeArchivePreviewDto Preview { get; private set; } = null!;

    /// <summary>The product's row.</summary>
    public override string AnchorFor(Guid productId, bool replaces) => $"product-{productId}";

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => ShowPageAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<RangeDto> result = await ReadAccessAsync(api.ArchiveRangeAsync(
            RangeId, new RangeArchiveImpactDto(Unavailable, StayOnSale), cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ErrorMessage = "The products have changed, so nothing was archived. Check what happens below.";
            return await ShowPageAsync(cancellationToken);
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

    protected override async Task<IActionResult> ShowPageAsync(CancellationToken cancellationToken)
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
        return await ShowWithPickerAsync(cancellationToken);
    }
}
