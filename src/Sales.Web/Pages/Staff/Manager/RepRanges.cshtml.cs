using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>Every rep, with the active Ranges that are assigned to them.</summary>
public sealed class RepRangesModel(ManagerClient api) : StaffDataPageModel
{
    public RepRangesDto[] Reps { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<RepRangesDto[]> result = await ReadAccessAsync(api.GetRepRangesAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Reps = result.Value;
        return Page();
    }
}
