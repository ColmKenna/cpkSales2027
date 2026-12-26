using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>Where a manager starts. It says which of their reps cover for another team.</summary>
public sealed class VisitsModel(ManagerClient api) : StaffDataPageModel
{
    public TeamCoversDto Covers { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<TeamCoversDto> result = await ReadAccessAsync(api.GetTeamCoversAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Covers = result.Value;
        return Page();
    }
}
