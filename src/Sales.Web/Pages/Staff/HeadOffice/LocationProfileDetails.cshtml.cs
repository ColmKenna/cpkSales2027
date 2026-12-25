using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     Shows one Location Profile, renames it and changes its visit defaults. When Locations have the profile, the page
///     first says how many are affected, and only the answer saves. Each product's threshold has its own page.
/// </summary>
public sealed class LocationProfileDetailsModel(
    HeadOfficeLocationProfileClient api, HeadOfficeCatalogClient catalog) : StaffDataPageModel
{
    internal const int MaxFound = 20;

    [BindProperty(SupportsGet = true)] public int ProfileId { get; set; }

    /// <summary>The SKU of the last product on the page before this one.</summary>
    [BindProperty(SupportsGet = true), StringLength(CatalogLimits.MaxSkuLength)]
    public string? After { get; set; }

    /// <summary>Words that the names and codes of the products to set a threshold for contain.</summary>
    [BindProperty(SupportsGet = true), StringLength(CatalogLimits.MaxNameLength)]
    public string? Find { get; set; }

    // Not marked as required, because the page's other form does not send it.
    [BindProperty, StringLength(LocationProfileRules.MaxNameLength)] public string? NewName { get; set; }

    /// <summary>The Visit Frequency as text, so that what cannot be read is not taken for no default.</summary>
    [BindProperty] public string? EveryWeeks { get; set; }

    /// <summary>The Visit Duration as text.</summary>
    [BindProperty] public string? Minutes { get; set; }

    /// <summary>How many Locations the reader was told have the profile. Null before that.</summary>
    [BindProperty] public int? ExpectedLocations { get; set; }

    /// <summary>How many Locations the reader was told are affected.</summary>
    [BindProperty] public int? ExpectedAffected { get; set; }

    /// <summary>Also set by the pages that add a profile and that change a threshold.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public LocationProfileDetailsDto Details { get; private set; } = null!;

    public ProductMatchesDto? Found { get; private set; }

    /// <summary>The visit defaults to ask about, or null when there is nothing to ask.</summary>
    public VisitDefaultsDto? ToConfirm { get; private set; }

    public LocationImpact? Impact { get; private set; }

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => ShowAsync(cancellationToken);

    public async Task<IActionResult> OnPostRenameAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(NewName))
            ModelState.AddModelError(nameof(NewName), "Enter a name.");
        if (!ModelState.IsValid)
            return await ShowAsync(cancellationToken);

        ApiCallResult<LocationProfileNameDto> result = await ReadAccessAsync(
            api.RenameProfileAsync(ProfileId, NewName!, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(NewName), "Another Location Profile already has this name.");
            return await ShowAsync(cancellationToken);
        }

        if (result.Value is not { } renamed)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Renamed to {renamed.Name}.";
        return RedirectToPage(new { ProfileId });
    }

    public async Task<IActionResult> OnPostVisitsAsync(CancellationToken cancellationToken)
    {
        int? everyWeeks = ReadNumber(EveryWeeks, nameof(EveryWeeks), LocationProfileRules.IsVisitEveryWeeks,
            $"Enter a whole number of weeks from 1 to {LocationProfileRules.MaxVisitEveryWeeks}, or leave this empty.");
        int? minutes = ReadNumber(Minutes, nameof(Minutes), LocationProfileRules.IsVisitMinutes,
            $"Enter a whole number of minutes from {LocationProfileRules.MinVisitMinutes} to " +
            $"{LocationProfileRules.MaxVisitMinutes}, or leave this empty.");
        if (!ModelState.IsValid)
            return await ShowAsync(cancellationToken);

        // The first attempt expects no Location to have the profile. It is refused when one does, and then the page asks.
        var expected = new LocationProfileImpactDto(ExpectedLocations ?? 0, ExpectedAffected ?? 0);
        ApiCallResult<VisitDefaultsDto> result = await ReadAccessAsync(
            api.SetVisitsAsync(ProfileId, everyWeeks, minutes, expected, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ApiCallResult<LocationProfileImpactDto> preview = await ReadAccessAsync(
                api.PreviewVisitsAsync(ProfileId, everyWeeks, minutes, cancellationToken));
            if (preview.Value is not { } impact)
                return StaffAccessFilter.Failure(preview.StatusCode);

            IActionResult page = await ShowAsync(cancellationToken);
            ToConfirm = new VisitDefaultsDto(everyWeeks, minutes);
            if (Details is not null)
                Impact = new LocationImpact(Details.Profile.Name, impact, HasChanged: ExpectedLocations is not null);
            return page;
        }

        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = "Saved the visit defaults.";
        return RedirectToPage(new { ProfileId });
    }

    private int? ReadNumber(string? text, string field, Func<int, bool> isAllowed, string problem)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        if (Units.Read(text) is { } number && decimal.IsInteger(number) && number is >= 0m and <= int.MaxValue &&
            isAllowed((int)number))
            return (int)number;

        ModelState.AddModelError(field, problem);
        return null;
    }

    private async Task<IActionResult> ShowAsync(CancellationToken cancellationToken)
    {
        if (ModelState.GetFieldValidationState(nameof(ProfileId)) == ModelValidationState.Invalid ||
            ModelState.GetFieldValidationState(nameof(After)) == ModelValidationState.Invalid ||
            ModelState.GetFieldValidationState(nameof(Find)) == ModelValidationState.Invalid)
            return BadRequest();

        ApiCallResult<LocationProfileDetailsDto> result = await ReadAccessAsync(
            api.GetProfileAsync(ProfileId, After, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        if (!string.IsNullOrWhiteSpace(Find))
        {
            // A product that nobody can order now may come back, and is still counted in a Stock Check.
            ApiCallResult<FoundProductsDto> found = await ReadAccessAsync(catalog.SearchProductsAsync(
                new ProductSearchDto(Find, null, null, null, IncludeUnavailable: true), null, MaxFound, cancellationToken));
            if (found.Value is null)
                return StaffAccessFilter.Failure(found.StatusCode);
            Found = found.Value.Products;
        }

        Details = result.Value;

        // What was typed stays only in the form that was sent.
        if (NewName is null)
            NewName = Details.Profile.Name;
        if (!ModelState.ContainsKey(nameof(EveryWeeks)))
        {
            EveryWeeks = Details.Profile.VisitEveryWeeks?.ToString(CultureInfo.InvariantCulture);
            Minutes = Details.Profile.VisitMinutes?.ToString(CultureInfo.InvariantCulture);
        }

        return Page();
    }
}
