using IdentityServerProject.Configuration;
using IdentityServerProject.Services;
using IdentityServerProject.Services.AuditLogs;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Pages.Admin.AuditLogs;

public sealed class IndexModel(IAuditLogListService auditLogListService, IOptions<AdminConsoleOptions> options)
    : PaginatedAdminIndexPageModel(options)
{
    private readonly IAuditLogListService _auditLogListService = auditLogListService;

    [BindProperty(SupportsGet = true)] public AuditLogFilter Filter { get; set; } = new();

    public ListResult<AuditLogListItem> AuditLogEntries { get; private set; } = default!;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Pagination pagination = ResolvePagination();

        AuditLogEntries = await _auditLogListService.GetAuditLogEntriesAsync(Filter, pagination, cancellationToken);
    }

    public Dictionary<string, string?> GetRouteValues() => new()
    {
        ["Filter.ActorSubjectId"] = Filter.ActorSubjectId,
        ["Filter.TargetId"] = Filter.TargetId,
        ["Filter.Category"] = Filter.Category?.Value,
        ["Filter.Action"] = Filter.Action?.Value,
        ["Filter.Outcome"] = Filter.Outcome?.ToString(),
        ["Filter.CorrelationId"] = Filter.CorrelationId
    };
}