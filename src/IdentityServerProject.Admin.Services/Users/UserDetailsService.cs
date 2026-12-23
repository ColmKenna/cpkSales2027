using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Grants;
using Microsoft.AspNetCore.Http;

namespace IdentityServerProject.Services.Users;

public sealed partial class UserDetailsService(
    IIdentityUserAdministrationStore store,
    UserGrantRevoker grants,
    ReservedClaimTypePolicy reservedClaimTypes,
    IAuditWriter auditWriter,
    IHttpContextAccessor httpContextAccessor) : IUserDetailsService
{
    private readonly CategoryAuditHelper _audit = new(auditWriter, AuditCategory.User);
    private readonly UserGrantRevoker _grants = grants;
    private readonly IHttpContextAccessor _httpContextAccessor = httpContextAccessor;
    private readonly ReservedClaimTypePolicy _reservedClaimTypes = reservedClaimTypes;
    private readonly IIdentityUserAdministrationStore _store = store;
}
