using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>
///     Returns locations of a batch to how they were assigned before it. Those that nothing has changed since are ticked at
///     first, and the others are flagged.
/// </summary>
public sealed class ReverseBatchModel(ManagerClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int Id { get; set; }

    /// <summary>The ticked locations. Each key also says who has the location and who would get it.</summary>
    [BindProperty] public List<string> Keys { get; set; } = [];

    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    public BatchReturnsDto Returns { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (await LoadAsync(cancellationToken) is { } failure)
            return failure;

        Keys = [.. Returns.Locations.Where(item => item.IsUnchanged).Select(item => item.Key!)];
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || Keys.Count > BatchLimits.MaxLocations)
            return BadRequest();

        if (Keys.Count == 0)
        {
            if (await LoadAsync(cancellationToken) is { } failure)
                return failure;

            ModelState.AddModelError(nameof(Keys), "Tick at least one Location.");
            return Page();
        }

        ApiCallResult<OwnedLocationsDto[]> result =
            await ReadAccessAsync(api.ReverseBatchAsync(Id, Keys, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            if (await LoadAsync(cancellationToken) is { } failure)
                return failure;

            int gone = Keys.Except(Returns.Locations.Select(item => item.Key)).Count();
            ErrorMessage = $"Nothing was returned, because {TransferAreasModel.CountLocations(gone)} that " +
                $"{(gone == 1 ? "was" : "were")} ticked changed in the meantime. Check the list below.";
            return Page();
        }

        if (result.Value is not { } returned)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = string.Join(" ", returned.Select(owned => owned.RepName is null
            ? $"{TransferAreasModel.CountLocations(owned.Count)} {(owned.Count == 1 ? "is" : "are")} now unassigned."
            : $"Returned {TransferAreasModel.CountLocations(owned.Count)} to {owned.RepName}."));
        return RedirectToPage("./BatchDetails", new { id = Id });
    }

    /// <summary>Reads the batch. Returns what to answer instead of the page when that fails.</summary>
    private async Task<IActionResult?> LoadAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<BatchReturnsDto> result = await ReadAccessAsync(api.PreviewReversalAsync(Id, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Returns = result.Value;
        return null;
    }
}
