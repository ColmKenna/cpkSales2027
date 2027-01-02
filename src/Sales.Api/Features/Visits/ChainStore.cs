using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>A branch that is not closed for good.</summary>
/// <param name="Closure">Its temporary closure that has not ended, which can be still to come. Null when it has none.</param>
/// <param name="RepName">Who owns it, or null when nobody does.</param>
/// <param name="IsReaders">Whether the reader owns it.</param>
/// <param name="CanOpen">Whether the reader may work there, and not only see it listed under its Master Location.</param>
internal sealed record ChainBranch(
    int Id, string Name, string Town, ClosedDays? Closure, string? RepName, bool IsReaders, bool CanOpen);

/// <param name="IsArchived">Whether the range was archived since it was agreed.</param>
/// <param name="ProductCount">How many of its products the reader may see.</param>
internal sealed record ChainRange(int Id, string Name, bool IsArchived, int ProductCount, DateTimeOffset AgreedAt);

/// <summary>A proposal that waits for Head Office.</summary>
/// <param name="RepName">Who proposed it, or null when the reader did.</param>
/// <param name="Assign">The names of the ranges to assign.</param>
/// <param name="Remove">The names of the ranges to remove.</param>
internal sealed record OpenRangeProposal(
    int Id, DateTimeOffset ProposedAt, string? RepName, IReadOnlyList<string> Assign, IReadOnlyList<string> Remove);

/// <summary>An order that the reader took at the Master Location for one of its branches.</summary>
internal sealed record ChainOrder(int BranchId, string Branch, string Town, RecordedOrder Order);

/// <summary>What belongs to a Master Location. Times are in the reps' local time.</summary>
/// <param name="Today">The day in Ireland that this was read on.</param>
/// <param name="ClosedBranches">How many branches are left out because they are closed for good.</param>
/// <param name="AgreedRanges">Oldest first.</param>
/// <param name="Proposals">Oldest first.</param>
/// <param name="IsOrderStarted">Whether the reader has a <see cref="MultiBranchOrder" /> to go on with.</param>
/// <param name="Orders">Those that the reader can still change, drafts first and then by branch.</param>
internal sealed record Chain(
    DateOnly Today,
    IReadOnlyList<ChainBranch> Branches,
    int ClosedBranches,
    IReadOnlyList<ChainRange> AgreedRanges,
    IReadOnlyList<OpenRangeProposal> Proposals,
    bool IsOrderStarted,
    IReadOnlyList<ChainOrder> Orders);

/// <summary>
///     Reads the branches of a Master Location and the ranges agreed for them. A rep who may work at the Master Location
///     sees every branch, whoever owns it. What was recorded at a branch stays with those who may work there.
/// </summary>
internal sealed class ChainStore(
    OrderingDbContext db, CoverageStore coverage, RepProductStore products, BusinessCalendar calendar)
{
    /// <summary>Returns null when the location is not a Master Location, which is one that has branches.</summary>
    /// <param name="repId">The reader. The caller knows that they may work at the location.</param>
    public async Task<Chain?> ReadAsync(
        int masterLocationId, string repId, CancellationToken cancellationToken = default)
    {
        int count = await db.Locations.CountAsync(l => l.MasterLocationId == masterLocationId, cancellationToken);
        if (count == 0)
            return null;

        IReadOnlyList<ChainBranch> branches = await ReadBranchesAsync(masterLocationId, repId, cancellationToken);
        int[] masterIds = [masterLocationId];
        return new Chain(
            calendar.Today,
            branches,
            count - branches.Count,
            [.. (await ReadAgreedByMasterAsync(masterIds, repId, cancellationToken))[masterLocationId]],
            [.. (await ReadProposalsByMasterAsync(masterIds, repId, cancellationToken))[masterLocationId]],
            await db.MultiBranchOrders.AnyAsync(
                order => order.MasterLocationId == masterLocationId && order.RepId == repId, cancellationToken),
            [.. (await ReadOrdersByMasterAsync(masterIds, repId, cancellationToken))[masterLocationId]]);
    }

    /// <summary>Reads the <see cref="Chain.Orders" /> of each Master Location.</summary>
    public async Task<ILookup<int, ChainOrder>> ReadOrdersByMasterAsync(
        int[] masterIds, string repId, CancellationToken cancellationToken)
    {
        IQueryable<LocationOrder> draftable = db.LocationOrders.DraftableAt(coverage.AssignedTo(repId));
        var rows = await db.LocationOrders.AsNoTracking()
            .Where(order => order.OrderedById != null && masterIds.Contains(order.OrderedById.Value) && order.RepId == repId &&
                (order.State == LocationOrderState.Draft ||
                 order.State == LocationOrderState.Pending ||
                 order.State == LocationOrderState.Held))
            .OrderBy(order => order.State)
            .ThenBy(order => order.Location.NormalizedName)
            .ThenBy(order => order.Id)
            .Select(order => new
            {
                MasterId = order.OrderedById!.Value,
                Order = new ChainOrder(
                    order.LocationId,
                    order.Location.Name,
                    order.Location.Town.Name,
                    new RecordedOrder(order.Id, order.State, order.Despatched)
                    {
                        CanDraftForChain = draftable.Any(o => o.Id == order.Id)
                    })
            })
            .ToListAsync(cancellationToken);
        return rows.ToLookup(row => row.MasterId, row => row.Order);
    }

    /// <summary>
    ///     Lists the branches that are not closed for good. All of them are read, not a page, because these are one chain's
    ///     shops.
    /// </summary>
    /// <param name="repId">
    ///     The reader. The caller knows that they may work at the Master Location. Null for a customer's buyer, who is not
    ///     told which rep has a branch.
    /// </param>
    public async Task<IReadOnlyList<ChainBranch>> ReadBranchesAsync(
        int masterLocationId, string? repId, CancellationToken cancellationToken = default)
    {
        ILookup<int, ChainBranch> branches = await ReadBranchesByMasterAsync([masterLocationId], repId, cancellationToken);
        return [.. branches[masterLocationId]];
    }

    public async Task<ILookup<int, ChainBranch>> ReadBranchesByMasterAsync(
        int[] masterIds, string? repId, CancellationToken cancellationToken)
    {
        DateOnly today = calendar.Today;
        IQueryable<Location> open = db.Locations.AsNoTracking()
            .Where(l => l.MasterLocationId != null && masterIds.Contains(l.MasterLocationId.Value))
            .NotClosedForGood();
        var rows = await open
            .InListOrder()
            .Select(l => new
            {
                MasterId = l.MasterLocationId!.Value,
                l.Id,
                l.Name,
                Town = l.Town.Name,
                Closure = db.TemporaryClosures
                    .Where(c => c.LocationId == l.Id && c.EndsOn >= today)
                    .Select(c => new ClosedDays(c.StartsOn, c.EndsOn))
                    .FirstOrDefault()
            })
            .ToListAsync(cancellationToken);
        if (repId is null)
            return rows.ToLookup(row => row.MasterId,
                row => new ChainBranch(row.Id, row.Name, row.Town, row.Closure, null, false, false));

        var owners = await db.OwnersNow()
            .Where(owner => open.Any(l => l.Id == owner.Location.Id))
            .Join(db.Reps, owner => owner.RepId, rep => rep.Id, (owner, rep) => new
            {
                LocationId = owner.Location.Id, RepId = rep.Id, rep.Name
            })
            .ToDictionaryAsync(owner => owner.LocationId, cancellationToken);
        HashSet<int> mine = await coverage.AssignedTo(repId)
            .Where(l => open.Any(branch => branch.Id == l.Id))
            .Select(l => l.Id)
            .ToHashSetAsync(cancellationToken);
        return rows.ToLookup(row => row.MasterId, row =>
        {
            var owner = owners.GetValueOrDefault(row.Id);
            return new ChainBranch(
                row.Id, row.Name, row.Town, row.Closure, owner?.Name, owner?.RepId == repId, mine.Contains(row.Id));
        });
    }

    /// <summary>Reads the <see cref="Chain.AgreedRanges" /> of each Master Location.</summary>
    public async Task<ILookup<int, ChainRange>> ReadAgreedByMasterAsync(
        int[] masterIds, string repId, CancellationToken cancellationToken)
    {
        IQueryable<CatalogItem> visible = products.VisibleTo(repId);
        IQueryable<ProductRange> ranges = products.NameableTo(repId);
        var rows = await db.AgreedRanges.AsNoTracking()
            .Where(agreed => masterIds.Contains(agreed.MasterLocationId) &&
                ranges.Any(range => range.Id == agreed.RangeId))
            .OrderBy(agreed => agreed.AgreedAtUtc)
            .ThenBy(agreed => agreed.Range.NormalizedName)
            .ThenBy(agreed => agreed.RangeId)
            .Select(agreed => new
            {
                agreed.MasterLocationId,
                agreed.RangeId,
                agreed.Range.Name,
                agreed.Range.IsArchived,
                ProductCount = agreed.Range.Products.Count(link => visible.Any(item => item.Id == link.ProductId)),
                agreed.AgreedAtUtc
            })
            .ToListAsync(cancellationToken);
        return rows.ToLookup(row => row.MasterLocationId, row => new ChainRange(
            row.RangeId, row.Name, row.IsArchived, row.ProductCount, BusinessCalendar.ToLocal(row.AgreedAtUtc)));
    }

    /// <summary>Reads the <see cref="Chain.Proposals" /> of each Master Location.</summary>
    public async Task<ILookup<int, OpenRangeProposal>> ReadProposalsByMasterAsync(
        int[] masterIds, string repId, CancellationToken cancellationToken)
    {
        IQueryable<ProductRange> ranges = products.NameableTo(repId);
        var rows = await db.RangeProposals.AsNoTracking()
            .Where(proposal => masterIds.Contains(proposal.Call.LocationId) && proposal.DecidedAtUtc == null)
            .OrderBy(proposal => proposal.Call.CapturedAtUtc)
            .ThenBy(proposal => proposal.Id)
            .Select(proposal => new
            {
                proposal.Id,
                proposal.Call.LocationId,
                proposal.Call.CapturedAtUtc,
                proposal.Call.RepId,
                RepName = proposal.Call.Rep.Name,
                Changes = proposal.Changes
                    .Where(change => ranges.Any(range => range.Id == change.RangeId))
                    .OrderBy(change => change.Range.NormalizedName)
                    .ThenBy(change => change.RangeId)
                    .Select(change => new { change.Kind, change.Range.Name })
                    .ToList()
            })
            .ToListAsync(cancellationToken);
        return rows.Where(row => row.Changes.Count > 0).ToLookup(row => row.LocationId, row => new OpenRangeProposal(
            row.Id,
            BusinessCalendar.ToLocal(row.CapturedAtUtc),
            row.RepId == repId ? null : row.RepName,
            [.. row.Changes.Where(change => change.Kind == RangeChangeKind.Assign).Select(change => change.Name)],
            [.. row.Changes.Where(change => change.Kind == RangeChangeKind.Remove).Select(change => change.Name)]));
    }
}
