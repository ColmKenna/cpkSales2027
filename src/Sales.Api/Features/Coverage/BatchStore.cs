using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Coverage;

/// <summary>Narrows a list of locations. What is null or empty lets every location through.</summary>
/// <param name="Search">Words that the location's name, town and customer together contain.</param>
internal sealed record LocationFilter(string? Search, int? CountyId, int? TownId, int? ProfileId, int? TypeId);

/// <summary>A town in which a rep owns locations, with how many.</summary>
internal sealed record OwnedTown(int Id, string Name, int Locations);

/// <summary>A county in which a rep owns locations.</summary>
internal sealed record OwnedCounty(int Id, string Name, string Region, IReadOnlyList<OwnedTown> Towns);

internal sealed record FilterChoice(int Id, string Name);

internal sealed record BatchLocation(CustomerSummary Customer, LocationSummary Location);

/// <summary>A rep's locations that a manager can reassign.</summary>
/// <param name="Owned">How many locations the rep owns in all.</param>
/// <param name="Matching">How many of them the filter lets through.</param>
/// <param name="Locations">
///     Those locations. Empty when there are more than <see cref="BatchLimits.MaxLocations" />.
/// </param>
/// <param name="OpenVisits">Those of them that wait for a visit, which can move too or stay with the rep.</param>
/// <param name="Counties">The areas to filter by.</param>
internal sealed record ReassignableLocations(
    int Owned,
    int Matching,
    IReadOnlyList<BatchLocation> Locations,
    IReadOnlyList<OpenVisit> OpenVisits,
    IReadOnlyList<OwnedCounty> Counties,
    IReadOnlyList<FilterChoice> Profiles,
    IReadOnlyList<FilterChoice> Types);

internal sealed record BatchSummary(int Id, string Name, string FromRep, string ToRep, DateTimeOffset At, int Locations);

/// <summary>One page of batches, latest first. Next is the id of the last one shown, or null on the last page.</summary>
internal sealed record BatchPage(IReadOnlyList<BatchSummary> Items, int? Next);

/// <summary>One time that locations of a batch were returned.</summary>
internal sealed record ReversalSummary(DateTimeOffset At, int Locations);

/// <param name="Reversals">Latest first. Empty until the batch is reversed.</param>
internal sealed record BatchDetails(
    BatchSummary Batch, IReadOnlyList<BatchLocation> Locations, IReadOnlyList<ReversalSummary> Reversals);

/// <summary>Reassigns some of a rep's locations to another rep, all at once and under a name.</summary>
internal sealed class BatchStore(OrderingDbContext db, CoverageStore coverage, RepStore reps, TimeProvider timeProvider)
{
    private const int PageLimit = CursorPagination.DefaultPageLimit;

    /// <summary>Lists the locations that a rep owns and the filter lets through, with what else there is to filter by.</summary>
    public async Task<ReassignableLocations> FindLocationsAsync(
        string repId, LocationFilter filter, CancellationToken cancellationToken = default)
    {
        IQueryable<Location> owned = coverage.OwnedBy(repId);
        var towns = await owned
            .GroupBy(l => new
            {
                l.TownId, Town = l.Town.Name, l.Town.CountyId, County = l.Town.County.Name, Region = l.Town.County.Region.Name
            })
            .Select(town => new { town.Key, Count = town.Count() })
            .ToListAsync(cancellationToken);

        IQueryable<Location> matching = owned.Matching(filter, db);
        int count = await matching.CountAsync(cancellationToken);
        return new ReassignableLocations(
            towns.Sum(town => town.Count),
            count,
            count > BatchLimits.MaxLocations ? [] : await ReadAsync(matching, cancellationToken),
            count > BatchLimits.MaxLocations
                ? []
                : await db.ReadOpenVisitsAsync(matching, new BusinessCalendar(timeProvider).Today, cancellationToken),
            [
                .. towns
                    .GroupBy(town => new { town.Key.CountyId, town.Key.County, town.Key.Region })
                    .OrderBy(county => county.Key.County, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(county => county.Key.Region, StringComparer.CurrentCultureIgnoreCase)
                    .Select(county => new OwnedCounty(county.Key.CountyId, county.Key.County, county.Key.Region,
                    [
                        .. county
                            .OrderBy(town => town.Key.Town, StringComparer.CurrentCultureIgnoreCase)
                            .Select(town => new OwnedTown(town.Key.TownId, town.Key.Town, town.Count))
                    ]))
            ],
            await db.LocationProfiles.AsNoTracking()
                .OrderBy(profile => profile.NormalizedName)
                .Select(profile => new FilterChoice(profile.Id, profile.Name))
                .ToListAsync(cancellationToken),
            await db.LocationTypes.AsNoTracking()
                .OrderBy(type => type.NormalizedName)
                .Select(type => new FilterChoice(type.Id, type.Name))
                .ToListAsync(cancellationToken));
    }

    /// <summary>
    ///     Assigns the locations themselves to a rep from this moment, whatever made the other rep their owner, and keeps
    ///     the previous assignments in the history. Returns the batch's id, or null when the other rep does not own all of
    ///     the locations any more. Nothing changes then.
    /// </summary>
    /// <param name="leaveVisitsAt">
    ///     The locations whose open visits stay with the rep who has them now. Those of the others move to the new owner.
    ///     Null when nobody was asked: then only visits that were left with a rep before stay.
    /// </param>
    public async Task<int?> ReassignAsync(
        string name,
        string fromRepId,
        StaffMember to,
        IReadOnlyCollection<int> locationIds,
        string assignedById,
        IReadOnlySet<int>? leaveVisitsAt = null,
        CancellationToken cancellationToken = default)
    {
        int[] ids = [.. locationIds.Distinct()];
        await reps.SaveAsync(to, cancellationToken);

        // Nobody can assign a rep between checking who owns the locations and saving the batch.
        return await db.InSerializableTransactionAsync(async cancellation =>
        {
            if (await coverage.OwnedBy(fromRepId).CountAsync(l => ids.Contains(l.Id), cancellation) != ids.Length)
                return (int?)null;

            DateTimeOffset now = timeProvider.GetUtcNow();
            List<TerritoryAssignment> replaced = await db.TerritoryAssignments
                .Where(a => a.EndedAtUtc == null && a.LocationId != null && ids.Contains(a.LocationId.Value))
                .ToListAsync(cancellation);
            foreach (TerritoryAssignment assignment in replaced)
                assignment.EndedAtUtc = now;

            var batch = new AssignmentBatch
            {
                Name = name,
                FromRepId = fromRepId,
                ToRepId = to.Id,
                CreatedAtUtc = now,
                CreatedById = assignedById,
                Assignments =
                [
                    .. ids.Select(id => TerritoryAssignment.Start(
                        new PlaceKey(CoverageLevel.Location, id), to.Id, assignedById, now))
                ]
            };
            db.AssignmentBatches.Add(batch);
            await db.SaveNewOwnersAsync(
                db.Locations.Where(l => ids.Contains(l.Id)),
                new BusinessCalendar(timeProvider).Today,
                leaveVisitsAt is null ? null : new VisitChoice(false, [.. leaveVisitsAt]),
                cancellation);
            return batch.Id;
        }, cancellationToken);
    }

    public async Task<BatchPage> ListAsync(int? afterId, CancellationToken cancellationToken = default)
    {
        List<BatchSummary> rows = await Summarize(db.AssignmentBatches.AsNoTracking()
                .Where(batch => afterId == null || batch.Id < afterId)
                .OrderByDescending(batch => batch.Id)
                .Take(PageLimit + 1))
            .ToListAsync(cancellationToken);
        int? next = CursorPagination.TrimLookahead(rows, PageLimit) ? rows[^1].Id : null;
        return new BatchPage(rows, next);
    }

    /// <summary>Reads a batch with every location that it reassigned, whoever owns them now. Null when it does not exist.</summary>
    public async Task<BatchDetails?> FindAsync(int id, CancellationToken cancellationToken = default) =>
        await Summarize(db.AssignmentBatches.AsNoTracking().Where(batch => batch.Id == id))
            .SingleOrDefaultAsync(cancellationToken) is { } summary
            ? new BatchDetails(
                summary,
                await ReadAsync(
                    db.Locations.AsNoTracking()
                        .Where(l => db.TerritoryAssignments.Any(a => a.BatchId == id && a.LocationId == l.Id)),
                    cancellationToken),
                await db.BatchReversals.AsNoTracking()
                    .Where(reversal => reversal.BatchId == id)
                    .OrderByDescending(reversal => reversal.Id)
                    .Select(reversal => new ReversalSummary(reversal.ReversedAtUtc, reversal.LocationCount))
                    .ToListAsync(cancellationToken))
            : null;

    private static IQueryable<BatchSummary> Summarize(IQueryable<AssignmentBatch> batches) =>
        batches.Select(batch => new BatchSummary(
            batch.Id, batch.Name, batch.FromRep.Name, batch.ToRep.Name, batch.CreatedAtUtc,
            batch.Assignments.Select(a => a.LocationId).Distinct().Count()));

    private static Task<List<BatchLocation>> ReadAsync(
        IQueryable<Location> locations, CancellationToken cancellationToken) =>
        locations
            .InListOrder()
            .ToBatchLocations()
            .ToListAsync(cancellationToken);
}

internal static class BatchLocations
{
    /// <summary>Keeps the locations that a filter lets through.</summary>
    public static IQueryable<Location> Matching(
        this IQueryable<Location> locations, LocationFilter filter, OrderingDbContext db)
    {
        foreach (string word in SearchWords.Split(filter.Search))
            locations = locations.Where(l =>
                l.NormalizedName.Contains(word) ||
                l.Town.NormalizedName.Contains(word) ||
                l.Customer.NormalizedName.Contains(word));
        if (filter.CountyId is { } county)
            locations = locations.Where(l => l.Town.CountyId == county);
        if (filter.TownId is { } town)
            locations = locations.Where(l => l.TownId == town);
        if (filter.ProfileId is { } profile)
            locations = locations.Where(l =>
                db.LocationProfileLinks.Any(link => link.LocationId == l.Id && link.ProfileId == profile));
        if (filter.TypeId is { } type)
            locations = locations.Where(l => l.TypeId == type);
        return locations;
    }

    public static IQueryable<BatchLocation> ToBatchLocations(this IQueryable<Location> locations) =>
        locations.Select(l => new BatchLocation(
            new CustomerSummary(l.CustomerId, l.Customer.Name),
            new LocationSummary(
                l.Id,
                l.Name,
                new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name),
                l.PermanentClosures.Any(c => c.ReopenedAtUtc == null))));
}
