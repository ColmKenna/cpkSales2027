using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;

namespace Sales.Api.Features.Coverage;

/// <summary>Keeps the reps that other rows refer to.</summary>
internal sealed class RepStore(OrderingDbContext db)
{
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
