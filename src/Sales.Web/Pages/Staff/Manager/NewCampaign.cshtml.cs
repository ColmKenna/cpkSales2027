using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>A visit that the campaign would create.</summary>
/// <param name="AssignsLocation">Whether the rep becomes the location's Primary Rep, because it has none.</param>
public sealed record PlannedCampaignVisit(CampaignLocationDto Location, CampaignRepDto Rep, bool AssignsLocation);

/// <summary>
///     Creates a Visit Campaign: filter the locations, settle who visits each, say when and why, check it and confirm.
///     Nothing changes before that.
/// </summary>
[RequestFormLimits(ValueCountLimit = 3 * CampaignRules.MaxLocations + 100)]
public sealed class NewCampaignModel(ManagerClient api) : StaffDataPageModel
{
    /// <summary>The value of <see cref="Area" /> for what the manager looks after.</summary>
    public const string MyArea = "Mine";

    public sealed class OutcomeInput
    {
        public string? Name { get; set; }
        public bool Completes { get; set; }
    }

    [BindProperty(SupportsGet = true), StringLength(CustomerDirectory.MaxNameLength)]
    public string? Search { get; set; }

    /// <summary>The region or county to filter by, such as "County-5", or <see cref="MyArea" />.</summary>
    [BindProperty(SupportsGet = true)] public string? Area { get; set; }

    [BindProperty(SupportsGet = true)] public int? ProfileId { get; set; }

    [BindProperty(SupportsGet = true)] public int? TypeId { get; set; }

    /// <summary>What the campaign is about, which decides whose Specialists make the visits.</summary>
    [BindProperty(SupportsGet = true)] public int? BrandId { get; set; }

    /// <summary>The ticked locations. Those that need a Primary Rep first are in once one is chosen.</summary>
    [BindProperty] public List<int> LocationIds { get; set; } = [];

    /// <summary>
    ///     Who visits, by location, where the manager can choose. It has a name because a form without any would otherwise
    ///     be read as if all its fields were locations.
    /// </summary>
    [BindProperty(Name = nameof(RepIds))] public Dictionary<int, string?> RepIds { get; set; } = [];

    /// <summary>The locations that the manager confirmed a new Primary Rep for.</summary>
    [BindProperty] public List<int> AssignIds { get; set; } = [];

    /// <summary>Who visits where there are several Specialists and none was chosen.</summary>
    [BindProperty] public string? RestSpecialistId { get; set; }

    /// <summary>Who becomes the Primary Rep of every location that has none and that nobody was chosen for.</summary>
    [BindProperty] public string? RestOwnerId { get; set; }

    /// <summary>Tells this campaign from others, so that confirming twice creates it once.</summary>
    [BindProperty] public Guid Key { get; set; }

    [BindProperty] public string? CampaignName { get; set; }

    [BindProperty] public DateOnly? StartsOn { get; set; }

    [BindProperty] public DateOnly? EndsOn { get; set; }

    [BindProperty] public string? Reason { get; set; }

    [BindProperty] public int? ReasonTypeId { get; set; }

    [BindProperty] public List<OutcomeInput> Outcomes { get; set; } = [];

    public string? ErrorMessage { get; private set; }

    public CampaignFormDto Form { get; private set; } = null!;

    /// <summary>What to confirm, or null while something is missing.</summary>
    public IReadOnlyList<PlannedCampaignVisit>? Plan { get; private set; }

    /// <summary>The outcomes that have a name.</summary>
    public IReadOnlyList<CampaignOutcomeDto> EnteredOutcomes =>
    [
        .. Outcomes.Where(outcome => !string.IsNullOrWhiteSpace(outcome.Name))
            .Select(outcome => new CampaignOutcomeDto(outcome.Name!.Trim(), outcome.Completes))
    ];

    /// <summary>The campaign's name and reason as everybody will read them.</summary>
    public CampaignDto About => new(
        0,
        CampaignName!.Trim(),
        string.IsNullOrWhiteSpace(Reason) ? null : Reason.Trim(),
        Array.Find(Form.Choices.ReasonTypes, type => type.Id == ReasonTypeId));

    private bool IsReasonTypeGone =>
        ReasonTypeId is not null && !Array.Exists(Form.Choices.ReasonTypes, type => type.Id == ReasonTypeId);

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (await LoadFormAsync(cancellationToken) is { } failure)
            return failure;

        Key = Guid.NewGuid();
        StartsOn = Form.Choices.Today;
        LocationIds = [.. Form.Choices.Locations.Where(item => !item.NeedsOwner).Select(item => item.Location.Id)];
        Outcomes =
        [
            new OutcomeInput { Name = "Pitched — accepted", Completes = true },
            new OutcomeInput { Name = "Pitched — declined", Completes = true },
            new OutcomeInput { Name = "Decision maker not there" }
        ];
        return Page();
    }

    /// <summary>Asks to confirm what was entered.</summary>
    public async Task<IActionResult> OnPostPreviewAsync(CancellationToken cancellationToken) =>
        await LoadFormAsync(cancellationToken) ?? Review();

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || Key == Guid.Empty || string.IsNullOrWhiteSpace(CampaignName) ||
            StartsOn is null || EndsOn is null || LocationIds.Count is 0 or > CampaignRules.MaxLocations ||
            LocationIds.Exists(id => string.IsNullOrEmpty(RepIds.GetValueOrDefault(id))))
            return BadRequest();

        ApiCallResult<SavedCampaignDto> result = await ReadAccessAsync(api.CreateCampaignAsync(
            new NewCampaignDto(
                Key,
                CampaignName,
                StartsOn.Value,
                EndsOn.Value,
                Reason,
                ReasonTypeId,
                EnteredOutcomes,
                BrandId,
                [
                    .. LocationIds.Distinct().Select(id =>
                        new NewCampaignVisitDto(id, RepIds[id]!, AssignIds.Contains(id)))
                ]),
            cancellationToken));
        if (result.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest)
        {
            if (await LoadFormAsync(cancellationToken) is { } failure)
                return failure;

            // Their reps lost them since, which is no choice of a new one.
            foreach (CampaignLocationDto item in Form.Choices.Locations)
                if (item.NeedsOwner && !AssignIds.Contains(item.Location.Id))
                    RepIds.Remove(item.Location.Id);
            ErrorMessage = IsReasonTypeGone
                ? "Nothing was created, because the Due Reason Type can't be chosen any more. Choose another, or none."
                : "Nothing was created, because the Locations or their reps have changed. Check them again.";
            return Review();
        }

        if (result.Value is not { } saved)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Created {AbsenceVisitsModel.CountVisits(LocationIds.Distinct().Count())}. " +
            "The reps can see them now.";
        return RedirectToPage("./CampaignDetails", new { id = saved.Id });
    }

    /// <summary>Checks what was entered against the locations as they are now, and asks to confirm it when it can be saved.</summary>
    private PageResult Review()
    {
        HashSet<int> ticked = [.. LocationIds];
        int lost = ticked.Count(id => !Array.Exists(Form.Choices.Locations, item => item.Location.Id == id));
        if (lost > 0)
            ErrorMessage ??= $"{TransferAreasModel.CountLocations(lost)} that {(lost == 1 ? "was" : "were")} ticked " +
                $"{(lost == 1 ? "is" : "are")} no longer in the list. Check the rest below.";

        List<PlannedCampaignVisit> plan = PlanVisits(ticked);
        CheckDetails();
        if (ModelState.IsValid && lost == 0)
            Plan = plan;
        return Page();
    }

    /// <summary>
    ///     Settles who visits each location, and marks the form when that can't be done for one of the ticked ones or when
    ///     there is none.
    /// </summary>
    private List<PlannedCampaignVisit> PlanVisits(HashSet<int> ticked)
    {
        List<PlannedCampaignVisit> plan = [];
        int undecided = 0;
        foreach (CampaignLocationDto item in Form.Choices.Locations)
        {
            int id = item.Location.Id;
            if (string.IsNullOrEmpty(RepIds.GetValueOrDefault(id)))
            {
                if (item.NeedsOwner)
                    RepIds[id] = RestOwnerId;
                else if (item.NeedsChoice && item.Choices.Any(rep => rep.Id == RestSpecialistId))
                    RepIds[id] = RestSpecialistId;
            }

            if (FindRep(item) is { } rep)
            {
                if (item.NeedsOwner || ticked.Contains(id))
                    plan.Add(new PlannedCampaignVisit(item, rep, item.NeedsOwner));
            }
            else if (!item.NeedsOwner && ticked.Contains(id))
            {
                undecided++;
            }
        }

        // They are chosen for each location now, where the manager can still change one.
        (RestSpecialistId, RestOwnerId) = (null, null);

        if (undecided > 0)
            ModelState.AddModelError(nameof(RepIds), $"Choose who visits {TransferAreasModel.CountLocations(undecided)}, " +
                "or untick them.");
        else if (plan.Count == 0)
            ModelState.AddModelError(nameof(LocationIds), "Tick at least one Location.");
        return plan;
    }

    /// <summary>Marks what the campaign says that can't be saved as it is: its name, days, reason and outcomes.</summary>
    private void CheckDetails()
    {
        if (string.IsNullOrWhiteSpace(CampaignName) || CampaignName.Trim().Length > CampaignRules.MaxNameLength)
            ModelState.AddModelError(
                nameof(CampaignName), $"Enter a name for the campaign of up to {CampaignRules.MaxNameLength} characters.");
        if (CampaignRules.FindWindowProblem(StartsOn, EndsOn, Form.Choices.Today) is { } windowProblem)
            ModelState.AddModelError(nameof(EndsOn), windowProblem);
        if (Reason?.Trim().Length > CampaignRules.MaxReasonLength)
            ModelState.AddModelError(nameof(Reason), $"Use at most {CampaignRules.MaxReasonLength} characters.");
        if (IsReasonTypeGone)
            ModelState.AddModelError(nameof(ReasonTypeId), "Choose a type from the list.");
        if (Outcomes.Exists(outcome => outcome.Completes && string.IsNullOrWhiteSpace(outcome.Name)))
            ModelState.AddModelError(nameof(Outcomes), "Enter a name for each outcome that completes the visit.");
        else if (CampaignRules.FindOutcomesProblem(
                     [.. EnteredOutcomes.Select(o => ((string?)o.Name, o.CompletesVisit))]) is { } outcomesProblem)
            ModelState.AddModelError(nameof(Outcomes), outcomesProblem);
    }

    /// <summary>Who visits a location: who the manager chose, or who usually would. Null while they have to choose.</summary>
    public CampaignRepDto? FindRep(CampaignLocationDto item)
    {
        string? chosen = RepIds.GetValueOrDefault(item.Location.Id);
        return item.NeedsOwner
            ? Array.Find(Form.Reps, rep => rep.Id == chosen) is { } owner ? new CampaignRepDto(owner.Id, owner.Name, true) : null
            : item.Choices.FirstOrDefault(rep => rep.Id == chosen) ?? item.UsualRep;
    }

    /// <summary>Reads the form. Returns what to answer instead of the page when that fails.</summary>
    private async Task<IActionResult?> LoadFormAsync(CancellationToken cancellationToken)
    {
        bool isMine = Area == MyArea;
        PlaceKeyDto? area = isMine || string.IsNullOrEmpty(Area) ? null : PlaceKeyDto.Parse(Area);
        if (!ModelState.IsValid ||
            (!isMine && !string.IsNullOrEmpty(Area) && area is not { Level: "Region" or "County" }))
            return BadRequest();

        ApiCallResult<CampaignFormDto> result = await ReadAccessAsync(api.FindCampaignLocationsAsync(
            new CampaignFilterDto(
                Search,
                isMine,
                area is { Level: "Region" } ? area.Id : null,
                area is { Level: "County" } ? area.Id : null,
                ProfileId,
                TypeId,
                BrandId),
            cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Form = result.Value;
        return null;
    }
}
