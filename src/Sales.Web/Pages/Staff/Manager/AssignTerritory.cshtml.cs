using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <param name="Place">The place to start with, or null when the rep only holds parts of it.</param>
public sealed record TransferOffer(string RepId, string RepName, string? Place);

/// <summary>
///     Assigns a rep to one place in two steps: choosing a rep opens this page with the impact of the
///     assignment, and only confirming it changes anything.
/// </summary>
[RequestFormLimits(ValueCountLimit = 2 * BatchLimits.MaxLocations + 100)]
public sealed class AssignTerritoryModel(ManagerClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public string Level { get; set; } = string.Empty;

    [BindProperty(SupportsGet = true)] public int Id { get; set; }

    /// <summary>The chosen rep.</summary>
    [BindProperty(SupportsGet = true)] public string? RepId { get; set; }

    /// <summary>The moves that the page showed, sent back so that nothing else is moved.</summary>
    [BindProperty] public List<ExpectedMoveDto> Moving { get; set; } = [];

    /// <summary>What happens to the open visits there. Null when there were none to ask about.</summary>
    [BindProperty] public string? Visits { get; set; }

    /// <summary>The locations whose open visits stay with the rep who loses them, when the manager chooses for each.</summary>
    [BindProperty] public List<int> LeaveVisitsAt { get; set; } = [];

    public string? ErrorMessage { get; private set; }

    public AssignmentFormDto Form { get; private set; } = null!;

    public CoveredPlaceDto Place => Form.Path[^1];

    /// <summary>Whether the chosen rep is assigned to this very place, rather than through a broader one.</summary>
    public bool IsAssignedAlready => Place.IsAssignedDirectly && Place.Owner?.RepId == Form.Rep?.Id;

    /// <summary>
    ///     Asks about the open visits. Null when no rep loses a location. Those that move follow this place, so they all
    ///     come from one rep.
    /// </summary>
    public OpenVisitQuestion? VisitQuestion =>
        Form is { Rep: { } to, Impact: { } impact } && Array.Find(impact.Moving, move => move.RepId is not null) is { } from
            ? new OpenVisitQuestion(
                from.RepName!, to.Name, impact.Visits, Array.Exists(Form.Reps, rep => rep.Id == from.RepId), Visits, LeaveVisitsAt)
            : null;

    /// <summary>Another rep who holds this place, when it can be transferred instead. A single location has no parts.</summary>
    public EffectiveOwnerDto? HeldByAnother =>
        !Place.IsLocation && Place.Owner is { } owner && owner.RepId != Form.Rep?.Id ? owner : null;

    /// <summary>The reps who own something here that the chosen rep could be given instead of being turned away.</summary>
    public IReadOnlyList<TransferOffer> Transfers =>
    [
        .. HeldByAnother is { } holder
            ? [new TransferOffer(holder.RepId, holder.RepName, new PlaceKeyDto(Place.Level, Place.Id).ToString())]
            : Array.Empty<TransferOffer>(),
        .. (Form.Impact?.Excepted ?? [])
            .Where(excepted => excepted.RepId != Form.Rep?.Id && excepted.RepId != HeldByAnother?.RepId)
            .Select(excepted => new TransferOffer(excepted.RepId!, excepted.RepName!, null))
    ];

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        ModelState.IsValid ? LoadAsync(cancellationToken) : Task.FromResult<IActionResult>(BadRequest());

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || RepId is null || !OpenVisitQuestion.IsAnswer(Visits))
            return BadRequest();

        ApiCallResult<AssignedPlaceDto> result = await ReadAccessAsync(
            api.AssignTerritoryAsync(
                Level, Id, RepId, Moving, OpenVisitQuestion.ToAnswer(Visits, LeaveVisitsAt), cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ErrorMessage = "The Locations or their owners have changed, so nothing was assigned. Check the new impact below.";
            return await LoadAsync(cancellationToken);
        }

        // Someone who has just stopped being a rep. Loading the page again says so.
        if (result.StatusCode == HttpStatusCode.BadRequest)
            return await LoadAsync(cancellationToken);

        if (result.Value is not { } assigned)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Assigned {assigned.Path[^1].Name} to {assigned.Rep.Name}.";
        return RedirectToPage("./Territories", TerritoriesModel.RouteTo(assigned.Path[..^1]));
    }

    private protected override async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<AssignmentFormDto> result = await ReadAccessAsync(
            api.GetAssignmentAsync(Level, Id, RepId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Form = result.Value;
        if (!string.IsNullOrEmpty(RepId) && Form.Rep is null)
            ModelState.AddModelError(nameof(RepId), "This person is no longer a rep. Choose someone else.");
        else if (Visits is OpenVisitQuestion.Leave or OpenVisitQuestion.Choose && VisitQuestion is { CanLeave: false } question)
            ErrorMessage ??= $"Nothing was assigned, because {question.From} is no longer a rep. Their open visits can only move.";
        return Page();
    }
}
