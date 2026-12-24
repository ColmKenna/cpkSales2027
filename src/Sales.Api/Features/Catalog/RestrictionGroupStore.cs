using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Catalog;

/// <summary>
///     A restriction group with the number of products in it and of reps who have a permission for it, active
///     or not.
/// </summary>
internal sealed record RestrictionGroupSummary(int Id, string Name, bool IsArchived, int ProductCount, int RepCount);

internal enum DeleteRestrictionGroupStatus
{
    Deleted,
    NotFound,
    InUse
}

internal readonly record struct DeleteRestrictionGroupResult(
    DeleteRestrictionGroupStatus Status, RestrictionGroupSummary? Group = null);

/// <summary>
///     Lists, adds, archives and deletes restriction groups. A name is unique, ignoring case, among active and
///     archived groups together. Only a group that no product or rep's permission uses can be deleted.
/// </summary>
internal sealed class RestrictionGroupStore(OrderingDbContext db)
{
    // Read in full, not in pages: a business has a handful of restrictions, to choose from by name.
    public async Task<IReadOnlyList<RestrictionGroupSummary>> ListAsync(CancellationToken cancellationToken = default) =>
        await Summaries(db.RestrictionGroups.OrderBy(g => g.NormalizedName)).ToListAsync(cancellationToken);

    /// <summary>Returns null when a group already has the name.</summary>
    public async Task<RestrictionGroupSummary?> AddAsync(string name, CancellationToken cancellationToken = default)
    {
        var group = new RestrictionGroup { Name = name, NormalizedName = NameRules.Normalize(name) };
        bool added = await db.TryInsertAsync(
            group,
            () => db.RestrictionGroups.AnyAsync(g => g.NormalizedName == group.NormalizedName, cancellationToken),
            cancellationToken);
        return added ? new RestrictionGroupSummary(group.Id, group.Name, group.IsArchived, 0, 0) : null;
    }

    /// <summary>
    ///     Archives a group or makes it active again. Repeating either changes nothing. Reps' permissions for the
    ///     group stay inactive after it is active again. Returns null when there is no such group.
    /// </summary>
    public async Task<RestrictionGroupSummary?> SetArchivedAsync(
        int groupId, bool isArchived, CancellationToken cancellationToken = default)
    {
        // Saved before the group is active again, so that no permission counts in between.
        if (!isArchived)
            await db.RestrictionPermissions
                .Where(p => p.RestrictionGroupId == groupId && p.RestrictionGroup.IsArchived)
                .ExecuteUpdateAsync(permission => permission.SetProperty(p => p.IsActive, false), cancellationToken);

        await db.RestrictionGroups
            .Where(g => g.Id == groupId)
            .ExecuteUpdateAsync(group => group.SetProperty(g => g.IsArchived, isArchived), cancellationToken);
        return await FindAsync(groupId, cancellationToken);
    }

    public async Task<DeleteRestrictionGroupResult> DeleteAsync(
        int groupId, CancellationToken cancellationToken = default)
    {
        RestrictionGroup? group = await db.RestrictionGroups
            .SingleOrDefaultAsync(g => g.Id == groupId, cancellationToken);
        if (group is null)
            return new DeleteRestrictionGroupResult(DeleteRestrictionGroupStatus.NotFound);

        db.Remove(group);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return new DeleteRestrictionGroupResult(
                DeleteRestrictionGroupStatus.Deleted,
                new RestrictionGroupSummary(group.Id, group.Name, group.IsArchived, 0, 0));
        }
        catch (DbUpdateException exception)
        {
            db.ChangeTracker.Clear();
            if (exception is DbUpdateConcurrencyException)
                return new DeleteRestrictionGroupResult(DeleteRestrictionGroupStatus.NotFound);

            // The foreign keys decide, so a product or permission that is added at the same moment is not missed.
            if (await FindAsync(groupId, cancellationToken) is { ProductCount: > 0 } or { RepCount: > 0 })
                return new DeleteRestrictionGroupResult(DeleteRestrictionGroupStatus.InUse);
            throw;
        }
    }

    private Task<RestrictionGroupSummary?> FindAsync(int groupId, CancellationToken cancellationToken) =>
        Summaries(db.RestrictionGroups.Where(g => g.Id == groupId)).SingleOrDefaultAsync(cancellationToken);

    private IQueryable<RestrictionGroupSummary> Summaries(IQueryable<RestrictionGroup> groups) =>
        groups.Select(g => new RestrictionGroupSummary(
            g.Id,
            g.Name,
            g.IsArchived,
            db.CatalogItems.Count(item => item.RestrictionGroupId == g.Id),
            db.RestrictionPermissions.Count(p => p.RestrictionGroupId == g.Id)));
}
