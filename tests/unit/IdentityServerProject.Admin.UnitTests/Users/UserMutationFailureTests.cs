using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Users;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.Users;

public sealed class UserMutationFailureTests
{
    private static readonly UserId Target = UserId.Create("target");
    private readonly Mock<IIdentityUserAdministrationStore> _store = new(MockBehavior.Strict);
    private readonly Mock<IAuditWriter> _audit = new();
    private readonly UserDetailsService _service;

    public UserMutationFailureTests()
    {
        // These failures must short-circuit before the grants database is accessed.
        _service = new UserDetailsService(_store.Object, null!,
            new ReservedClaimTypePolicy(Options.Create(new IdentityOptions())),
            _audit.Object, new HttpContextAccessor());
    }

    [Theory]
    [InlineData(RoleRemovalStatus.UserNotFound, AdminMutationStatus.NotFound, "User not found.")]
    [InlineData(RoleRemovalStatus.RoleNotFound, AdminMutationStatus.Conflict, "Role not found.")]
    [InlineData(RoleRemovalStatus.SelfDemotionBlocked, AdminMutationStatus.Denied, "cannot remove your own")]
    [InlineData(RoleRemovalStatus.LastProtectedMemberBlocked, AdminMutationStatus.Denied, "last SysAdmin")]
    [InlineData(RoleRemovalStatus.ValidationFailed, AdminMutationStatus.ValidationFailed, "Store rejected role")]
    public async Task Should_BeAudited_When_RemoveRoleWithDeniedOutcome(
        RoleRemovalStatus status, AdminMutationStatus expectedStatus, string message)
    {
        _store.Setup(s => s.RemoveRoleAsync(Target, "SysAdmin", "SysAdmin", It.IsAny<UserId?>(), default))
            .ReturnsAsync(new RoleRemovalOutcome(status, "Alice", false, "Store rejected role"));
        var result = await _service.RemoveRoleAsync(Target, "SysAdmin");
        Assert.Equal(expectedStatus, result.Status);
        Assert.Contains(message, result.ErrorMessage);
        VerifyAudit(AuditAction.RemoveRole, AuditOutcome.Denied);
    }

    [Fact]
    public async Task Should_NotDuplicateFailedAudit_When_PostRemovalRevokeUserAccessThrows()
    {
        var failure = new IOException("stamp rotation failed");
        _store.Setup(s => s.RemoveRoleAsync(Target, "Reader", "SysAdmin", It.IsAny<UserId?>(), default))
            .ReturnsAsync(new RoleRemovalOutcome(RoleRemovalStatus.Succeeded, "Alice", true, null));
        _store.Setup(s => s.RotateSecurityStampAsync(new UserActionContext(Target, null), default))
            .ThrowsAsync(failure);

        IOException thrown = await Assert.ThrowsAsync<IOException>(() => _service.RemoveRoleAsync(Target, "Reader"));

        Assert.Same(failure, thrown);
        VerifyAudit(AuditAction.RemoveRole, AuditOutcome.Succeeded);
        VerifyAudit(AuditAction.RevokeUserAccess, AuditOutcome.Failed);
        _audit.Verify(a => a.WriteAsync(It.Is<AdminAuditEvent>(e =>
            e.Action == AuditAction.RemoveRole && e.Outcome == AuditOutcome.Failed),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Should_PreserveError_When_ClaimRejectedByStore()
    {
        var claim = new UserClaim("dept", "Sales");
        _store.Setup(s => s.AddClaimAsync(Target, claim, default))
            .ReturnsAsync(new ClaimMutationOutcome(ClaimMutationStatus.ValidationFailed, "Alice", "Claim rejected"));
        var result = await _service.AddClaimAsync(Target, claim);
        Assert.False(result.Success);
        Assert.Equal("Claim rejected", result.ErrorMessage);
        VerifyAudit(AuditAction.AddClaim, AuditOutcome.Denied);
    }

    [Fact]
    public async Task Should_FailAndAuditDenied_When_StoreRejectsClaimWithoutMessage()
    {
        var claim = new UserClaim("dept", "Sales");
        _store.Setup(s => s.AddClaimAsync(Target, claim, default))
            .ReturnsAsync(new ClaimMutationOutcome(ClaimMutationStatus.ValidationFailed, "Alice", null));

        ClaimChangeResult result = await _service.AddClaimAsync(Target, claim);

        Assert.False(result.Success);
        Assert.Equal("Validation failed.", result.ErrorMessage);
        VerifyAudit(AuditAction.AddClaim, AuditOutcome.Denied);
    }

    [Fact]
    public async Task Should_FailAndAuditDenied_When_StoreRejectsRoleRemovalWithoutMessage()
    {
        _store.Setup(s => s.RemoveRoleAsync(Target, "Reader", "SysAdmin", It.IsAny<UserId?>(), default))
            .ReturnsAsync(new RoleRemovalOutcome(RoleRemovalStatus.ValidationFailed, "Alice", false, null));

        RoleChangeResult result = await _service.RemoveRoleAsync(Target, "Reader");

        Assert.False(result.Success);
        Assert.Equal("Validation failed.", result.ErrorMessage);
        VerifyAudit(AuditAction.RemoveRole, AuditOutcome.Denied);
    }

    [Theory]
    [InlineData("", "val", "Claim type is required.", nameof(UserClaim.Type))]
    [InlineData("dept", "   ", "Claim value is required.", nameof(UserClaim.Value))]
    [InlineData("role", "SysAdmin", "reserved claim type", nameof(UserClaim.Type))]
    public async Task Should_AuditDeniedWithoutCallingStore_When_AddClaimInputInvalid(
        string claimType,
        string claimValue,
        string expectedMessage,
        string expectedField)
    {
        ClaimChangeResult result = await _service.AddClaimAsync(Target, new UserClaim(claimType, claimValue));

        Assert.False(result.Success);
        Assert.Equal(expectedField, result.Field);
        Assert.Contains(expectedMessage, result.ErrorMessage);
        VerifyAudit(AuditAction.AddClaim, AuditOutcome.Denied);
        _store.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(ClaimMutationStatus.AlreadyExists, AdminMutationStatus.Conflict, "already assigned")]
    [InlineData(ClaimMutationStatus.UserNotFound, AdminMutationStatus.NotFound, "User not found.")]
    public async Task Should_AuditDenied_When_AddClaimStoreDenies(
        ClaimMutationStatus status, AdminMutationStatus expectedStatus, string expectedMessage)
    {
        var claim = new UserClaim("dept", "Sales");
        _store.Setup(s => s.AddClaimAsync(Target, claim, default))
            .ReturnsAsync(new ClaimMutationOutcome(status, "Alice", null));

        ClaimChangeResult result = await _service.AddClaimAsync(Target, claim);

        Assert.Equal(expectedStatus, result.Status);
        Assert.Contains(expectedMessage, result.ErrorMessage);
        VerifyAudit(AuditAction.AddClaim, AuditOutcome.Denied);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_BeAuditedAndRethrown_When_StoreFailure(bool revoke)
    {
        var failure = new IOException();
        var context = new UserActionContext(Target, UserId.Create("admin"));
        _store.Setup(s => s.RotateSecurityStampAsync(context, default)).ThrowsAsync(failure);
        _store.Setup(s => s.RemoveRoleAsync(Target, "Reader", "SysAdmin", It.IsAny<UserId?>(), default)).ThrowsAsync(failure);
        var thrown = await Assert.ThrowsAsync<IOException>(async () =>
        {
            if (revoke) await _service.RevokeUserAccessAsync(context);
            else await _service.RemoveRoleAsync(Target, "Reader");
        });
        Assert.Same(failure, thrown);
        VerifyAudit(revoke ? AuditAction.RevokeUserAccess : AuditAction.RemoveRole, AuditOutcome.Failed);
    }

    [Theory]
    [InlineData("suspend", UserActionStatus.UserNotFound, "User not found.", "User not found.")]
    [InlineData("suspend", UserActionStatus.SelfActionBlocked,
        "You cannot suspend your own account.", "Cannot suspend your own account.")]
    [InlineData("suspend", UserActionStatus.ValidationFailed, "Failed to suspend user.", "Failed to suspend user.")]
    [InlineData("delete", UserActionStatus.UserNotFound, "User not found.", "User not found.")]
    [InlineData("delete", UserActionStatus.SelfActionBlocked,
        "You cannot delete your own account.", "Cannot delete your own account.")]
    [InlineData("delete", UserActionStatus.ValidationFailed, "Failed to delete user.", "Failed to delete user.")]
    [InlineData("two-factor", UserActionStatus.UserNotFound, "User not found.", "User not found.")]
    [InlineData("two-factor", UserActionStatus.SelfActionBlocked,
        "Turn off your own two-factor sign-in on your account page.",
        "Turn off your own two-factor sign-in on your account page.")]
    [InlineData("two-factor", UserActionStatus.ValidationFailed, "Store rejected user", "Store rejected user")]
    public async Task Should_ExplainAndAuditDenial_When_StoreRefusesUserAction(
        string userAction, UserActionStatus status, string expectedMessage, string expectedAuditDetails)
    {
        var context = new UserActionContext(Target, UserId.Create("admin"));
        var outcome = new UserActionOutcome(status, "Alice", "Store rejected user");
        _store.Setup(s => s.SuspendUserAsync(context, default)).ReturnsAsync(outcome);
        _store.Setup(s => s.DeleteUserAsync(context, default)).ReturnsAsync(outcome);
        _store.Setup(s => s.ResetTwoFactorAsync(context, default)).ReturnsAsync(outcome);

        (AuditAction action, Task<UserActionResult> execution) = userAction switch
        {
            "suspend" => (AuditAction.SuspendUser, _service.SuspendUserAsync(context)),
            "delete" => (AuditAction.DeleteUser, _service.DeleteUserAsync(context)),
            _ => (AuditAction.ResetTwoFactor, _service.ResetTwoFactorAsync(context))
        };
        UserActionResult result = await execution;

        Assert.Equal(expectedMessage, result.ErrorMessage);
        (AuditReasonCode expectedReason, AdminMutationStatus expectedStatus) = status switch
        {
            UserActionStatus.UserNotFound => (AuditReasonCode.NotFound, AdminMutationStatus.NotFound),
            UserActionStatus.SelfActionBlocked => (AuditReasonCode.SelfAction, AdminMutationStatus.Denied),
            _ => (AuditReasonCode.ValidationFailed, AdminMutationStatus.ValidationFailed)
        };
        Assert.Equal(expectedStatus, result.Status);
        _audit.Verify(a => a.WriteAsync(It.Is<AdminAuditEvent>(e =>
            e.Action == action && e.Outcome == AuditOutcome.Denied && e.ReasonCode == expectedReason &&
            e.TargetName == "Alice" && e.Details == expectedAuditDetails), It.IsAny<CancellationToken>()), Times.Once);
        _audit.VerifyNoOtherCalls();
    }

    private void VerifyAudit(AuditAction action, AuditOutcome outcome) =>
        _audit.Verify(a => a.WriteAsync(It.Is<AdminAuditEvent>(e => e.Action == action && e.Outcome == outcome &&
            e.TargetId == Target.Value), It.IsAny<CancellationToken>()), Times.Once);
}
