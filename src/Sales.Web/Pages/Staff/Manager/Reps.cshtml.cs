using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>Every rep with how much they own, to open what one of them covers.</summary>
public sealed class RepsModel(ManagerClient api) : StaffDataPageModel
{
    public RepListItemDto[] Reps { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<RepListItemDto[]> result = await ReadAccessAsync(api.GetRepsAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Reps = result.Value;
        return Page();
    }
}
