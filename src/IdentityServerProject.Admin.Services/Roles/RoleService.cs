using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Grants;
using IdentityServerProject.Services.Users;
using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Services.Roles;

public sealed class RoleService(
    IRoleAdministrationStore store,
    UserGrantRevoker grants,
    IAuditWriter auditWriter) : IRoleService
{
    // We pass SysAdminRole as the protected role that cannot be deleted.
    private const string ProtectedRoleName = "SysAdmin";
    private readonly CategoryAuditHelper _audit = new(auditWriter, AuditCategory.Role);
    private readonly UserGrantRevoker _grants = grants;
    private readonly IRoleAdministrationStore _store = store;

    public Task<ListResult<RoleListItem>> GetRolesAsync(
        ListQuery query,
        CancellationToken cancellationToken = default) =>
        _store.GetRolesAsync(query, cancellationToken);

    public Task<RoleCreateResult> CreateRoleAsync(RoleCreateInputModel input,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.Create,
            null,
            input.Name,
            async () =>
            {
                (RoleCreateOutcome Status, RoleId? RoleId, string? ErrorMessage) outcome =
                    await _store.CreateRoleAsync(input, cancellationToken);
                switch (outcome.Status)
                {
                    case RoleCreateOutcome.NameCollision:
                        await _audit.AuditDeniedAsync(AuditAction.Create, AuditReasonCode.NameCollision, null, input.Name,
                            "A role with that name already exists.", cancellationToken);
                        return RoleCreateResult.Failed("A role with that name already exists.");

                    case RoleCreateOutcome.ValidationFailed:
                        await _audit.AuditDeniedAsync(AuditAction.Create, AuditReasonCode.ValidationFailed, null, input.Name,
                            outcome.ErrorMessage ?? "Validation failed.", cancellationToken);
                        return RoleCreateResult.Failed(outcome.ErrorMessage ?? "Validation failed.");
                }

                await _audit.AuditSucceededAsync(
                    AuditAction.Create, outcome.RoleId, input.Name,
                    "Role created", cancellationToken);

                return RoleCreateResult.Succeeded(outcome.RoleId!.Value);
            },
            cancellationToken);

    public async Task<AdminMutationResult> DeleteRoleAsync(
        RoleId roleId, CancellationToken cancellationToken = default)
    {
        (AdminMutationResult result, RevokedUserGrants? revokedGrants) = await _audit.ExecuteAuditedAsync(
            AuditAction.Delete,
            roleId,
            roleId,
            () => DeleteRoleAndRevokeGrantsAsync(roleId, cancellationToken),
            cancellationToken);

        if (revokedGrants is not null)
            await _grants.NotifyClientsAsync(revokedGrants, userName: null, cancellationToken);
        return result;
    }

    private async Task<(AdminMutationResult Result, RevokedUserGrants? RevokedGrants)> DeleteRoleAndRevokeGrantsAsync(
        RoleId roleId, CancellationToken cancellationToken)
    {
        (RoleDeleteOutcome Status, string TargetName, IReadOnlyList<UserId> AffectedUserIds) outcome =
            await _store.DeleteRoleAsync(roleId, ProtectedRoleName, cancellationToken);
        if (TryMapDeleteRoleDenial(outcome.Status, out DeleteRoleDenial denial))
            return await _audit.AuditDeniedAsync(AuditAction.Delete, denial.ReasonCode, roleId, outcome.TargetName,
                denial.Details, (denial.Result, (RevokedUserGrants?)null), cancellationToken);

        RevokedUserGrants revokedGrants = await _grants.RevokeAsync(
            outcome.AffectedUserIds.Select(id => id.Value).Where(id => !string.IsNullOrWhiteSpace(id)).ToList(),
            cancellationToken);
        await _audit.AuditSucceededAsync(AuditAction.Delete, roleId, outcome.TargetName,
            "Role deleted manually by administrator", cancellationToken);
        return (AdminMutationResult.Success(), revokedGrants);
    }

    private static bool TryMapDeleteRoleDenial(RoleDeleteOutcome status, out DeleteRoleDenial denial)
    {
        denial = status switch
        {
            RoleDeleteOutcome.RoleNotFound => new DeleteRoleDenial(
                AuditReasonCode.NotFound,
                "Role not found.",
                new AdminMutationResult(AdminMutationStatus.NotFound,
                    new ValidationErrorDictionary().AddError(string.Empty, "Role not found."))),
            RoleDeleteOutcome.ProtectedRoleBlocked => new DeleteRoleDenial(
                AuditReasonCode.ProtectedResource,
                "Cannot delete protected role.",
                AdminMutationResult.DeniedResult(string.Empty, "You cannot delete this protected role.")),
            RoleDeleteOutcome.ValidationFailed => new DeleteRoleDenial(
                AuditReasonCode.ValidationFailed,
                "Failed to delete role.",
                AdminMutationResult.ValidationFailure(string.Empty, "Failed to delete role.")),
            _ => default
        };

        return status is RoleDeleteOutcome.RoleNotFound
            or RoleDeleteOutcome.ProtectedRoleBlocked
            or RoleDeleteOutcome.ValidationFailed;
    }

    private readonly record struct DeleteRoleDenial(
        AuditReasonCode ReasonCode,
        string Details,
        AdminMutationResult Result);
}
