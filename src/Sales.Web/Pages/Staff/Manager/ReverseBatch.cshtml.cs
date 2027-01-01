using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>
///     Returns locations of a batch to how they were assigned before it. Those that nothing has changed since are ticked at
///     first, and the others are flagged. When ticked ones wait for a visit, the page first asks what happens to that.
/// </summary>
[RequestFormLimits(ValueCountLimit = 3 * BatchLimits.MaxLocations + 100)]
public sealed class ReverseBatchModel(ManagerClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int Id { get; set; }

    /// <summary>The ticked locations. Each key also says who has the location and who would get it.</summary>
    [BindProperty] public List<string> Keys { get; set; } = [];

    /// <summary>What happens to the open visits there: Move, Leave or Choose. Null until the manager was asked.</summary>
    [BindProperty] public string? Visits { get; set; }

    /// <summary>The locations whose open visits the manager was asked about.</summary>
    [BindProperty] public List<int> AskedAt { get; set; } = [];

    /// <summary>The locations whose open visits stay with their rep, when the manager chooses for each.</summary>
    [BindProperty] public List<int> LeaveVisitsAt { get; set; } = [];

    /// <summary>What to ask before the ticked locations are returned, or null.</summary>
    public OpenVisitQuestion? Question { get; private set; }

    /// <summary>How many open visits at the ticked locations can only move, because their rep is no longer one.</summary>
    public int VisitsThatMove { get; private set; }

    public string? ErrorMessage { get; private set; }

    public BatchReturnsDto Returns { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (await LoadBatchAsync(cancellationToken) is { } failure)
            return failure;

        Keys = [.. Returns.Locations.Where(item => item.IsUnchanged).Select(item => item.Key!)];
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || Keys.Count > BatchLimits.MaxLocations || !OpenVisitQuestion.IsAnswer(Visits))
            return BadRequest();

        if (Keys.Count == 0)
        {
            if (await LoadBatchAsync(cancellationToken) is { } failure)
                return failure;

            ModelState.AddModelError(nameof(Keys), "Tick at least one Location.");
            return Page();
        }

        if (Visits is null)
        {
            if (await LoadBatchAsync(cancellationToken) is { } failure)
                return failure;

            AskAboutVisits();
            if (Question is not null)
                return Page();
        }

        ApiCallResult<OwnedLocationsDto[]> result = await ReadAccessAsync(api.ReverseBatchAsync(
            Id,
            Keys,
            Visits switch { OpenVisitQuestion.Leave => AskedAt, OpenVisitQuestion.Choose => LeaveVisitsAt, _ => [] },
            cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            if (await LoadBatchAsync(cancellationToken) is { } failure)
                return failure;

            int gone = Keys.Except(Returns.Locations.Select(item => item.Key)).Count();
            ErrorMessage = gone == 0
                ? "Nothing was returned, because visits can't stay with someone who is no longer a rep. Check your choice."
                : $"Nothing was returned, because {TransferAreasModel.CountLocations(gone)} that " +
                $"{(gone == 1 ? "was" : "were")} ticked changed in the meantime. Check the list below.";
            if (gone == 0)
                AskAboutVisits();
            return Page();
        }

        if (result.Value is not { } returned)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = string.Join(" ", returned.Select(owned => owned.RepName is null
            ? $"{TransferAreasModel.CountLocations(owned.Count)} {(owned.Count == 1 ? "is" : "are")} now unassigned."
            : $"Returned {TransferAreasModel.CountLocations(owned.Count)} to {owned.RepName}."));
        return RedirectToPage("./BatchDetails", new { id = Id });
    }

    /// <summary>Asks about the open visits at the ticked locations that can stay with their rep, first due date first.</summary>
    private void AskAboutVisits()
    {
        BatchReturnDto[] waiting =
            [.. Returns.Locations.Where(item => item is { Key: { } key, Visit: not null } && Keys.Contains(key))];
        BatchReturnDto[] asked = [.. waiting.Where(item => item.CanLeaveVisit).OrderBy(item => item.Visit!.EndsOn)];
        if (asked.Length == 0)
            return;

        VisitsThatMove = waiting.Length - asked.Length;
        AskedAt = [.. asked.Select(item => item.Item.Location.Id)];
        Question = new OpenVisitQuestion(
            FindOnlyName(asked.Select(item => item.Owner)),
            FindOnlyName(asked.Select(item => item.ReturnsTo)),
            new MovingVisitsDto(asked.Length, [.. asked.Select(item => new MovingVisitDto(item.Item, item.Visit!))]),
            CanLeave: true,
            Visits,
            LeaveVisitsAt);
    }

    /// <summary>The rep's name when it is the same one everywhere, and otherwise null.</summary>
    private static string? FindOnlyName(IEnumerable<EffectiveOwnerDto?> owners) =>
        owners.DistinctBy(owner => owner?.RepId).ToArray() is [{ } owner] ? owner.RepName : null;

    /// <summary>Reads the batch. Returns what to answer instead of the page when that fails.</summary>
    private async Task<IActionResult?> LoadBatchAsync(CancellationToken cancellationToken)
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
