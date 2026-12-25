using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     Shows one town and sets its position, which reps' readings at its locations are compared with. A town that
///     nothing depends on can be deleted, and any other can only be archived. Both take two steps: the page asks first,
///     and only the answer changes anything.
/// </summary>
public sealed class TownDetailsModel(HeadOfficeGeographyClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int TownId { get; set; }

    /// <summary>The position as a map shows it. Empty for a town whose position is not known.</summary>
    [BindProperty, StringLength(100)] public string? Position { get; set; }

    /// <summary>Whether to ask about archiving or deleting the town.</summary>
    [BindProperty(SupportsGet = true)] public bool Confirm { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    public TownDetailsDto Details { get; private set; } = null!;

    public bool IsConfirmingDelete => Confirm && Details.CanDelete;

    public bool IsConfirmingArchive => Confirm && Details is { CanDelete: false, IsArchived: false };

    public string UsageText => Details.LocationCount switch
    {
        0 => "It has no Locations.",
        1 => "It has 1 Location.",
        var count => $"It has {count} Locations."
    };

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => ShowSavedAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        PositionDto? position = null;
        if (ModelState.IsValid && !string.IsNullOrWhiteSpace(Position))
        {
            position = PositionDto.Parse(Position);
            if (position is null)
                ModelState.AddModelError(nameof(Position),
                    "Enter the latitude, a comma and the longitude, such as 52.9329, -6.2244.");
        }

        if (!ModelState.IsValid)
            return await ShowAsync(cancellationToken);

        ApiCallResult<TownDetailsDto> result = await ReadAccessAsync(
            api.SetTownPositionAsync(TownId, position, cancellationToken));
        if (result.Value is not { } saved)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = saved.Position is null ? "Removed the position." : $"Saved the position {saved.Position}.";
        return RedirectToPage(new { TownId });
    }

    public Task<IActionResult> OnPostArchiveAsync(CancellationToken cancellationToken) =>
        SetArchivedAsync(true, town => $"Archived {town}.", cancellationToken);

    public Task<IActionResult> OnPostUnarchiveAsync(CancellationToken cancellationToken) =>
        SetArchivedAsync(false, town => $"{town} is active again.", cancellationToken);

    public async Task<IActionResult> OnPostDeleteAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<TownDetailsDto> result = await ReadAccessAsync(api.DeleteTownAsync(TownId, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ErrorMessage = "This town has just come into use, so it was not deleted.";
            return await ShowSavedAsync(cancellationToken);
        }

        if (result.Value is not { } deleted)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Deleted {deleted.Town.Name}.";
        return RedirectToPage("./Geography", new { deleted.RegionId, deleted.CountyId });
    }

    private async Task<IActionResult> SetArchivedAsync(
        bool isArchived, Func<string, string> describe, CancellationToken cancellationToken)
    {
        ApiCallResult<TownDetailsDto> result = await ReadAccessAsync(
            api.SetTownArchivedAsync(TownId, isArchived, cancellationToken));
        if (result.Value is not { } saved)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = describe(saved.Town.Name);
        return RedirectToPage(new { TownId });
    }

    private async Task<IActionResult> ShowSavedAsync(CancellationToken cancellationToken)
    {
        IActionResult page = await ShowAsync(cancellationToken);
        Position = Details?.Position?.ToString();
        return page;
    }

    private async Task<IActionResult> ShowAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<TownDetailsDto> result = await ReadAccessAsync(api.GetTownAsync(TownId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Details = result.Value;
        return Page();
    }
}
