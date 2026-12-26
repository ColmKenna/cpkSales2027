using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     Sets, changes or removes the Low Stock Threshold that a Location Profile has for one product. When Locations have
///     the profile, the page first says how many are affected, and only the answer saves.
/// </summary>
public sealed class LocationProfileThresholdModel(HeadOfficeLocationProfileClient api) : StaffDataPageModel
{
    [FromRoute] public int ProfileId { get; set; }

    [FromRoute] public Guid ProductId { get; set; }

    /// <summary>Text with a decimal point, whatever the server's language is.</summary>
    [BindProperty] public string? Threshold { get; set; }

    /// <summary>The unit that the form asked for the threshold in.</summary>
    [BindProperty] public string? Unit { get; set; }

    /// <inheritdoc cref="LocationProfileDetailsModel.ExpectedLocations" />
    [BindProperty] public int? ExpectedLocations { get; set; }

    /// <inheritdoc cref="LocationProfileDetailsModel.ExpectedAffected" />
    [BindProperty] public int? ExpectedAffected { get; set; }

    /// <summary>Shown by the profile's page, which saving leads back to.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public LocationProfileThresholdDto Details { get; private set; } = null!;

    /// <summary>Null when there is nothing to ask.</summary>
    public LocationImpact? Impact { get; private set; }

    /// <summary>The threshold to ask about, or null when the question is about removing it.</summary>
    public decimal? ToConfirm { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        IActionResult page = await ShowAsync(cancellationToken);

        // One in a unit that the product no longer has must be entered again.
        if (Details?.Threshold is { IsOutOfUse: false, Threshold: { } saved })
            Threshold = Units.Format(saved);
        return page;
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        bool isEach = Unit == Units.Each;
        if (Units.Read(Threshold) is not { } threshold || !LocationProfileRules.IsThreshold(threshold, isWhole: isEach))
        {
            ModelState.AddModelError(nameof(Threshold), isEach
                ? $"Enter a whole number from 1 to {CallLimits.MaxOrderQuantity}."
                : $"Enter a number above zero and up to {CallLimits.MaxOrderQuantity}, such as 2.5.");
            return await ShowAsync(cancellationToken);
        }

        return await SaveAsync(threshold, cancellationToken);
    }

    public async Task<IActionResult> OnPostRemoveAsync(CancellationToken cancellationToken) =>
        ModelState.IsValid ? await SaveAsync(null, cancellationToken) : BadRequest();

    private async Task<IActionResult> SaveAsync(decimal? threshold, CancellationToken cancellationToken)
    {
        // The first attempt expects no Location to have the profile. It is refused when one does, and then the page asks.
        var expected = new LocationProfileImpactDto(ExpectedLocations ?? 0, ExpectedAffected ?? 0);
        ApiCallResult<SavedThresholdDto> result = await ReadAccessAsync(api.SetThresholdAsync(
            ProfileId, ProductId, threshold, Unit ?? Units.Each, expected, cancellationToken));
        if (result.StatusCode == HttpStatusCode.PreconditionFailed)
        {
            ModelState.AddModelError(nameof(Threshold),
                "Someone else changed the unit of this product while you had the page open, so nothing was saved. " +
                "Enter the threshold in the unit shown now.");
            return await ShowAsync(cancellationToken);
        }

        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ApiCallResult<LocationProfileImpactDto> preview = await ReadAccessAsync(
                api.PreviewThresholdAsync(ProfileId, ProductId, threshold, cancellationToken));
            if (preview.Value is not { } impact)
                return StaffAccessFilter.Failure(preview.StatusCode);

            IActionResult page = await ShowAsync(cancellationToken);
            ToConfirm = threshold;
            if (Details is not null)
                Impact = new LocationImpact(Details.Profile.Name, impact, HasChanged: ExpectedLocations is not null);
            return page;
        }

        if (result.Value is null || await ShowAsync(cancellationToken) is not { } saved || Details is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        string product = Details.Threshold.Product.Name;
        StatusMessage = threshold is null
            ? $"Removed the Low Stock Threshold for {product}."
            : $"The Low Stock Threshold for {product} is {Details.Threshold.ThresholdText}.";
        return RedirectToPage("./LocationProfileDetails", new { ProfileId });
    }

    private async Task<IActionResult> ShowAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<LocationProfileThresholdDto> result = await ReadAccessAsync(
            api.GetThresholdAsync(ProfileId, ProductId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Details = result.Value;
        return Page();
    }
}
