using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Where Head Office starts: what waits for a decision, and the way to everything else.</summary>
public sealed class WorklistModel(HeadOfficeRangeClient ranges, HeadOfficeDuplicateClient duplicates) : StaffDataPageModel
{
    /// <summary>What was decided last.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public WaitingRangeProposalsDto Proposals { get; private set; } = null!;
    public WaitingDuplicatesDto Duplicates { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        Task<ApiCallResult<WaitingRangeProposalsDto>> proposals = ranges.GetWaitingProposalsAsync(cancellationToken);
        ApiCallResult<WaitingDuplicatesDto> prospects = await ReadAccessAsync(duplicates.GetWaitingAsync(cancellationToken));
        ApiCallResult<WaitingRangeProposalsDto> result = await ReadAccessAsync(proposals);
        if (result.Value is null || prospects.Value is null)
            return StaffAccessFilter.Failure(result.Value is null ? result.StatusCode : prospects.StatusCode);

        (Proposals, Duplicates) = (result.Value, prospects.Value);
        return Page();
    }
}
