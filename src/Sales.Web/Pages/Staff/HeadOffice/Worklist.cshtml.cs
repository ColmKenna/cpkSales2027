using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Where Head Office starts: the Range Proposals that wait for a decision, and the way to everything else.</summary>
public sealed class WorklistModel(HeadOfficeRangeClient api) : StaffDataPageModel
{
    /// <summary>What was decided about the last proposal.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public WaitingRangeProposalsDto Proposals { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<WaitingRangeProposalsDto> result = await ReadAccessAsync(
            api.GetWaitingProposalsAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Proposals = result.Value;
        return Page();
    }
}
