using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>The Visit Campaigns, latest first.</summary>
public sealed class CampaignsModel(ManagerClient api) : StaffDataPageModel
{
    /// <summary>The last campaign on the page before this one.</summary>
    [BindProperty(SupportsGet = true)] public int? After { get; set; }

    public CampaignPageDto Listed { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<CampaignPageDto> result = await ReadAccessAsync(api.GetCampaignsAsync(After, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Listed = result.Value;
        return Page();
    }
}
