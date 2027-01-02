using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>Chooses the Ranges that one rep's Order Pad opens with.</summary>
public sealed class RepRangeDetailsModel(ManagerClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public string RepId { get; set; } = string.Empty;

    /// <summary>The Ranges that are ticked. None gives the rep every Range.</summary>
    [BindProperty] public int[] RangeIds { get; set; } = [];

    /// <summary>The Ranges that the rep had when the form was shown.</summary>
    [BindProperty] public int[] Replaces { get; set; } = [];

    [TempData] public string? ErrorMessage { get; set; }

    public RepRangeDetailsDto Rep { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<RepRangeDetailsDto> result = await ReadAccessAsync(api.GetRepRangesAsync(RepId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Rep = result.Value;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        // A value that cannot be read must not pass for one that is not ticked.
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<RepRangeDetailsDto> result = await ReadAccessAsync(
            api.SetRepRangesAsync(RepId, RangeIds, Replaces, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
            ErrorMessage = "This rep's Ranges changed, or a Range that you ticked was archived, while you had the page open, " +
                "so nothing was saved. The page shows what is saved now. Choose again.";
        else if (result.Value is not { } saved)
            return StaffAccessFilter.Failure(result.StatusCode);
        else
            StatusMessage = Describe(saved);

        return RedirectToPage(new { RepId });
    }

    private static string Describe(RepRangeDetailsDto rep)
    {
        string[] active = [.. rep.Ranges.Where(range => range is { IsAssigned: true, IsArchived: false }).Select(range => range.Name)];
        return active.Length == 0
            ? $"Saved. {rep.Name} has every Range now."
            : $"Saved. The Order Pad for {rep.Name} now opens with {string.Join(", ", active)}.";
    }
}
