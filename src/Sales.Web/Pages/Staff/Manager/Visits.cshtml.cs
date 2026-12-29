using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>
///     Where a manager starts: what needs attention in the visits, by rep or by region, and which of their reps cover for
///     another team. The browser remembers which of the two the manager chose last.
/// </summary>
public sealed class VisitsModel(ManagerClient api) : StaffDataPageModel
{
    public const string GroupingCookie = "Sales.Manager.VisitsBy";
    private const string Region = "Region";

    /// <summary>"Rep" or "Region" when the manager chooses one, or null to go by what they chose last.</summary>
    [BindProperty(SupportsGet = true)] public string? By { get; set; }

    /// <summary>Whether to count what is outside the manager's area too.</summary>
    [BindProperty(SupportsGet = true)] public bool Everywhere { get; set; }

    public bool IsByRegion { get; private set; }

    public TeamCoversDto Covers { get; private set; } = null!;

    /// <summary>How many Schedule Conflicts are open where <see cref="Team" /> counts.</summary>
    public int OpenConflicts { get; private set; }

    public TeamVisitOverviewDto Team { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || By is not (null or "Rep" or Region))
            return NotFound();

        IsByRegion = (By ?? Request.Cookies[GroupingCookie]) == Region;
        var visits = api.GetTeamVisitsAsync(IsByRegion, Everywhere, cancellationToken);
        var teamCovers = api.GetTeamCoversAsync(cancellationToken);
        var schedule = api.GetScheduleConflictsAsync(Everywhere, 1, cancellationToken);
        await Task.WhenAll(visits, teamCovers, schedule);

        var team = RecordAccess(await visits);
        if (team.Value is null)
            return StaffAccessFilter.Failure(team.StatusCode);

        var covers = RecordAccess(await teamCovers);
        if (covers.Value is null)
            return StaffAccessFilter.Failure(covers.StatusCode);

        var conflicts = RecordAccess(await schedule);
        if (conflicts.Value is null)
            return StaffAccessFilter.Failure(conflicts.StatusCode);

        if (By is not null)
            Response.Cookies.Append(GroupingCookie, By, new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.Lax,
                IsEssential = true,
                MaxAge = TimeSpan.FromDays(365)
            });
        (Team, Covers, OpenConflicts) = (team.Value, covers.Value, conflicts.Value.Open.Length);
        return Page();
    }
}
