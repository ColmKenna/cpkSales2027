using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Directory;

/// <summary>A type to choose, or one that was chosen before it was archived.</summary>
internal sealed record TypeChoice(int Id, string Name, bool IsArchived);

/// <param name="UseCount">
///     How many locations and prospects, or how many contacts, have the type. Contacts who are marked inactive count
///     too.
/// </param>
internal sealed record DirectoryTypeSummary(int Id, string Name, bool IsArchived, int UseCount);

internal enum DeleteTypeStatus
{
    Deleted,
    NotFound,
    InUse
}

internal readonly record struct DeleteTypeResult(DeleteTypeStatus Status, DirectoryTypeSummary? Type = null);

/// <summary>
///     Lists, adds, archives and deletes Location Types and Contact Types. A name is unique in its list, ignoring
///     case, among active and archived types together. Only a type that nothing has can be deleted.
/// </summary>
internal sealed class DirectoryTypeStore(OrderingDbContext db)
{
    // Read in full, not in pages: there are only as many as there are kinds of shop or of person.
    public async Task<IReadOnlyList<DirectoryTypeSummary>> ListAsync(
        DirectoryTypeKind kind, CancellationToken cancellationToken = default) =>
        await Summaries(kind, Types(kind).OrderBy(type => type.NormalizedName)).ToListAsync(cancellationToken);

    /// <summary>Returns null when the list already has the name.</summary>
    public async Task<DirectoryTypeSummary?> AddAsync(
        DirectoryTypeKind kind, string name, CancellationToken cancellationToken = default)
    {
        string normalized = NameRules.Normalize(name);
        DirectoryType type = kind switch
        {
            DirectoryTypeKind.Locations => new LocationType { Name = name, NormalizedName = normalized },
            DirectoryTypeKind.Contacts => new ContactType { Name = name, NormalizedName = normalized },
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        bool added = await db.TryInsertAsync(
            type,
            () => Types(kind).AnyAsync(other => other.NormalizedName == normalized, cancellationToken),
            cancellationToken);
        return added ? new DirectoryTypeSummary(type.Id, name, false, 0) : null;
    }

    /// <summary>
    ///     Archives a type or makes it active again. Repeating either changes nothing. Returns null when the list has
    ///     no such type.
    /// </summary>
    public async Task<DirectoryTypeSummary?> SetArchivedAsync(
        DirectoryTypeKind kind, int typeId, bool isArchived, CancellationToken cancellationToken = default)
    {
        await Types(kind)
            .Where(type => type.Id == typeId)
            .ExecuteUpdateAsync(type => type.SetProperty(t => t.IsArchived, isArchived), cancellationToken);
        return await FindAsync(kind, typeId, cancellationToken);
    }

    public async Task<DeleteTypeResult> DeleteAsync(
        DirectoryTypeKind kind, int typeId, CancellationToken cancellationToken = default)
    {
        // Locations, prospects and contacts that this context still tracks would fail here, before the foreign keys can decide.
        db.ChangeTracker.Clear();
        DirectoryType? type = await Types(kind).SingleOrDefaultAsync(t => t.Id == typeId, cancellationToken);
        if (type is null)
            return new DeleteTypeResult(DeleteTypeStatus.NotFound);

        db.Remove(type);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return new DeleteTypeResult(
                DeleteTypeStatus.Deleted, new DirectoryTypeSummary(type.Id, type.Name, type.IsArchived, 0));
        }
        catch (DbUpdateException exception)
        {
            db.ChangeTracker.Clear();
            if (exception is DbUpdateConcurrencyException)
                return new DeleteTypeResult(DeleteTypeStatus.NotFound);

            // The foreign keys decide, so a location, prospect or contact that gets the type at the same moment is not missed.
            if (await FindAsync(kind, typeId, cancellationToken) is { UseCount: > 0 })
                return new DeleteTypeResult(DeleteTypeStatus.InUse);
            throw;
        }
    }

    private Task<DirectoryTypeSummary?> FindAsync(
        DirectoryTypeKind kind, int typeId, CancellationToken cancellationToken) =>
        Summaries(kind, Types(kind).Where(type => type.Id == typeId)).SingleOrDefaultAsync(cancellationToken);

    private IQueryable<DirectoryTypeSummary> Summaries(DirectoryTypeKind kind, IQueryable<DirectoryType> types) =>
        kind switch
        {
            DirectoryTypeKind.Locations => types.Select(type => new DirectoryTypeSummary(
                type.Id, type.Name, type.IsArchived,
                db.Locations.Count(location => location.TypeId == type.Id) +
                db.Prospects.Count(prospect => prospect.LocationTypeId == type.Id))),
            DirectoryTypeKind.Contacts => types.Select(type => new DirectoryTypeSummary(
                type.Id, type.Name, type.IsArchived, db.Contacts.Count(contact => contact.TypeId == type.Id))),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

    private IQueryable<DirectoryType> Types(DirectoryTypeKind kind) => kind switch
    {
        DirectoryTypeKind.Locations => db.LocationTypes,
        DirectoryTypeKind.Contacts => db.ContactTypes,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
