using System.Globalization;

namespace Sales.Web.Services;

public sealed class HeadOfficeCustomerClient(HttpClient httpClient, ILogger<HeadOfficeCustomerClient> logger)
{
    private const string CustomersPath = "/api/v1/staff/head-office/customers";

    private const string LocationTypesPath = "/api/v1/staff/head-office/location-types";

    private readonly SalesApiSender _sender = new(httpClient, logger);

    public Task<ApiCallResult<CustomerListDto>> GetCustomersAsync(
        string? after, CancellationToken cancellationToken) =>
        _sender.GetAfterAsync<CustomerListDto>(CustomersPath, after, cancellationToken);

    public Task<ApiCallResult<CustomerDto>> AddCustomerAsync(string name, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<CustomerDto>(CustomersPath, new { name }, cancellationToken);

    public Task<ApiCallResult<CustomerDetailsDto>> GetCustomerAsync(
        int customerId, int? afterLocationId, CancellationToken cancellationToken) =>
        _sender.GetAfterAsync<CustomerDetailsDto>(
            CustomerPath(customerId), afterLocationId?.ToString(CultureInfo.InvariantCulture), cancellationToken);

    public Task<ApiCallResult<LocationDto>> AddLocationAsync(
        int customerId, string name, int townId, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<LocationDto>(
            $"{CustomerPath(customerId)}/locations", new { name, townId }, cancellationToken);

    public Task<ApiCallResult<LocationDetailsDto>> GetLocationAsync(
        int customerId, int locationId, CancellationToken cancellationToken) =>
        _sender.GetAsync<LocationDetailsDto>(LocationPath(customerId, locationId), cancellationToken);

    public Task<ApiCallResult<ContactDto>> AddContactAsync(
        int customerId, int locationId, string name, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<ContactDto>(
            $"{LocationPath(customerId, locationId)}/contacts", new { name }, cancellationToken);

    /// <summary>Answers 409 when the contact is inactive.</summary>
    public Task<ApiCallResult<ContactDto>> LinkContactAsync(
        int customerId, int locationId, int contactId, CancellationToken cancellationToken) =>
        _sender.PutAsync<ContactDto>(
            string.Create(CultureInfo.InvariantCulture, $"{LocationPath(customerId, locationId)}/contacts/{contactId}"),
            cancellationToken);

    /// <summary>
    ///     Answers 409 when a new main contact is named, but someone else is the main contact by now or the new one is
    ///     inactive.
    /// </summary>
    public Task<ApiCallResult<ContactActiveChangeDto>> SetContactActiveAsync(
        int customerId,
        int locationId,
        int contactId,
        bool isActive,
        int? newMainContactId,
        CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<ContactActiveChangeDto>(
            string.Create(
                CultureInfo.InvariantCulture, $"{LocationPath(customerId, locationId)}/contacts/{contactId}/active"),
            new { isActive, newMainContactId },
            cancellationToken);

    /// <summary>Answers 409 when someone else is the main contact by now, or the new one is inactive.</summary>
    public Task<ApiCallResult<ContactDto>> ReplaceMainContactAsync(
        int customerId, int locationId, int contactId, int replacesContactId, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<ContactDto>(
            $"{LocationPath(customerId, locationId)}/main-contact",
            new { contactId, replacesContactId },
            cancellationToken);

    /// <param name="afterSku">The SKU to list the Low Stock Thresholds after.</param>
    public Task<ApiCallResult<LocationOverviewDto>> GetLocationOverviewAsync(
        int customerId, int locationId, string? afterSku, CancellationToken cancellationToken) =>
        _sender.GetAfterAsync<LocationOverviewDto>(
            $"{LocationPath(customerId, locationId)}/overview", afterSku, cancellationToken);

    public Task<ApiCallResult<LocationSetupChoicesDto>> GetLocationSetupAsync(
        int customerId, int locationId, CancellationToken cancellationToken) =>
        _sender.GetAsync<LocationSetupChoicesDto>($"{LocationPath(customerId, locationId)}/setup", cancellationToken);

    /// <summary>
    ///     Answers 409 when the location no longer has the setup to replace, or the Master Location is a branch by now.
    /// </summary>
    public Task<ApiCallResult<LocationSetupDto>> SetLocationSetupAsync(
        int customerId,
        int locationId,
        LocationSetupDto setup,
        LocationSetupDto replaces,
        CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<LocationSetupDto>(
            $"{LocationPath(customerId, locationId)}/setup",
            new { setup.TypeId, setup.ProfileIds, setup.MasterLocationId, replaces },
            cancellationToken);

    public Task<ApiCallResult<LocationTypeDto[]>> GetLocationTypesAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<LocationTypeDto[]>(LocationTypesPath, cancellationToken);

    /// <summary>Answers 409 when another type has the name.</summary>
    public Task<ApiCallResult<LocationTypeDto>> AddLocationTypeAsync(
        string name, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<LocationTypeDto>(LocationTypesPath, new { name }, cancellationToken);

    private static string CustomerPath(int customerId) =>
        string.Create(CultureInfo.InvariantCulture, $"{CustomersPath}/{customerId}");

    private static string LocationPath(int customerId, int locationId) =>
        string.Create(CultureInfo.InvariantCulture, $"{CustomerPath(customerId)}/locations/{locationId}");
}
