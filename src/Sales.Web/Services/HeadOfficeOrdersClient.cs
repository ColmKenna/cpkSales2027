using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;

namespace Sales.Web.Services;

public sealed class HeadOfficeOrdersClient(HttpClient httpClient, ILogger<HeadOfficeOrdersClient> logger)
{
    private const string HeadOfficeOrdersPath = "/api/v1/staff/head-office/orders";

    private readonly SalesApiSender _sender = new(httpClient, logger);

    /// <summary>Lists the submitted orders in a state, the last submitted first.</summary>
    internal Task<ApiCallResult<HeadOfficeOrderListDto>> GetHeadOfficeOrdersAsync(
        string state, int? after, CancellationToken cancellationToken) =>
        _sender.GetAsync<HeadOfficeOrderListDto>(
            QueryHelpers.AddQueryString(
                HeadOfficeOrdersPath,
                new Dictionary<string, string?>
                {
                    ["state"] = state,
                    ["after"] = after?.ToString(CultureInfo.InvariantCulture)
                }),
            cancellationToken);

    /// <summary>Lists held orders, oldest hold first, with the total count.</summary>
    internal Task<ApiCallResult<HeldOrderQueueDto>> GetHeldOrdersAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<HeldOrderQueueDto>($"{HeadOfficeOrdersPath}/held", cancellationToken);

    /// <summary>Reads a submitted order for Head Office. A draft is not found.</summary>
    internal Task<ApiCallResult<HeadOfficeOrderDetailsDto>> GetHeadOfficeOrderAsync(
        int orderId, CancellationToken cancellationToken) =>
        _sender.GetAsync<HeadOfficeOrderDetailsDto>(
            string.Create(CultureInfo.InvariantCulture, $"{HeadOfficeOrdersPath}/{orderId}"), cancellationToken);

    /// <summary>Holds a pending order before cut-off with an internal note.</summary>
    internal Task<ApiCallResult<DecidedOrderDto>> HoldOrderAsync(
        int orderId, int revision, string note, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<DecidedOrderDto>(
            string.Create(CultureInfo.InvariantCulture, $"{HeadOfficeOrdersPath}/{orderId}/hold"),
            new { revision, note },
            cancellationToken);

    /// <summary>Releases a held order for immediate acceptance.</summary>
    internal Task<ApiCallResult<ReleasedOrderDto>> ReleaseOrderAsync(
        int orderId, int revision, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<ReleasedOrderDto>(
            string.Create(CultureInfo.InvariantCulture, $"{HeadOfficeOrdersPath}/{orderId}/release"),
            new { revision },
            cancellationToken);

    /// <summary>Rejects a pending or held order with a reason shown to reps and customers.</summary>
    internal Task<ApiCallResult<DecidedOrderDto>> RejectOrderAsync(
        int orderId, int revision, string reason, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<DecidedOrderDto>(
            string.Create(CultureInfo.InvariantCulture, $"{HeadOfficeOrdersPath}/{orderId}/rejection"),
            new { revision, reason },
            cancellationToken);

    /// <summary>
    ///     Records what the warehouse sent of an accepted order. Sending the same submission id again records nothing
    ///     more.
    /// </summary>
    internal Task<ApiCallResult<RecordedDespatchDto>> RecordDespatchAsync(
        int orderId,
        Guid submissionId,
        int revision,
        DateOnly despatchedOn,
        IReadOnlyList<DespatchEntryDto> lines,
        CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<RecordedDespatchDto>(
            string.Create(CultureInfo.InvariantCulture, $"{HeadOfficeOrdersPath}/{orderId}/despatches"),
            new { submissionId, revision, despatchedOn, lines },
            cancellationToken);
}
