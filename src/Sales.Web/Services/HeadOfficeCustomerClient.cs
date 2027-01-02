using System.Globalization;

namespace Sales.Web.Services;

public sealed class HeadOfficeCustomerClient(HttpClient httpClient, ILogger<HeadOfficeCustomerClient> logger)
{
    private const string CustomersPath = "/api/v1/staff/head-office/customers";

    private const string GapsPath = "/api/v1/staff/head-office/location-gaps";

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

    /// <summary>Answers 409 when the address changed after the page opened.</summary>
    public Task<ApiCallResult<LocationAddressDto>> SetLocationAddressAsync(
        int customerId, int locationId, string? address, string? replaces, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<LocationAddressDto>(
            $"{LocationPath(customerId, locationId)}/address", new { address, replaces }, cancellationToken);

    /// <summary>
    ///     Answers 409 when the customer already has a contact with the name, and 400 when the Contact Type can't be
    ///     chosen any more.
    /// </summary>
    public Task<ApiCallResult<ContactDto>> AddContactAsync(
        int customerId, int locationId, string name, int? typeId, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<ContactDto>(
            $"{LocationPath(customerId, locationId)}/contacts", new { name, typeId }, cancellationToken);

    /// <summary>Answers 409 when the Contact Type can't be chosen any more.</summary>
    /// <param name="typeId">Null removes the type that the contact has.</param>
    public Task<ApiCallResult<ContactDto>> SetContactTypeAsync(
        int customerId, int locationId, int contactId, int? typeId, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<ContactDto>(
            string.Create(
                CultureInfo.InvariantCulture, $"{LocationPath(customerId, locationId)}/contacts/{contactId}/type"),
            new { typeId },
            cancellationToken);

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

    public Task<ApiCallResult<LocationThresholdDetailsDto>> GetLocationThresholdAsync(
        int customerId, int locationId, Guid productId, CancellationToken cancellationToken) =>
        _sender.GetAsync<LocationThresholdDetailsDto>(
            ThresholdPath(customerId, locationId, productId), cancellationToken);

    /// <summary>
    ///     Saves the location's own Low Stock Threshold for a product, or takes it away when it is null. Answers 412 when
    ///     the product is sold by another unit now, and 409 when the location has another one than the caller saw.
    /// </summary>
    /// <param name="replaces">The location's own threshold that the caller saw, or null for none.</param>
    public Task<ApiCallResult<SavedThresholdDto>> SetLocationThresholdAsync(
        int customerId,
        int locationId,
        Guid productId,
        decimal? threshold,
        string unit,
        OwnThresholdDto? replaces,
        CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<SavedThresholdDto>(
            ThresholdPath(customerId, locationId, productId), new { threshold, unit, replaces }, cancellationToken);

    public Task<ApiCallResult<ClosureStateDto>> GetClosureAsync(
        int customerId, int locationId, CancellationToken cancellationToken) =>
        _sender.GetAsync<ClosureStateDto>($"{LocationPath(customerId, locationId)}/closure", cancellationToken);

    /// <summary>
    ///     Records, changes or ends a location's temporary closure. Answers 409 when the location no longer has the
    ///     closure to replace, or is closed for good.
    /// </summary>
    /// <param name="closure">Null to end the one that there is.</param>
    /// <param name="replaces">The closure that the caller saw, or null for none.</param>
    public Task<ApiCallResult<SavedClosureDto>> SetClosureAsync(
        int customerId,
        int locationId,
        ClosedDaysDto? closure,
        ClosedDaysDto? replaces,
        CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<SavedClosureDto>(
            $"{LocationPath(customerId, locationId)}/closure", new { closure, replaces }, cancellationToken);

    public Task<ApiCallResult<PermanentClosureDto>> GetPermanentClosureAsync(
        int customerId, int locationId, CancellationToken cancellationToken) =>
        _sender.GetAsync<PermanentClosureDto>(
            $"{LocationPath(customerId, locationId)}/permanent-closure", cancellationToken);

    /// <summary>Closes a location for good, or reopens it.</summary>
    public Task<ApiCallResult<PermanentClosureDto>> SetPermanentlyClosedAsync(
        int customerId, int locationId, bool isClosed, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<PermanentClosureDto>(
            $"{LocationPath(customerId, locationId)}/permanent-closure", new { isClosed }, cancellationToken);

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

    /// <param name="list">"location-types" or "contact-types".</param>
    public Task<ApiCallResult<DirectoryTypeDto[]>> GetTypesAsync(string list, CancellationToken cancellationToken) =>
        _sender.GetAsync<DirectoryTypeDto[]>(TypesPath(list), cancellationToken);

    /// <summary>Answers 409 when another type in the list has the name.</summary>
    public Task<ApiCallResult<DirectoryTypeDto>> AddTypeAsync(
        string list, string name, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<DirectoryTypeDto>(TypesPath(list), new { name }, cancellationToken);

    public Task<ApiCallResult<DirectoryTypeDto>> SetTypeArchivedAsync(
        string list, int typeId, bool isArchived, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<DirectoryTypeDto>(
            $"{TypePath(list, typeId)}/archived", new { isArchived }, cancellationToken);

    /// <summary>Answers 409 when something has the type.</summary>
    public Task<ApiCallResult<DirectoryTypeDto>> DeleteTypeAsync(
        string list, int typeId, CancellationToken cancellationToken) =>
        _sender.DeleteAsync<DirectoryTypeDto>(TypePath(list, typeId), cancellationToken);

    /// <param name="gap">The <see cref="LocationGapDto.Id" /> of the gap to list the locations of.</param>
    public Task<ApiCallResult<LocationGapPageDto>> GetLocationGapsAsync(
        string gap, int? afterLocationId, CancellationToken cancellationToken) =>
        _sender.GetAfterAsync<LocationGapPageDto>(
            $"{GapsPath}/{Uri.EscapeDataString(gap)}",
            afterLocationId?.ToString(CultureInfo.InvariantCulture),
            cancellationToken);

    /// <summary>
    ///     Enters a position from a map for a location that has none. Answers 409 when it has another one by now.
    /// </summary>
    /// <param name="isConfirmed">Whether the caller has seen that it is far from the location's town.</param>
    public Task<ApiCallResult<CapturedPositionDto>> EnterPositionAsync(
        int customerId, int locationId, PositionDto position, bool isConfirmed, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<CapturedPositionDto>(
            $"{LocationPath(customerId, locationId)}/position",
            new { position.Latitude, position.Longitude, isConfirmed },
            cancellationToken);

    private static string CustomerPath(int customerId) =>
        string.Create(CultureInfo.InvariantCulture, $"{CustomersPath}/{customerId}");

    private static string LocationPath(int customerId, int locationId) =>
        string.Create(CultureInfo.InvariantCulture, $"{CustomerPath(customerId)}/locations/{locationId}");

    private static string ThresholdPath(int customerId, int locationId, Guid productId) =>
        $"{LocationPath(customerId, locationId)}/thresholds/{productId}";

    private static string TypesPath(string list) => $"/api/v1/staff/head-office/{list}";

    private static string TypePath(string list, int typeId) =>
        string.Create(CultureInfo.InvariantCulture, $"{TypesPath(list)}/{typeId}");
}
