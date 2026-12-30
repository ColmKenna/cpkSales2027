using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;

namespace Sales.Api.Features.Coverage;

/// <summary>Keeps the reps that other rows refer to.</summary>
internal sealed class RepStore(OrderingDbContext db)
{
    /// <summary>Syncs a team's names before loading any tracked changes for the manager's write.</summary>
    public async Task SaveRangeAsync(IEnumerable<StaffMember> members, CancellationToken cancellationToken = default)
    {
        var names = members.DistinctBy(member => member.Id, StringComparer.Ordinal).ToDictionary(
            member => member.Id,
            member => member.Name.Length <= Rep.MaxNameLength ? member.Name : member.Name[..Rep.MaxNameLength],
            StringComparer.Ordinal);
        if (names.Count == 0)
            return;

        string[] ids = [.. names.Keys];
        var existing = await db.Reps.AsNoTracking()
            .Where(rep => ids.Contains(rep.Id))
            .Select(rep => new { rep.Id, rep.Name })
            .ToDictionaryAsync(rep => rep.Id, rep => rep.Name, StringComparer.Ordinal, cancellationToken);
        Rep[] missing = [.. names.Where(pair => !existing.ContainsKey(pair.Key))
            .Select(pair => new Rep { Id = pair.Key, Name = pair.Value })];
        if (missing.Length > 0)
            await InsertMissingAsync(missing, cancellationToken);

        // Only changed names need writes. Do not attach stale allowances or concurrency tokens.
        foreach (var (id, stored) in existing)
        {
            string name = names[id];
            if (stored != name)
                await db.Reps.Where(rep => rep.Id == id)
                    .ExecuteUpdateAsync(update => update.SetProperty(rep => rep.Name, name), cancellationToken);
        }
    }

    private async Task InsertMissingAsync(Rep[] missing, CancellationToken cancellationToken)
    {
        db.Reps.AddRange(missing);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (error.InnerException is not SqlException sql || sql.Number is 2601 or 2627)
        {
            // SQL Server reports duplicate keys as 2601/2627. Never retry a deadlock in the failed transaction.
            foreach (Rep rep in missing)
                db.Entry(rep).State = EntityState.Detached;
            string[] ids = [.. missing.Select(rep => rep.Id)];
            if (!await db.Reps.AnyAsync(rep => ids.Contains(rep.Id), cancellationToken))
                throw;

            // A competing insert rolled back the entire batch, including uncontested rows.
            foreach (Rep rep in missing)
                await SaveAsync(new StaffMember(rep.Id, rep.Name, null), cancellationToken);
        }
    }

    /// <summary>
    ///     Saves a rep the first time something refers to them, and their new name if it has changed since.
    ///     Call it before saving a row that holds the rep's id.
    /// </summary>
    public async Task SaveAsync(StaffMember member, CancellationToken cancellationToken = default)
    {
        string name = member.Name.Length <= Rep.MaxNameLength ? member.Name : member.Name[..Rep.MaxNameLength];
        if (!await db.Reps.AnyAsync(rep => rep.Id == member.Id, cancellationToken) &&
            await db.TryInsertAsync(
                new Rep { Id = member.Id, Name = name },
                () => db.Reps.AnyAsync(rep => rep.Id == member.Id, cancellationToken),
                cancellationToken))
            return;

        await db.Reps
            .Where(rep => rep.Id == member.Id && rep.Name != name)
            .ExecuteUpdateAsync(rep => rep.SetProperty(r => r.Name, name), cancellationToken);
    }
}
