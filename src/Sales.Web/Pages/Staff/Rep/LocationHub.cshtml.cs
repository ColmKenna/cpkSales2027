using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>One location, for a rep that it is or was assigned to.</summary>
public sealed class LocationHubModel(RepClient api) : ClosurePageModel
{
    private const string ClosedMeanwhile =
        "This Location was closed for good while you had this page open, so its position stays as it was.";

    [BindProperty(SupportsGet = true)] public int LocationId { get; set; }

    /// <summary>Set by the pages that record a call or submit an order.</summary>
    [TempData] public string? StatusMessage { get; set; }

    /// <summary>Set by the page that builds an order, when it can no longer be changed.</summary>
    [TempData] public string? ProblemMessage { get; set; }

    /// <summary>What happened to the location's position.</summary>
    [TempData] public string? PositionMessage { get; set; }

    public RepLocationDto Hub { get; private set; } = null!;

    /// <summary>The reading to ask about, because it is far from where the location should be.</summary>
    public PositionReadingDto? ToConfirm { get; private set; }

    /// <summary>How far away <see cref="ToConfirm" /> is.</summary>
    public FarReadingDto? Far { get; private set; }

    /// <summary>Why a position was not saved.</summary>
    public string? PositionProblem { get; private set; }

    public override ClosureStateDto? Closure => Hub?.Closure;

    private protected override bool IsClosedForGood => Hub.Location.IsClosed;

    private protected override object LocationRoute => new { LocationId };

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    /// <summary>Saves what the rep's device read. One that is far away is saved only once the rep confirms it.</summary>
    /// <param name="latitude">A number as text with a decimal point, as the script writes it. So are the other two.</param>
    public async Task<IActionResult> OnPostPositionAsync(
        string? latitude, string? longitude, string? accuracy, bool isConfirmed, CancellationToken cancellationToken)
    {
        // The script fills these in, so they are missing when it could not run.
        if (PositionDto.ReadNumber(latitude) is not { } north || PositionDto.ReadNumber(longitude) is not { } east ||
            PositionDto.ReadNumber(accuracy) is not { } metres || !PositionRules.IsPosition(north, east) || !(metres >= 0))
            return await RefuseAsync("Your device did not give a position, so nothing was saved. Try again.");
        if (!PositionRules.IsAccurate(metres))
            return await RefuseAsync(
                "Your device could only tell roughly where you are, so nothing was saved. Turn on precise location for " +
                "this site, or move outside, and try again.");

        var reading = new PositionReadingDto(north, east, metres, isConfirmed);
        ApiCallResult<CapturedPositionDto> result = await ReadAccessAsync(
            api.CapturePositionAsync(LocationId, reading, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
            return await RefuseAsync(ClosedMeanwhile);
        if (result.Value is not { } captured)
            return StaffAccessFilter.Failure(result.StatusCode);

        if (captured.Far is not null)
        {
            (ToConfirm, Far) = (reading, captured.Far);
            return await LoadAsync(cancellationToken);
        }

        PositionMessage = "Position saved.";
        return ShowPosition();

        Task<IActionResult> RefuseAsync(string problem)
        {
            PositionProblem = problem;
            return LoadAsync(cancellationToken);
        }
    }

    /// <summary>Goes back to the position before the one that the rep saw. Sending it twice is safe.</summary>
    public async Task<IActionResult> OnPostRevertAsync(int positionId, CancellationToken cancellationToken)
    {
        ApiCallResult<RevertedPositionDto> result = await ReadAccessAsync(
            api.RevertPositionAsync(LocationId, positionId, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            IActionResult page = await LoadAsync(cancellationToken);
            PositionProblem = page is PageResult && IsClosedForGood
                ? ClosedMeanwhile
                : "Someone set another position while you had this page open, so nothing changed. This is the position now.";
            return page;
        }

        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        PositionMessage = "The last position was taken back.";
        return ShowPosition();
    }

    private protected override Task<ApiCallResult<SavedClosureDto>> SetClosureAsync(
        ClosedDaysDto? days, ClosedDaysDto? replaces, CancellationToken cancellationToken) =>
        api.SetClosureAsync(LocationId, days, replaces, cancellationToken);

    private RedirectToPageResult ShowPosition() => RedirectToPage(null, null, new { LocationId }, "position");

    private protected override async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<RepLocationDto> result = await ReadAccessAsync(
            api.GetRepLocationAsync(LocationId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Hub = result.Value;
        return Page();
    }
}
