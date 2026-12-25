using System.Data.Common;
using IdentityServerProject.Security;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;

namespace IdentityServerProject.Data;

public class ApplicationDbContext : IdentityDbContext<ApplicationUser>, IDataProtectionKeyContext
{
    private static readonly CurrentRolesTransactionInterceptor TransactionInterceptor = new();

    private readonly ICurrentRolesCacheInvalidator _currentRolesCacheInvalidator;
    private Guid? _pendingTransactionId;
    private bool _pendingInvalidateAll;
    private HashSet<string>? _pendingUserIds;

    public ApplicationDbContext(
        DbContextOptions<ApplicationDbContext> options,
        ICurrentRolesCacheInvalidator? currentRolesCacheInvalidator = null) : base(options)
    {
        _currentRolesCacheInvalidator = currentRolesCacheInvalidator ?? NoOpCurrentRolesCacheInvalidator.Instance;
    }

    public DbSet<AuditLogEntry> AuditLogEntries => Set<AuditLogEntry>();
    public DbSet<SecretRevealRecord> SecretRevealRecords => Set<SecretRevealRecord>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        base.OnConfiguring(optionsBuilder);
        optionsBuilder.AddInterceptors(TransactionInterceptor);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        PendingCurrentRolesInvalidations pending = PrepareBeforeSave();
        int result = base.SaveChanges(acceptAllChangesOnSuccess);
        ApplyOrDeferInvalidations(pending);
        return result;
    }

    public override async Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        PendingCurrentRolesInvalidations pending = PrepareBeforeSave();
        int result = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        ApplyOrDeferInvalidations(pending);
        return result;
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<ApplicationUser>(entity =>
        {
            entity.Property(x => x.NormalizedFullName).HasMaxLength(ApplicationUser.MaxNormalizedFullNameLength);
            entity.HasIndex(x => x.NormalizedFullName).HasDatabaseName("FullNameIndex");
        });

        builder.Entity<IdentityUserClaim<string>>(entity =>
        {
            entity.Property(x => x.ClaimType).HasMaxLength(450);
            entity.HasIndex(x => new { x.ClaimType, x.UserId });
        });

        builder.Entity<AuditLogEntry>(entity =>
        {
            entity.Property(x => x.ActorSubjectId).HasMaxLength(450).IsRequired();
            entity.Property(x => x.Category).HasMaxLength(450).IsRequired();
            entity.Property(x => x.Action).HasMaxLength(450).IsRequired();
            entity.Property(x => x.CorrelationId).HasMaxLength(450).IsRequired();
            entity.Property(x => x.TargetId).HasMaxLength(450);
            entity.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(x => x.ReasonCode).HasMaxLength(64).IsRequired();
            entity.HasIndex(x => x.Timestamp);
            entity.HasIndex(x => new { x.ActorSubjectId, x.Timestamp });
            entity.HasIndex(x => new { x.TargetId, x.Timestamp });
            entity.HasIndex(x => new { x.Category, x.Action, x.Timestamp });
            entity.HasIndex(x => new { x.Outcome, x.Timestamp });
            entity.HasIndex(x => new { x.Action, x.Timestamp });
            entity.HasIndex(x => x.CorrelationId);
        });

        builder.Entity<SecretRevealRecord>(entity =>
        {
            entity.ToTable("SecretRevealRecords");
            entity.Property(x => x.HandleDigest).HasColumnType("binary(32)").IsRequired();
            entity.Property(x => x.ActorSubjectId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Purpose).HasMaxLength(64).IsRequired();
            entity.Property(x => x.TargetId).HasMaxLength(200).IsRequired();
            entity.Property(x => x.ProtectedPayload).IsRequired();
            entity.HasIndex(x => x.HandleDigest).IsUnique();
            entity.HasIndex(x => x.ActorSubjectId);
            entity.HasIndex(x => x.ExpiresUtc);
        });
    }

    private PendingCurrentRolesInvalidations PrepareBeforeSave()
    {
        if (ChangeTracker.AutoDetectChangesEnabled)
            ChangeTracker.DetectChanges();

        SynchronizeNormalizedFullNames();
        return CollectCurrentRolesInvalidations();
    }

    private PendingCurrentRolesInvalidations CollectCurrentRolesInvalidations()
    {
        bool invalidateAll = false;
        HashSet<string>? userIds = null;

        foreach (EntityEntry entry in ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
                continue;

            switch (entry.Entity)
            {
                case IdentityRole when entry.State is EntityState.Modified or EntityState.Deleted:
                    invalidateAll = true;
                    break;

                case IdentityUserRole<string> userRole:
                    if (!string.IsNullOrEmpty(userRole.UserId))
                    {
                        userIds ??= new HashSet<string>(StringComparer.Ordinal);
                        userIds.Add(userRole.UserId);
                    }

                    if (entry.State == EntityState.Modified)
                    {
                        string? originalUserId = entry.OriginalValues.GetValue<string>(nameof(IdentityUserRole<string>.UserId));
                        if (!string.IsNullOrEmpty(originalUserId))
                        {
                            userIds ??= new HashSet<string>(StringComparer.Ordinal);
                            userIds.Add(originalUserId);
                        }
                    }

                    break;

                case ApplicationUser user when entry.State == EntityState.Deleted:
                    if (!string.IsNullOrEmpty(user.Id))
                    {
                        userIds ??= new HashSet<string>(StringComparer.Ordinal);
                        userIds.Add(user.Id);
                    }

                    break;

                case ApplicationUser user when entry.State == EntityState.Modified:
                    PropertyEntry emailConfirmed = entry.Property(nameof(ApplicationUser.EmailConfirmed));
                    PropertyEntry lockoutEnd = entry.Property(nameof(ApplicationUser.LockoutEnd));
                    bool emailConfirmedChanged = emailConfirmed.IsModified
                        && !Equals(emailConfirmed.CurrentValue, emailConfirmed.OriginalValue);
                    bool lockoutEndChanged = lockoutEnd.IsModified
                        && !Equals(lockoutEnd.CurrentValue, lockoutEnd.OriginalValue);

                    if ((emailConfirmedChanged || lockoutEndChanged) && !string.IsNullOrEmpty(user.Id))
                    {
                        userIds ??= new HashSet<string>(StringComparer.Ordinal);
                        userIds.Add(user.Id);
                    }

                    break;
            }
        }

        return new PendingCurrentRolesInvalidations(invalidateAll, userIds);
    }

    private void ApplyOrDeferInvalidations(PendingCurrentRolesInvalidations pending)
    {
        if (pending.IsEmpty)
            return;

        IDbContextTransaction? currentTransaction = Database.CurrentTransaction;
        if (currentTransaction is null)
        {
            Evict(pending.InvalidateAll, pending.UserIds);
            return;
        }

        if (_pendingTransactionId != currentTransaction.TransactionId)
        {
            _pendingTransactionId = currentTransaction.TransactionId;
            _pendingInvalidateAll = false;
            _pendingUserIds?.Clear();
        }

        if (pending.InvalidateAll)
        {
            _pendingInvalidateAll = true;
            _pendingUserIds?.Clear();
        }
        else if (!_pendingInvalidateAll && pending.UserIds is not null)
        {
            _pendingUserIds ??= new HashSet<string>(StringComparer.Ordinal);
            _pendingUserIds.UnionWith(pending.UserIds);
        }
    }

    internal void OnTransactionCommitted(Guid transactionId)
    {
        if (_pendingTransactionId != transactionId)
            return;

        bool invalidateAll = _pendingInvalidateAll;
        HashSet<string>? userIds = _pendingUserIds is { Count: > 0 }
            ? new HashSet<string>(_pendingUserIds, StringComparer.Ordinal)
            : null;

        ClearPendingInvalidations();
        Evict(invalidateAll, userIds);
    }

    internal void OnTransactionRolledBack(Guid transactionId)
    {
        if (_pendingTransactionId == transactionId)
            ClearPendingInvalidations();
    }

    private void ClearPendingInvalidations()
    {
        _pendingTransactionId = null;
        _pendingInvalidateAll = false;
        _pendingUserIds?.Clear();
    }

    private void Evict(bool invalidateAll, HashSet<string>? userIds)
    {
        if (invalidateAll)
        {
            _currentRolesCacheInvalidator.InvalidateAll();
            return;
        }

        if (userIds is null)
            return;

        foreach (string userId in userIds)
            _currentRolesCacheInvalidator.InvalidateUser(userId);
    }

    private void SynchronizeNormalizedFullNames()
    {
        foreach (EntityEntry<ApplicationUser> entry in ChangeTracker.Entries<ApplicationUser>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified)
            {
                string? normalized = ApplicationUser.NormalizeFullName(entry.Entity.FullName);
                if (!string.Equals(entry.Entity.NormalizedFullName, normalized, StringComparison.Ordinal))
                {
                    entry.Entity.NormalizedFullName = normalized;
                }
            }
        }
    }

    private readonly record struct PendingCurrentRolesInvalidations(bool InvalidateAll, HashSet<string>? UserIds)
    {
        public bool IsEmpty => !InvalidateAll && (UserIds is null || UserIds.Count == 0);
    }

    private sealed class CurrentRolesTransactionInterceptor : DbTransactionInterceptor
    {
        public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData)
        {
            if (eventData.Context is ApplicationDbContext dbContext)
                dbContext.OnTransactionCommitted(eventData.TransactionId);
        }

        public override Task TransactionCommittedAsync(
            DbTransaction transaction,
            TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context is ApplicationDbContext dbContext)
                dbContext.OnTransactionCommitted(eventData.TransactionId);

            return Task.CompletedTask;
        }

        public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData)
        {
            if (eventData.Context is ApplicationDbContext dbContext)
                dbContext.OnTransactionRolledBack(eventData.TransactionId);
        }

        public override Task TransactionRolledBackAsync(
            DbTransaction transaction,
            TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context is ApplicationDbContext dbContext)
                dbContext.OnTransactionRolledBack(eventData.TransactionId);

            return Task.CompletedTask;
        }

        public override void TransactionFailed(DbTransaction transaction, TransactionErrorEventData eventData)
        {
            if (eventData.Context is ApplicationDbContext dbContext)
                dbContext.OnTransactionRolledBack(eventData.TransactionId);
        }

        public override Task TransactionFailedAsync(
            DbTransaction transaction,
            TransactionErrorEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context is ApplicationDbContext dbContext)
                dbContext.OnTransactionRolledBack(eventData.TransactionId);

            return Task.CompletedTask;
        }
    }
}