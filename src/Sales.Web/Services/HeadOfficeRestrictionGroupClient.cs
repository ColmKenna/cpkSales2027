using System.Globalization;

namespace Sales.Web.Services;

public sealed class HeadOfficeRestrictionGroupClient(
    HttpClient httpClient, ILogger<HeadOfficeRestrictionGroupClient> logger)
{
    private const string RestrictionGroupsPath = "/api/v1/staff/head-office/restriction-groups";

    private readonly SalesApiSender _sender = new(httpClient, logger);

    internal Task<ApiCallResult<RestrictionGroupDto[]>> GetRestrictionGroupsAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<RestrictionGroupDto[]>(RestrictionGroupsPath, cancellationToken);

    internal Task<ApiCallResult<RestrictionGroupDto>> AddRestrictionGroupAsync(
        string name, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<RestrictionGroupDto>(RestrictionGroupsPath, new { name }, cancellationToken);

    internal Task<ApiCallResult<RestrictionGroupDto>> SetRestrictionGroupArchivedAsync(
        int groupId, bool isArchived, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<RestrictionGroupDto>(
            $"{RestrictionGroupPath(groupId)}/archived", new { isArchived }, cancellationToken);

    internal Task<ApiCallResult<RestrictionGroupDto>> DeleteRestrictionGroupAsync(
        int groupId, CancellationToken cancellationToken) =>
        _sender.DeleteAsync<RestrictionGroupDto>(RestrictionGroupPath(groupId), cancellationToken);

    private static string RestrictionGroupPath(int groupId) =>
        string.Create(CultureInfo.InvariantCulture, $"{RestrictionGroupsPath}/{groupId}");
}
