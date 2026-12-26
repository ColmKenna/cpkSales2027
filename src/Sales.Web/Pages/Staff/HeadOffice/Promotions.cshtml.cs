using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Lists the promotions in one status, and ends or cancels one after asking.</summary>
public sealed class PromotionsModel(HeadOfficePromotionClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public string? Status { get; set; }

    /// <summary>The ended promotion that the page before this one stopped at.</summary>
    [BindProperty(SupportsGet = true)] public int? After { get; set; }

    /// <summary>The promotion that the reader is asked about, or that they said to end.</summary>
    [BindProperty(SupportsGet = true)] public int? End { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    public PromotionPageDto Promotions { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!HasStatus())
            return BadRequest();

        ApiCallResult<PromotionPageDto> result = await ReadAccessAsync(
            api.GetPromotionsAsync(Status!, After, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Promotions = result.Value;
        return Page();
    }

    public async Task<IActionResult> OnPostEndAsync(CancellationToken cancellationToken)
    {
        if (!HasStatus() || End is not { } promotionId)
            return BadRequest();

        ApiCallResult<ChangedPromotionDto> result = await ReadAccessAsync(
            api.EndPromotionAsync(promotionId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = "The promotion does not count any more. Submitted Orders that have it keep it.";
        return RedirectToPage("./Promotions", new { status = Status, End = (int?)null });
    }

    /// <summary>Chooses Live when the address has no status, and returns false when it has a wrong one.</summary>
    private bool HasStatus()
    {
        Status ??= PromotionStatusNames.Live;
        return ModelState.IsValid && PromotionStatusNames.All.Contains(Status, StringComparer.Ordinal);
    }
}
