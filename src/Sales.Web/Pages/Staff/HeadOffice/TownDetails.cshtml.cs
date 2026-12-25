using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Shows one town and sets its position, which reps' readings at its locations are compared with.</summary>
public sealed class TownDetailsModel(HeadOfficeGeographyClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int TownId { get; set; }

    /// <summary>The position as a map shows it. Empty for a town whose position is not known.</summary>
    [BindProperty, StringLength(100)] public string? Position { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    public TownDetailsDto Details { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        IActionResult page = await ShowAsync(cancellationToken);
        Position = Details?.Position?.ToString();
        return page;
    }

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

    private async Task<IActionResult> ShowAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<TownDetailsDto> result = await ReadAccessAsync(api.GetTownAsync(TownId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Details = result.Value;
        return Page();
    }
}
