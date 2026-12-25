using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Lists the live and the scheduled promotions, and ends or cancels one after asking.</summary>
public sealed class PromotionsModel(HeadOfficePromotionClient api) : StaffDataPageModel
{
    /// <summary>The promotion that the reader is asked about, or that they said to end.</summary>
    [BindProperty(SupportsGet = true)] public int? End { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    public PromotionDto[] Promotions { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<PromotionDto[]> result = await ReadAccessAsync(api.GetPromotionsAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Promotions = result.Value;
        return Page();
    }

    public async Task<IActionResult> OnPostEndAsync(CancellationToken cancellationToken)
    {
        if (End is not { } promotionId)
            return BadRequest();

        ApiCallResult<ChangedPromotionDto> result = await ReadAccessAsync(
            api.EndPromotionAsync(promotionId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = "The promotion does not count any more. Submitted Orders that have it keep it.";
        return RedirectToPage("./Promotions", new { End = (int?)null });
    }
}
