using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Lists the active Ranges and leads to creating one.</summary>
public sealed class RangesModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    public RangeDto[] Ranges { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<RangeDto[]> result = await ReadAccessAsync(api.GetRangesAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Ranges = result.Value;
        return Page();
    }
}
