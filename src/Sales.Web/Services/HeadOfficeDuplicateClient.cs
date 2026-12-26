using System.Globalization;

namespace Sales.Web.Services;

/// <summary>Reads the Prospects that are likely duplicates, and sends what Head Office decides about them.</summary>
public sealed class HeadOfficeDuplicateClient(HttpClient httpClient, ILogger<HeadOfficeDuplicateClient> logger)
{
    private const string DuplicatesPath = "/api/v1/staff/head-office/duplicates";

    private readonly SalesApiSender _sender = new(httpClient, logger);

    internal Task<ApiCallResult<WaitingDuplicatesDto>> GetWaitingAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<WaitingDuplicatesDto>(DuplicatesPath, cancellationToken);

    internal Task<ApiCallResult<DuplicateReviewDto>> GetAsync(int prospectId, CancellationToken cancellationToken) =>
        _sender.GetAsync<DuplicateReviewDto>(PathOf(prospectId), cancellationToken);

    /// <summary>Decides about a Prospect. Answers 409 when it or its matches are not what the caller saw any more.</summary>
    internal Task<ApiCallResult<DuplicateReviewDto>> DecideAsync(
        int prospectId, DuplicateDecisionDto decision, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<DuplicateReviewDto>($"{PathOf(prospectId)}/decision", decision, cancellationToken);

    private static string PathOf(int prospectId) =>
        string.Create(CultureInfo.InvariantCulture, $"{DuplicatesPath}/{prospectId}");
}
