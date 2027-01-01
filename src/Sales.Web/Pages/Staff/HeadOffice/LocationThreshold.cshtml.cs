using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     Sets, changes or removes the Low Stock Threshold that one Location has of its own for one product, beside what
///     its Location Profiles ask for.
/// </summary>
public sealed class LocationThresholdModel(HeadOfficeCustomerClient api) : StaffDataPageModel
{
    [FromRoute] public int CustomerId { get; set; }

    [FromRoute] public int LocationId { get; set; }

    [FromRoute] public Guid ProductId { get; set; }

    /// <summary>Text with a decimal point, whatever the server's language is.</summary>
    [BindProperty] public string? Threshold { get; set; }

    /// <summary>The unit that the form asked for the threshold in.</summary>
    [BindProperty] public string? Unit { get; set; }

    /// <summary>The Location's own threshold when the form opened, as text. Empty when it had none.</summary>
    [BindProperty] public string? SeenThreshold { get; set; }

    /// <summary>The unit of <see cref="SeenThreshold" />.</summary>
    [BindProperty] public string? SeenUnit { get; set; }

    public string? ErrorMessage { get; private set; }

    public LocationThresholdDetailsDto Details { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        IActionResult page = await ShowAsync(cancellationToken);
        if (Details is null)
            return page;

        See(Details.Threshold.Own);

        // One in a unit that the product no longer has must be entered again.
        if (!Details.Threshold.IsOutOfUse)
            Threshold = SeenThreshold;
        return page;
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();
        if (ThresholdForm.Read(Threshold, Unit, out string problem) is { } threshold)
            return await SaveAsync(threshold, cancellationToken);

        ModelState.AddModelError(nameof(Threshold), problem);
        return await ShowAsync(cancellationToken);
    }

    public async Task<IActionResult> OnPostRemoveAsync(CancellationToken cancellationToken) =>
        ModelState.IsValid ? await SaveAsync(null, cancellationToken) : BadRequest();

    private async Task<IActionResult> SaveAsync(decimal? threshold, CancellationToken cancellationToken)
    {
        OwnThresholdDto? seen = Units.Read(SeenThreshold) is { } level && SeenUnit is not null
            ? new OwnThresholdDto(level, SeenUnit)
            : null;
        ApiCallResult<SavedThresholdDto> result = await ReadAccessAsync(api.SetLocationThresholdAsync(
            CustomerId, LocationId, ProductId, threshold, Unit ?? Units.Each, seen, cancellationToken));
        if (result.StatusCode == HttpStatusCode.PreconditionFailed)
        {
            ModelState.AddModelError(nameof(Threshold), ThresholdForm.UnitChanged);
            return await ShowAsync(cancellationToken);
        }

        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            IActionResult page = await ShowAsync(cancellationToken);
            if (Details is null)
                return page;

            See(Details.Threshold.Own);
            ErrorMessage = "Someone else changed this threshold while you had the page open, so nothing was saved. " +
                $"For this Location it is now: {Details.Threshold.OwnText}.";
            return page;
        }

        if (result.Value is null || await ShowAsync(cancellationToken) is not { } saved || Details is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        string product = Details.Threshold.Product.Name;
        StatusMessage = threshold is null
            ? $"{product} follows the Location Profiles again: {Details.Threshold.ProfileText}."
            : $"The Low Stock Threshold for {product} here is {Details.Threshold.ThresholdText}.";
        return RedirectToPage("./LocationDetails", new { CustomerId, LocationId });
    }

    private void See(OwnThresholdDto? own) =>
        (SeenThreshold, SeenUnit) = (own is null ? null : Units.Format(own.Threshold), own?.Unit);

    private async Task<IActionResult> ShowAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<LocationThresholdDetailsDto> result = await ReadAccessAsync(
            api.GetLocationThresholdAsync(CustomerId, LocationId, ProductId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Details = result.Value;
        return Page();
    }
}
