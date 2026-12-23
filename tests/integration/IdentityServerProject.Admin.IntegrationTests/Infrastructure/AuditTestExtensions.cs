using IdentityServerProject.Data;
using IdentityServerProject.Services.AuditLogs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

/// <summary>Reads back audit entries and fails when there is not exactly one match.</summary>
internal static class AuditTestExtensions
{
    internal static async Task<AuditLogEntry> GetSingleAuditEntryAsync(
        this AdminWebFactory factory, string category, string action, string targetId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().AuditLogEntries
            .SingleAsync(e => e.Category == category && e.Action == action && e.TargetId == targetId);
    }

    internal static async Task<AuditLogEntry> GetSingleAuditEntryByTargetNameAsync(
        this AdminWebFactory factory, string category, string action, string targetName)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().AuditLogEntries
            .SingleAsync(e => e.Category == category && e.Action == action && e.TargetName == targetName);
    }
}
