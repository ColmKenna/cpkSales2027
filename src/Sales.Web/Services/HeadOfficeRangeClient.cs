using System.Globalization;

namespace Sales.Web.Services;

public sealed class HeadOfficeRangeClient(HttpClient httpClient, ILogger<HeadOfficeRangeClient> logger)
{
    private const string RangesPath = "/api/v1/staff/head-office/ranges";
    private const string ProposalsPath = "/api/v1/staff/head-office/range-proposals";

    private readonly SalesApiSender _sender = new(httpClient, logger);

    /// <summary>Lists either the active Ranges or the archived ones.</summary>
    internal Task<ApiCallResult<RangeAvailabilityDto[]>> GetRangesAsync(
        bool archived, CancellationToken cancellationToken) =>
        _sender.GetAsync<RangeAvailabilityDto[]>(
            archived ? $"{RangesPath}?archived=true" : RangesPath, cancellationToken);

    /// <summary>Reads the Range Proposals that Head Office has still to decide.</summary>
    internal Task<ApiCallResult<WaitingRangeProposalsDto>> GetWaitingProposalsAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<WaitingRangeProposalsDto>(ProposalsPath, cancellationToken);

    internal Task<ApiCallResult<RangeProposalDetailsDto>> GetProposalAsync(
        int proposalId, CancellationToken cancellationToken) =>
        _sender.GetAsync<RangeProposalDetailsDto>(ProposalPath(proposalId), cancellationToken);

    /// <summary>Decides every change of a proposal. Answers 409 when it is not what the caller saw any more.</summary>
    internal Task<ApiCallResult<RangeProposalDetailsDto>> DecideProposalAsync(
        int proposalId, RangeDecisionDto[] decisions, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<RangeProposalDetailsDto>(
            $"{ProposalPath(proposalId)}/decision", new { decisions }, cancellationToken);

    internal Task<ApiCallResult<RangeDetailsDto>> GetRangeAsync(
        int rangeId, string? afterSku, CancellationToken cancellationToken) =>
        _sender.GetAfterAsync<RangeDetailsDto>(RangePath(rangeId), afterSku, cancellationToken);

    internal Task<ApiCallResult<RangeDto>> CreateRangeAsync(
        string name, Guid[] productIds, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<RangeDto>(RangesPath, new { name, productIds }, cancellationToken);

    /// <summary>Creates an active Range with the products that another Range has.</summary>
    internal Task<ApiCallResult<RangeDto>> CopyRangeAsync(
        int rangeId, string name, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<RangeDto>($"{RangePath(rangeId)}/copies", new { name }, cancellationToken);

    internal Task<ApiCallResult<AddedToRangeDto>> AddToRangeAsync(
        int rangeId, Guid[] productIds, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<AddedToRangeDto>($"{RangePath(rangeId)}/products", new { productIds }, cancellationToken);

    /// <summary>Reads what archiving a Range would do. Answers 409 when it is archived already.</summary>
    internal Task<ApiCallResult<RangeArchivePreviewDto>> PreviewRangeArchiveAsync(
        int rangeId, CancellationToken cancellationToken) =>
        _sender.GetAsync<RangeArchivePreviewDto>($"{RangePath(rangeId)}/archive", cancellationToken);

    /// <summary>Archives a Range, if that still affects as many products as the preview said. Otherwise answers 409.</summary>
    internal Task<ApiCallResult<RangeDto>> ArchiveRangeAsync(
        int rangeId, RangeArchiveImpactDto expected, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<RangeDto>($"{RangePath(rangeId)}/archive", expected, cancellationToken);

    /// <summary>Makes a Range active again. Answers 409 when another active Range has its name.</summary>
    internal Task<ApiCallResult<UnarchivedRangeDto>> UnarchiveRangeAsync(
        int rangeId, CancellationToken cancellationToken) =>
        _sender.PostAsync<UnarchivedRangeDto>($"{RangePath(rangeId)}/unarchive", cancellationToken);

    /// <summary>Takes a product out of a Range.</summary>
    /// <param name="allowUnavailable">
    ///     Whether the product may become unavailable. Without it, removing one from its last active Range answers 409.
    /// </param>
    internal Task<ApiCallResult<RemovedFromRangeDto>> RemoveFromRangeAsync(
        int rangeId, Guid productId, bool allowUnavailable, CancellationToken cancellationToken) =>
        _sender.DeleteAsync<RemovedFromRangeDto>(
            $"{RangePath(rangeId)}/products/{productId}?allowUnavailable={(allowUnavailable ? "true" : "false")}",
            cancellationToken);

    private static string ProposalPath(int proposalId) =>
        string.Create(CultureInfo.InvariantCulture, $"{ProposalsPath}/{proposalId}");

    private static string RangePath(int rangeId) =>
        string.Create(CultureInfo.InvariantCulture, $"{RangesPath}/{rangeId}");
}
