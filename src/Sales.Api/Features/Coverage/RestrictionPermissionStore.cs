using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Coverage;

/// <summary>
///     A restriction group, and whether one rep's permission for it is active. IsActive is null when the rep has
///     no permission, and never true for an archived group. DraftLines counts the lines on the rep's draft orders
///     that hold a product in the group.
/// </summary>
internal sealed record GroupPermission(int Id, string Name, bool IsArchived, bool? IsActive, int DraftLines = 0);

internal enum GrantPermissionStatus
{
    Granted,
    GroupNotFound,
    GroupArchived
}

internal readonly record struct GrantPermissionResult(GrantPermissionStatus Status, string? GroupName = null);

/// <summary>
///     Reads, grants and removes reps' permissions for restriction groups. Each change is saved at once, so it
///     applies to the rep's next request.
/// </summary>
internal sealed class RestrictionPermissionStore(OrderingDbContext db)
{
    /// <summary>Returns the names of the groups that each rep has active permission for, by rep id.</summary>
    public async Task<ILookup<string, string>> ListActiveAsync(CancellationToken cancellationToken = default)
    {
        var permissions = await db.RestrictionPermissions
            .Where(p => p.IsActive && !p.RestrictionGroup.IsArchived)
            .OrderBy(p => p.RestrictionGroup.NormalizedName)
            .Select(p => new { p.RepId, p.RestrictionGroup.Name })
            .ToListAsync(cancellationToken);
        return permissions.ToLookup(p => p.RepId, p => p.Name, StringComparer.Ordinal);
    }

    /// <summary>Lists every active group, and the archived ones that the rep still has a permission for.</summary>
    public async Task<IReadOnlyList<GroupPermission>> ListForRepAsync(
        string repId, CancellationToken cancellationToken = default)
    {
        var groups = await db.RestrictionGroups
            .OrderBy(g => g.NormalizedName)
            .Select(g => new
            {
                g.Id,
                g.Name,
                g.IsArchived,
                IsActive = db.RestrictionPermissions
                    .Where(p => p.RepId == repId && p.RestrictionGroupId == g.Id)
                    .Select(p => (bool?)p.IsActive)
                    .SingleOrDefault(),
                DraftLines = db.LocationOrders
                    .Where(order => order.RepId == repId && order.State == LocationOrderState.Draft)
                    .SelectMany(order => order.Lines)
                    .Count(line => line.Product.RestrictionGroupId == g.Id)
            })
            .Where(g => !g.IsArchived || g.IsActive != null)
            .ToListAsync(cancellationToken);
        return groups.ConvertAll(g => new GroupPermission(
            g.Id, g.Name, g.IsArchived, g.IsArchived ? false : g.IsActive, g.DraftLines));
    }

    /// <summary>
    ///     Gives a saved rep permission for a group, or makes an inactive permission active again. Repeating it
    ///     changes nothing.
    /// </summary>
    public async Task<GrantPermissionResult> GrantAsync(
        string repId, int groupId, CancellationToken cancellationToken = default)
    {
        GrantPermissionResult check = await CheckGroupAsync(groupId, cancellationToken);
        if (check.Status != GrantPermissionStatus.Granted)
            return check;

        IQueryable<RestrictionPermission> existing = PermissionsFor(repId, groupId);
        int activated = await existing
            .Where(p => !p.RestrictionGroup.IsArchived)
            .ExecuteUpdateAsync(permission => permission.SetProperty(p => p.IsActive, true), cancellationToken);
        if (activated > 0)
            return check;

        // Another request can grant the same permission, or delete the group, before this one saves.
        bool added = await db.TryInsertAsync(
            new RestrictionPermission { RepId = repId, RestrictionGroupId = groupId },
            async () => await existing.AnyAsync(cancellationToken) ||
                !await db.RestrictionGroups.AnyAsync(g => g.Id == groupId, cancellationToken),
            cancellationToken);
        return added ? check : await CheckGroupAsync(groupId, cancellationToken);
    }

    /// <summary>
    ///     Takes a permission away, whether it is active or not. Repeating it changes nothing. Returns the
    ///     group's name, or null when there is no such group.
    /// </summary>
    public async Task<string?> RemoveAsync(string repId, int groupId, CancellationToken cancellationToken = default)
    {
        await PermissionsFor(repId, groupId).ExecuteDeleteAsync(cancellationToken);
        return await db.RestrictionGroups
            .Where(g => g.Id == groupId)
            .Select(g => g.Name)
            .SingleOrDefaultAsync(cancellationToken);
    }

    private async Task<GrantPermissionResult> CheckGroupAsync(int groupId, CancellationToken cancellationToken)
    {
        var group = await db.RestrictionGroups
            .Where(g => g.Id == groupId)
            .Select(g => new { g.Name, g.IsArchived })
            .SingleOrDefaultAsync(cancellationToken);
        return group switch
        {
            null => new GrantPermissionResult(GrantPermissionStatus.GroupNotFound),
            { IsArchived: true } => new GrantPermissionResult(GrantPermissionStatus.GroupArchived),
            _ => new GrantPermissionResult(GrantPermissionStatus.Granted, group.Name)
        };
    }

    private IQueryable<RestrictionPermission> PermissionsFor(string repId, int groupId) =>
        db.RestrictionPermissions.Where(p => p.RepId == repId && p.RestrictionGroupId == groupId);
}
