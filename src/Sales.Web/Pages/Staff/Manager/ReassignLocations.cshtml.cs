using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>
///     Reassigns some of a rep's locations as a named batch: choose the rep, filter their locations, untick any that
///     stay, name the batch, check it and confirm. Nothing changes before that.
/// </summary>
[RequestFormLimits(ValueCountLimit = 2 * BatchLimits.MaxLocations + 100)]
public sealed class ReassignLocationsModel(ManagerClient api) : StaffDataPageModel
{
    /// <summary>Who owns the locations now.</summary>
    [BindProperty(SupportsGet = true)] public string? FromRepId { get; set; }

    [BindProperty(SupportsGet = true), StringLength(CustomerDirectory.MaxNameLength)]
    public string? Search { get; set; }

    /// <summary>The county or town to filter by, such as "Town-5".</summary>
    [BindProperty(SupportsGet = true)] public string? Area { get; set; }

    [BindProperty(SupportsGet = true)] public int? ProfileId { get; set; }

    [BindProperty(SupportsGet = true)] public int? TypeId { get; set; }

    /// <summary>The ticked locations. Everything that the filter finds is ticked at first.</summary>
    [BindProperty] public List<int> LocationIds { get; set; } = [];

    /// <summary>Who gets them.</summary>
    [BindProperty] public string? ToRepId { get; set; }

    [BindProperty] public string? BatchName { get; set; }

    /// <summary>What happens to the open visits there: Move, Leave or Choose.</summary>
    [BindProperty] public string? Visits { get; set; } = OpenVisitQuestion.Move;

    /// <summary>The locations whose open visits stay with the first rep, when the manager chooses for each.</summary>
    [BindProperty] public List<int> LeaveVisitsAt { get; set; } = [];

    public string? ErrorMessage { get; private set; }

    public BatchFormDto Form { get; private set; } = null!;

    /// <summary>Who the ticked locations would go to, or null while there is nothing to confirm.</summary>
    public RepDto? To { get; private set; }

    private bool CanLeaveVisits => Array.Exists(Form.Reps, rep => rep.Id == Form.From?.Id);

    public bool IsFiltered =>
        !string.IsNullOrWhiteSpace(Search) || !string.IsNullOrEmpty(Area) || ProfileId is not null || TypeId is not null;

    /// <summary>Asks about the open visits at the ticked locations, first due date first.</summary>
    public OpenVisitQuestion AskAboutVisits(RepDto from, RepDto to)
    {
        Dictionary<int, BatchLocationDto> ticked = Form.Found!.Locations
            .IntersectBy(LocationIds, item => item.Location.Id).ToDictionary(item => item.Location.Id);
        MovingVisitDto[] visits =
        [
            .. Form.Found.OpenVisits.Where(visit => ticked.ContainsKey(visit.LocationId))
                .Select(visit => new MovingVisitDto(ticked[visit.LocationId], visit))
        ];
        return new OpenVisitQuestion(
            from.Name, to.Name, new MovingVisitsDto(visits.Length, visits), CanLeaveVisits, Visits, LeaveVisitsAt);
    }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (await LoadFormAsync(cancellationToken) is { } failure)
            return failure;

        LocationIds = [.. (Form.Found?.Locations ?? []).Select(item => item.Location.Id)];
        return Page();
    }

    /// <summary>Asks to confirm what was chosen.</summary>
    public async Task<IActionResult> OnPostPreviewAsync(CancellationToken cancellationToken) =>
        await LoadFormAsync(cancellationToken) ?? Review();

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || FromRepId is null || ToRepId is null || FromRepId == ToRepId ||
            !IsBatchName(BatchName) || LocationIds.Count is 0 or > BatchLimits.MaxLocations ||
            Visits is null || !OpenVisitQuestion.IsAnswer(Visits))
            return BadRequest();

        ApiCallResult<SavedBatchDto> result = await ReadAccessAsync(
            api.ReassignAsBatchAsync(
                BatchName!,
                FromRepId,
                ToRepId,
                LocationIds,
                Visits switch { OpenVisitQuestion.Leave => LocationIds, OpenVisitQuestion.Choose => LeaveVisitsAt, _ => [] },
                cancellationToken));

        // The second is one of the two who has just stopped being a rep. Reviewing the choice again says so.
        if (result.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest)
            return await LoadFormAsync(cancellationToken) ?? Review();
        if (result.Value is not { } saved)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage =
            $"Reassigned {TransferAreasModel.CountLocations(LocationIds.Distinct().Count())} to {saved.To.Name}.";
        return RedirectToPage("./BatchDetails", new { id = saved.Id });
    }

    private static bool IsBatchName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= BatchLimits.MaxNameLength;

    /// <summary>Checks the choice against what the rep owns now, and asks to confirm it when it can be saved.</summary>
    private PageResult Review()
    {
        if (Form is not { From: { } from, Found: { } found })
            return Page();

        HashSet<int> ticked = [.. LocationIds];
        int listed = found.Locations.Count(item => ticked.Contains(item.Location.Id));
        if (ticked.Count == 0)
            ModelState.AddModelError(nameof(LocationIds), "Tick at least one Location.");
        else if (listed < ticked.Count)
        {
            ErrorMessage = $"Nothing was reassigned, because {TransferAreasModel.CountLocations(ticked.Count - listed)} " +
                $"that {(ticked.Count - listed == 1 ? "was" : "were")} ticked can no longer be reassigned from {from.Name} " +
                "with this filter. Check the rest below.";
        }

        if (!IsBatchName(BatchName))
            ModelState.AddModelError(
                nameof(BatchName), $"Enter a name for the batch of up to {BatchLimits.MaxNameLength} characters.");

        RepDto? to = Form.Reps.FirstOrDefault(rep => rep.Id == ToRepId);
        if (to is null)
            ModelState.AddModelError(nameof(ToRepId), string.IsNullOrEmpty(ToRepId)
                ? "Choose who gets the Locations."
                : "This person is no longer a rep. Choose someone else.");
        else if (to.Id == from.Id)
            ModelState.AddModelError(nameof(ToRepId), "Choose two different reps.");

        if (Visits != OpenVisitQuestion.Move && !CanLeaveVisits)
        {
            Visits = OpenVisitQuestion.Move;
            ErrorMessage ??= $"Nothing was reassigned, because {from.Name} is no longer a rep. Their open visits can only move.";
        }

        if (ModelState.IsValid && listed == ticked.Count)
            To = to;
        return Page();
    }

    /// <summary>Reads the form. Returns what to answer instead of the page when that fails.</summary>
    private async Task<IActionResult?> LoadFormAsync(CancellationToken cancellationToken)
    {
        PlaceKeyDto? area = string.IsNullOrEmpty(Area) ? null : PlaceKeyDto.Parse(Area);
        if (!ModelState.IsValid || (!string.IsNullOrEmpty(Area) && area is not { Level: "County" or "Town" }))
            return BadRequest();

        ApiCallResult<BatchFormDto> result = await ReadAccessAsync(api.FindBatchLocationsAsync(
            FromRepId,
            new LocationFilterDto(
                Search,
                area is { Level: "County" } ? area.Id : null,
                area is { Level: "Town" } ? area.Id : null,
                ProfileId,
                TypeId),
            cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Form = result.Value;
        return null;
    }
}
