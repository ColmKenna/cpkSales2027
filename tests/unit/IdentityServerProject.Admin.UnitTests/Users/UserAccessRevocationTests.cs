using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Options;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Grants;
using IdentityServerProject.Services.Users;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using PersistedGrant = Duende.IdentityServer.EntityFramework.Entities.PersistedGrant;

namespace IdentityServerProject.Admin.UnitTests.Users;

public sealed class UserAccessRevocationTests : IDisposable
{
    private static readonly UserActionContext Context = new(UserId.Create("target"), UserId.Create("admin"));
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly PersistedGrantDbContext _grants;
    private readonly List<AdminAuditEvent> _auditEvents = [];
    private readonly Mock<IBackChannelLogoutService> _logout = new();
    private readonly UserDetailsService _service;
    private readonly ServiceProvider _services;

    public UserAccessRevocationTests()
    {
        _connection.Open();
        _grants = new PersistedGrantDbContext(
            new DbContextOptionsBuilder<PersistedGrantDbContext>().UseSqlite(_connection).Options)
        {
            StoreOptions = new OperationalStoreOptions()
        };
        _grants.Database.EnsureCreated();

        var audit = new Mock<IAuditWriter>();
        audit.Setup(a => a.WriteAsync(Capture.In(_auditEvents), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var store = new Mock<IIdentityUserAdministrationStore>();
        store.Setup(s => s.RotateSecurityStampAsync(Context, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserActionOutcome(UserActionStatus.Succeeded, "Alice"));
        store.Setup(s => s.DeleteUserAsync(Context, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserActionOutcome(UserActionStatus.Succeeded, "Alice"));
        store.Setup(s => s.ResetPasswordAsync(Context.Target, "new password", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserActionOutcome(UserActionStatus.Succeeded, "Alice"));
        _services = new ServiceCollection().AddSingleton(_logout.Object).BuildServiceProvider();
        _service = new UserDetailsService(
            store.Object,
            new UserGrantRevoker(_grants, _services.GetRequiredService<IServiceScopeFactory>(), audit.Object,
                BackChannelLogoutPolicy.Strict),
            new ReservedClaimTypePolicy(Options.Create(new IdentityOptions())),
            audit.Object,
            new HttpContextAccessor());
    }

    public void Dispose()
    {
        _services.Dispose();
        _grants.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task Should_WarnAndAuditUserName_When_ClientDoesNotAnswerInTime()
    {
        await SeedGrantsAsync();
        _logout.Setup(l => l.SendLogoutNotificationsAsync(
                It.IsAny<LogoutNotificationContext>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException("The request timed out."));

        UserAccessRevokeResult result = await _service.RevokeUserAccessAsync(Context);

        Assert.True(result.Success);
        Assert.Equal(2, result.RevokedGrantCount);
        Assert.Contains("could not be notified", result.WarningMessage);
        AdminAuditEvent failure = Assert.Single(_auditEvents, e => e.Action == AuditAction.SendBackChannelLogout);
        Assert.Equal((AuditOutcome.Failed, AuditReasonCode.NotificationFailure), (failure.Outcome, failure.ReasonCode));
        Assert.Equal(("target", "Alice"), (failure.TargetId, failure.TargetName));
    }

    [Fact]
    public async Task Should_DeleteTheUserAndWarn_When_ClientCannotBeToldAboutTheDeletion()
    {
        await SeedGrantsAsync();
        _logout.Setup(l => l.SendLogoutNotificationsAsync(
                It.IsAny<LogoutNotificationContext>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Connection refused"));

        UserActionResult result = await _service.DeleteUserAsync(Context);

        Assert.True(result.Success);
        Assert.Contains("could not be notified", result.WarningMessage);
        Assert.Contains(_auditEvents, e => (e.Action, e.Outcome) == (AuditAction.DeleteUser, AuditOutcome.Succeeded));
        AdminAuditEvent failure = Assert.Single(_auditEvents, e => e.Action == AuditAction.SendBackChannelLogout);
        Assert.Equal(("target", "Alice"), (failure.TargetId, failure.TargetName));
        Assert.Equal(1, await _grants.PersistedGrants.CountAsync());
    }

    [Theory]
    [InlineData("ResetPassword")]
    [InlineData("RevokeUserAccess")]
    [InlineData("DeleteUser")]
    public async Task Should_StopWithoutBlamingClients_When_RequestIsCancelledDuringNotification(string action)
    {
        await SeedGrantsAsync();
        using var cancellation = new CancellationTokenSource();
        _logout.Setup(l => l.SendLogoutNotificationsAsync(
                It.IsAny<LogoutNotificationContext>(), It.IsAny<CancellationToken>()))
            .Returns<LogoutNotificationContext, CancellationToken>(async (_, ct) =>
            {
                await cancellation.CancelAsync();
                ct.ThrowIfCancellationRequested();
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => action switch
        {
            "ResetPassword" => _service.ResetPasswordAsync(Context.Target, "new password", cancellation.Token),
            "DeleteUser" => _service.DeleteUserAsync(Context, cancellation.Token),
            _ => (Task)_service.RevokeUserAccessAsync(Context, cancellation.Token)
        });

        AdminAuditEvent entry = Assert.Single(_auditEvents);
        Assert.Equal((new AuditAction(action), AuditOutcome.Succeeded), (entry.Action, entry.Outcome));
        Assert.Equal(1, await _grants.PersistedGrants.CountAsync());
    }

    private async Task SeedGrantsAsync()
    {
        _grants.PersistedGrants.AddRange(
            new[] { ("target", "web"), ("target", "app"), ("someone-else", "web") }.Select((grant, index) =>
                new PersistedGrant
                {
                    Key = $"grant-{index}",
                    Type = "refresh_token",
                    SubjectId = grant.Item1,
                    ClientId = grant.Item2,
                    CreationTime = DateTime.UtcNow,
                    Data = "{}"
                }));
        await _grants.SaveChangesAsync();
    }
}
