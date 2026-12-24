using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>What the signed-in rep has recorded today.</summary>
public sealed class HomeModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    public RepDayDto Day { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<RepDayDto> result = await ReadAccessAsync(api.GetRepDayAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Day = result.Value;
        return Page();
    }
}
