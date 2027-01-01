using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>
///     Moves areas from one rep to another: choose the two reps, tick what goes, check the impact and confirm. Nothing
///     changes before that.
/// </summary>
[RequestFormLimits(ValueCountLimit = 2 * BatchLimits.MaxLocations + 100)]
public sealed class TransferAreasModel(ManagerClient api) : StaffDataPageModel
{
    /// <summary>Who has the areas now.</summary>
    [BindProperty(SupportsGet = true)] public string? FromRepId { get; set; }

    /// <summary>Who gets them.</summary>
    [BindProperty(SupportsGet = true)] public string? ToRepId { get; set; }

    /// <summary>The ticked places, such as "County-5".</summary>
    [BindProperty(SupportsGet = true)] public List<string> Places { get; set; } = [];

    /// <summary>What the page showed, sent back so that nothing else is moved.</summary>
    [BindProperty] public int AgreedLocations { get; set; }

    [BindProperty] public List<int> AgreedRegionIds { get; set; } = [];

    /// <summary>What happens to the open visits there. Null when there were none to ask about.</summary>
    [BindProperty] public string? Visits { get; set; }

    /// <summary>The locations whose open visits stay with the first rep, when the manager chooses for each.</summary>
    [BindProperty] public List<int> LeaveVisitsAt { get; set; } = [];

    public string? ErrorMessage { get; private set; }

    public TransferFormDto Form { get; private set; } = null!;

    private bool CanLeaveVisits => Array.Exists(Form.Reps, rep => rep.Id == Form.From?.Id);

    public OpenVisitQuestion AskAboutVisits(TransferImpactDto impact) =>
        new(Form.From!.Name, Form.To!.Name, impact.Visits, CanLeaveVisits, Visits, LeaveVisitsAt);

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    /// <summary>Shows the impact. A POST, because the ticked places can be too many for an address.</summary>
    public Task<IActionResult> OnPostPreviewAsync(CancellationToken cancellationToken)
    {
        if (Places.Count == 0)
            ModelState.AddModelError(nameof(Places), "Tick at least one area.");
        return LoadAsync(cancellationToken);
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || FromRepId is null || ToRepId is null || FromRepId == ToRepId || Places.Count == 0 ||
            ReadPlaces() is not { } places || !OpenVisitQuestion.IsAnswer(Visits))
            return BadRequest();

        ApiCallResult<RepDto> result = await ReadAccessAsync(api.TransferAsync(
            FromRepId,
            ToRepId,
            places,
            new AgreedTransferDto(AgreedLocations, [.. AgreedRegionIds]),
            OpenVisitQuestion.ToAnswer(Visits, LeaveVisitsAt),
            cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ErrorMessage = "The areas or their owners have changed, so nothing was transferred. Check them below.";
            return await LoadAsync(cancellationToken);
        }

        // Someone who has just stopped being a rep. Loading the page again says so.
        if (result.StatusCode == HttpStatusCode.BadRequest)
            return await LoadAsync(cancellationToken);

        if (result.Value is not { } to)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = AgreedLocations == 0
            ? $"The areas now belong to {to.Name}. They have no Locations yet."
            : $"Transferred {CountLocations(AgreedLocations)} to {to.Name}.";
        return RedirectToPage("./TransferAreas", new { FromRepId, ToRepId });
    }

    public static string CountLocations(int count) => count == 1 ? "1 Location" : $"{count} Locations";

    public bool IsTicked(HeldAreaDto area) => Places.Contains(area.Place.ToString());

    /// <summary>Whether anything inside the area is ticked, so that it has to be open.</summary>
    public bool HasTickedPart(HeldAreaDto area) => area.Parts.Any(part => IsTicked(part) || HasTickedPart(part));

    private protected override async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        if (ReadPlaces() is not { } places)
            return BadRequest();

        ApiCallResult<TransferFormDto> result = await ReadAccessAsync(
            api.PreviewTransferAsync(FromRepId, ToRepId, places, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Form = result.Value;
        if (!string.IsNullOrEmpty(ToRepId) && Form.To is null)
            ModelState.AddModelError(nameof(ToRepId), "This person is no longer a rep. Choose someone else.");
        else if (Form.From is not null && Form.From.Id == Form.To?.Id)
            ModelState.AddModelError(nameof(ToRepId), "Choose two different reps.");
        else if (Places.Count > 0 && Form is { From: { } from, To: not null, Impact: null })
            ErrorMessage ??= $"{from.Name} no longer holds everything that was ticked. Choose again.";
        else if (Visits is OpenVisitQuestion.Leave or OpenVisitQuestion.Choose && Form.From is { } gone && !CanLeaveVisits)
            ErrorMessage ??= $"Nothing was transferred, because {gone.Name} is no longer a rep. Their open visits can only move.";
        return Page();
    }

    private List<PlaceKeyDto>? ReadPlaces()
    {
        List<PlaceKeyDto?> places = Places.ConvertAll(PlaceKeyDto.Parse);
        return places.Contains(null) ? null : places.ConvertAll(place => place!);
    }
}
