using IdentityServerProject.Services.AuditLogs;

namespace IdentityServerProject.Services.Clients;

/// <summary>
///     What one attempt to change a client did, and what the audit log says about it.
/// </summary>
internal readonly record struct SerializableClientMutation<TResult>(
    TResult Result,
    string TargetName,
    bool Succeeded,
    string AuditDetails,
    AuditReasonCode DeniedReasonCode = default,
    IReadOnlyList<string>? CorsOriginsToInvalidate = null)
{
    /// <summary>What the audit log shows as changed. Null when the details say enough.</summary>
    public (IAuditValue Old, IAuditValue New)? ChangedValues { get; init; }

    public static SerializableClientMutation<TResult> Commit(
        TResult result,
        string targetName,
        string auditDetails,
        IReadOnlyList<string>? corsOriginsToInvalidate = null) =>
        new(result, targetName, true, auditDetails, default, corsOriginsToInvalidate);

    public static SerializableClientMutation<TResult> Deny(
        TResult result,
        string targetName,
        AuditReasonCode reasonCode,
        string auditDetails) =>
        new(result, targetName, false, auditDetails, reasonCode);
}
