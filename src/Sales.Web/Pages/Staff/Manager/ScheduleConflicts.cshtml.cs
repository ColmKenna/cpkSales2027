using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>
///     The visits that reps moved on their tablets while something changed at the office. Nothing is settled here: the next
///     change to the visit does that, whoever makes it.
/// </summary>
public sealed class ScheduleConflictsModel(ManagerClient api) : StaffDataPageModel
{
    /// <summary>Whether to show what is outside the manager's area too.</summary>
    [BindProperty(SupportsGet = true)] public bool Everywhere { get; set; }

    /// <summary>Which page of the settled ones.</summary>
    [BindProperty(SupportsGet = true)] public int Older { get; set; } = 1;

    public ScheduleConflictListDto Listed { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || Older < 1)
            return NotFound();

        ApiCallResult<ScheduleConflictListDto> result = await ReadAccessAsync(
            api.GetScheduleConflictsAsync(Everywhere, Older, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Listed = result.Value;
        return Page();
    }

    /// <summary>Such as "1 open Schedule Conflict".</summary>
    internal static string Count(int open) => $"{open} open Schedule Conflict{(open == 1 ? "" : "s")}";
}
