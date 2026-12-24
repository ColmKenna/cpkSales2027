using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>Every rep, with the restriction groups that they have active permission for.</summary>
public sealed class RepPermissionsModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    public RepPermissionsDto[] Reps { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<RepPermissionsDto[]> result = await ReadAccessAsync(api.GetRepPermissionsAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Reps = result.Value;
        return Page();
    }
}
