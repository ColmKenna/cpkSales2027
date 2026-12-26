using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>The reps who are attached to locations as specialists now.</summary>
public sealed class SpecialistsModel(ManagerClient api) : StaffDataPageModel
{
    public SpecialistSummaryDto[] Assignments { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<SpecialistSummaryDto[]> result = await ReadAccessAsync(api.GetSpecialistsAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Assignments = result.Value;
        return Page();
    }
}
