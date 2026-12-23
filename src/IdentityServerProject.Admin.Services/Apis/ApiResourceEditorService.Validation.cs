using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Services.Apis;

public sealed partial class ApiResourceEditorService
{
    private static string? NormalizeNullableString(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void AddIdentifierError(
        ValidationErrorDictionary errors,
        string field,
        string displayName,
        string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            errors.AddError(field, $"{displayName} name is required.");
        else if (value.Length > ValidationConstants.MaxNameLength)
            errors.AddError(field, $"{displayName} name cannot exceed {ValidationConstants.MaxNameLength} characters.");
        else if (!ScopeValidationHelper.IsValidScopeName(value))
            errors.AddError(field, $"{displayName} name contains invalid characters.");
    }

    private static bool IsNameCollision(DbUpdateException exception) =>
        UniqueConstraintViolationDetector.IsViolationOf(
            exception,
            "IX_ApiResources_Name", "ApiResources.Name",
            "IX_ApiScopes_Name", "ApiScopes.Name",
            "IX_ApiResourceScopes_ApiResourceId_Scope", "ApiResourceScopes.ApiResourceId, ApiResourceScopes.Scope");
}
