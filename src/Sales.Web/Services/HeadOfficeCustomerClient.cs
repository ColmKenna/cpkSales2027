using System.Globalization;

namespace Sales.Web.Services;

public sealed class HeadOfficeCustomerClient(HttpClient httpClient, ILogger<HeadOfficeCustomerClient> logger)
{
    private const string CustomersPath = "/api/v1/staff/head-office/customers";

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

    public Task<ApiCallResult<ContactDto>> LinkContactAsync(
        int customerId, int locationId, int contactId, CancellationToken cancellationToken) =>
        _sender.PutAsync<ContactDto>(
            string.Create(CultureInfo.InvariantCulture, $"{LocationPath(customerId, locationId)}/contacts/{contactId}"),
            cancellationToken);

    public Task<ApiCallResult<ContactDto>> ReplaceMainContactAsync(
        int customerId, int locationId, int contactId, int replacesContactId, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<ContactDto>(
            $"{LocationPath(customerId, locationId)}/main-contact",
            new { contactId, replacesContactId },
            cancellationToken);

    private static string CustomerPath(int customerId) =>
        string.Create(CultureInfo.InvariantCulture, $"{CustomersPath}/{customerId}");

    private static string LocationPath(int customerId, int locationId) =>
        string.Create(CultureInfo.InvariantCulture, $"{CustomerPath(customerId)}/locations/{locationId}");
}
