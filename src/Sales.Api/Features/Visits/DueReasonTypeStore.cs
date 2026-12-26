using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Visits;

/// <summary>A Due Reason Type in the list that managers maintain.</summary>
/// <param name="Campaigns">How many campaigns have it, whatever became of their visits.</param>
/// <param name="OneOffs">How many single one-off visits have it, whatever became of them.</param>
internal sealed record MaintainedReasonType(DueReasonTypeSummary Type, bool IsArchived, int Campaigns, int OneOffs);

internal enum ChangeReasonTypeStatus
{
    Saved,
    NotFound,
    DuplicateName
}

internal readonly record struct ChangeReasonTypeResult(ChangeReasonTypeStatus Status, MaintainedReasonType? Type = null);

/// <summary>
///     Lists, adds, changes and archives Due Reason Types. A name is unique, ignoring case, among active and archived
///     types together. No type is ever deleted.
/// </summary>
internal sealed class DueReasonTypeStore(OrderingDbContext db)
{
    // Read in full, not in pages: there are only as many as there are kinds of reason.
    public async Task<IReadOnlyList<MaintainedReasonType>> ListAsync(CancellationToken cancellationToken = default) =>
        await Summarize(db.DueReasonTypes.OrderBy(type => type.NormalizedName)).ToListAsync(cancellationToken);

    /// <summary>Returns null when another type already has the name.</summary>
    public async Task<MaintainedReasonType?> AddAsync(
        string name, DueReasonIcon icon, DueReasonColour colour, CancellationToken cancellationToken = default)
    {
        var type = new DueReasonType
        {
            Name = name, NormalizedName = NameRules.Normalize(name), Icon = icon, Colour = colour
        };
        bool added = await db.TryInsertAsync(
            type,
            () => db.DueReasonTypes.AnyAsync(other => other.NormalizedName == type.NormalizedName, cancellationToken),
            cancellationToken);
        return added
            ? new MaintainedReasonType(new DueReasonTypeSummary(type.Id, name, icon, colour), false, 0, 0)
            : null;
    }

    /// <summary>Changes how a type reads and looks, also for the campaigns and visits that have it already.</summary>
    public async Task<ChangeReasonTypeResult> ChangeAsync(
        int id, string name, DueReasonIcon icon, DueReasonColour colour, CancellationToken cancellationToken = default)
    {
        if (await db.DueReasonTypes.SingleOrDefaultAsync(type => type.Id == id, cancellationToken) is not { } type)
            return new ChangeReasonTypeResult(ChangeReasonTypeStatus.NotFound);

        string normalizedName = NameRules.Normalize(name);
        (type.Name, type.NormalizedName, type.Icon, type.Colour) = (name, normalizedName, icon, colour);
        bool saved = await db.TrySaveAsync(
            () => db.DueReasonTypes.AnyAsync(
                other => other.Id != id && other.NormalizedName == normalizedName, cancellationToken),
            cancellationToken);
        return saved
            ? new ChangeReasonTypeResult(ChangeReasonTypeStatus.Saved, await FindAsync(id, cancellationToken))
            : new ChangeReasonTypeResult(ChangeReasonTypeStatus.DuplicateName);
    }

    /// <summary>
    ///     Archives a type or makes it active again. Repeating either changes nothing. Returns null when there is no such
    ///     type.
    /// </summary>
    public async Task<MaintainedReasonType?> SetArchivedAsync(
        int id, bool isArchived, CancellationToken cancellationToken = default)
    {
        await db.DueReasonTypes
            .Where(type => type.Id == id)
            .ExecuteUpdateAsync(type => type.SetProperty(t => t.IsArchived, isArchived), cancellationToken);
        return await FindAsync(id, cancellationToken);
    }

    private Task<MaintainedReasonType?> FindAsync(int id, CancellationToken cancellationToken) =>
        Summarize(db.DueReasonTypes.Where(type => type.Id == id)).SingleOrDefaultAsync(cancellationToken);

    private IQueryable<MaintainedReasonType> Summarize(IQueryable<DueReasonType> types) =>
        types.Select(type => new MaintainedReasonType(
            new DueReasonTypeSummary(type.Id, type.Name, type.Icon, type.Colour),
            type.IsArchived,
            db.VisitCampaigns.Count(campaign => campaign.ReasonTypeId == type.Id),
            db.VisitRequests.Count(request => request.ReasonTypeId == type.Id)));
}
