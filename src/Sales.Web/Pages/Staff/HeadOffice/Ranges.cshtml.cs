using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Lists the Ranges in one status with their product counts, and leads to creating one.</summary>
public sealed class RangesModel(HeadOfficeRangeClient api) : StaffDataPageModel
{
    internal const string Active = "Active";
    internal const string Archived = "Archived";
    internal static readonly string[] Statuses = [Active, Archived];

    [BindProperty(SupportsGet = true)] public string? Status { get; set; }

    public RangeAvailabilityDto[] Ranges { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        Status ??= Active;
        if (!ModelState.IsValid || !Statuses.Contains(Status, StringComparer.Ordinal))
            return BadRequest();

        ApiCallResult<RangeAvailabilityDto[]> result = await ReadAccessAsync(
            api.GetRangesAsync(Status == Archived, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Ranges = result.Value;
        return Page();
    }
}
