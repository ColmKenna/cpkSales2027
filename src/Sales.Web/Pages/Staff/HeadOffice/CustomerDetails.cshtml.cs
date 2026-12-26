using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     A customer's locations. Adding one takes two steps, because a town's name can be in several counties:
///     search for the town, then choose it and name the location.
/// </summary>
public sealed class CustomerDetailsModel(
    HeadOfficeCustomerClient customers, HeadOfficeGeographyClient geography) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int CustomerId { get; set; }

    /// <summary>The last location on the page before this one.</summary>
    [BindProperty(SupportsGet = true)] public int? After { get; set; }

    /// <summary>The start of the name of the town to add a location in.</summary>
    [BindProperty(SupportsGet = true), StringLength(GeographyLevel.MaxNameLength)]
    public string? Town { get; set; }

    [BindProperty, Required(ErrorMessage = "Choose a town.")] public int? TownId { get; set; }

    [BindProperty, Required(ErrorMessage = "Enter a name."), StringLength(CustomerDirectory.MaxNameLength)]
    public string Name { get; set; } = string.Empty;

    [TempData] public string? StatusMessage { get; set; }

    public CustomerDetailsDto Details { get; private set; } = null!;

    /// <summary>The towns found, or null before a search.</summary>
    public TownMatchesDto? Towns { get; private set; }

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        ModelState.IsValid ? LoadAsync(cancellationToken) : Task.FromResult<IActionResult>(BadRequest());

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        ApiCallResult<LocationDto> result = await ReadAccessAsync(
            customers.AddLocationAsync(CustomerId, Name, TownId!.Value, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(Name), "This customer already has a location with this name in the town.");
            return await LoadAsync(cancellationToken);
        }

        if (result.StatusCode == HttpStatusCode.BadRequest)
        {
            ModelState.AddModelError(nameof(TownId), "This town can't take new locations any more. Choose another.");
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is not { } created)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Added {created.Name} in {created.Town.Name}, {created.Town.County}.";
        return RedirectToPage(new { CustomerId });
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        Task<ApiCallResult<CustomerDetailsDto>> customerTask =
            customers.GetCustomerAsync(CustomerId, After, cancellationToken);
        Task<ApiCallResult<TownMatchesDto>>? townsTask = string.IsNullOrWhiteSpace(Town)
            ? null
            : geography.FindTownsAsync(Town, cancellationToken);

        if (townsTask is not null)
            await Task.WhenAll(customerTask, townsTask);

        ApiCallResult<CustomerDetailsDto> customer = RecordAccess(await customerTask);
        if (customer.Value is null)
            return StaffAccessFilter.Failure(customer.StatusCode);

        Details = customer.Value;
        if (townsTask is null)
            return Page();

        ApiCallResult<TownMatchesDto> towns = RecordAccess(await townsTask);
        if (towns.Value is null)
            return StaffAccessFilter.Failure(towns.StatusCode);

        Towns = towns.Value;
        return Page();
    }
}
