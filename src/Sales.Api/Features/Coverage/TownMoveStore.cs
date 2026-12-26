using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Coverage;

internal sealed record CountyChoice(int Id, string Name, string Region);

/// <summary>What moving a town would do to who owns its locations.</summary>
/// <param name="Locations">Every location in the town. They all move with it.</param>
/// <param name="Following">
///     How many of them have the rep of their county or region, and so go from the one in From to the one in To.
/// </param>
/// <param name="From">Who owns the county that the town is in, or null when nobody does.</param>
/// <param name="To">Who owns the county that it would move to, or null when nobody does.</param>
/// <param name="IsTownAssigned">Whether the town has its own rep, who then keeps it wherever it is.</param>
/// <param name="Kept">The other locations by owner. They or the town are assigned more specifically.</param>
internal sealed record TownMoveImpact(
    int Locations,
    int Following,
    EffectiveOwner? From,
    EffectiveOwner? To,
    bool IsTownAssigned,
    IReadOnlyList<OwnedLocations> Kept);

/// <summary>What Head Office was shown before confirming a move.</summary>
internal sealed record AgreedTownMove(
    int FromCountyId, int Locations, int Following, string? FromRepId, string? ToRepId);

/// <summary>A town and where it could go. Destination and Impact are null until a county is chosen.</summary>
/// <param name="IsNameTaken">Whether the chosen county already has another town with this name.</param>
internal sealed record TownMoveForm(
    TownDetails Details,
    IReadOnlyList<CountyChoice> Counties,
    CountyChoice? Destination,
    bool IsNameTaken,
    TownMoveImpact? Impact);

internal enum MoveTownStatus
{
    Moved,
    NotFound,
    NameTaken,
    ImpactChanged
}

/// <summary>
///     Moves a town to another county. Its locations go with it, and those without a more specific assignment get the
///     rep of the new county, who also gets their open visits.
/// </summary>
internal sealed class TownMoveStore(
    OrderingDbContext db, GeographyStore geography, CoverageStore coverage, TimeProvider timeProvider)
{
    /// <summary>
    ///     Works out what moving the town would do, without changing anything. Returns null when the town or the chosen
    ///     county does not exist. A town's own county counts as no choice.
    /// </summary>
    public async Task<TownMoveForm?> PreviewAsync(
        int townId, int? countyId, CancellationToken cancellationToken = default)
    {
        if (await geography.FindTownAsync(townId, cancellationToken) is not { } details)
            return null;

        // Read in full, not in pages, because the page offers every county to choose from.
        List<CountyChoice> counties = await db.Counties.AsNoTracking()
            .Where(c => c.Id != details.CountyId)
            .OrderBy(c => c.Region.NormalizedName)
            .ThenBy(c => c.NormalizedName)
            .Select(c => new CountyChoice(c.Id, c.Name, c.Region.Name))
            .ToListAsync(cancellationToken);
        if (countyId is null || countyId == details.CountyId)
            return new TownMoveForm(details, counties, null, false, null);
        if (counties.Find(c => c.Id == countyId) is not { } destination)
            return null;

        return new TownMoveForm(
            details,
            counties,
            destination,
            await IsNameTakenAsync(townId, destination.Id, cancellationToken),
            await MeasureAsync(townId, destination.Id, cancellationToken));
    }

    /// <summary>Moves the town and keeps the county it leaves in the history. Moving it where it is already succeeds.</summary>
    /// <param name="agreed">Nothing changes when the move would now do something else than this.</param>
    public Task<MoveTownStatus> MoveAsync(
        int townId,
        int countyId,
        AgreedTownMove agreed,
        string movedById,
        CancellationToken cancellationToken = default) =>
        // Nobody can add a location or assign a rep between measuring the move and saving it.
        db.InSerializableTransactionAsync(async cancellation =>
        {
            Town? town = await db.Towns.SingleOrDefaultAsync(t => t.Id == townId, cancellation);
            if (town is null || !await db.Counties.AnyAsync(c => c.Id == countyId, cancellation))
                return MoveTownStatus.NotFound;
            if (town.CountyId == countyId)
                return MoveTownStatus.Moved;
            if (await IsNameTakenAsync(townId, countyId, cancellation))
                return MoveTownStatus.NameTaken;

            TownMoveImpact impact = await MeasureAsync(townId, countyId, cancellation);
            if (agreed != new AgreedTownMove(
                    town.CountyId, impact.Locations, impact.Following, impact.From?.RepId, impact.To?.RepId))
                return MoveTownStatus.ImpactChanged;

            db.TownMoves.Add(new TownMove
            {
                TownId = townId,
                FromCountyId = town.CountyId,
                MovedAtUtc = timeProvider.GetUtcNow(),
                MovedById = movedById
            });
            town.CountyId = countyId;
            await db.SaveNewOwnersAsync(
                db.Locations.Where(l => l.TownId == townId),
                new BusinessCalendar(timeProvider).Today,
                leaveAt: null,
                cancellation);
            return MoveTownStatus.Moved;
        }, cancellationToken);

    private Task<bool> IsNameTakenAsync(int townId, int countyId, CancellationToken cancellationToken) =>
        db.Towns.AnyAsync(
            other => other.CountyId == countyId && other.Id != townId &&
                db.Towns.Any(t => t.Id == townId && t.NormalizedName == other.NormalizedName),
            cancellationToken);

    /// <summary>Both the town and the county must exist.</summary>
    private async Task<TownMoveImpact> MeasureAsync(int townId, int countyId, CancellationToken cancellationToken)
    {
        IReadOnlyList<CoveredPlace> town =
            (await coverage.FindAsync(new PlaceKey(CoverageLevel.Town, townId), cancellationToken))!;
        IReadOnlyList<CoveredPlace> destination =
            (await coverage.FindAsync(new PlaceKey(CoverageLevel.County, countyId), cancellationToken))!;
        List<OwnedLocations> kept = await coverage.CountAssignedInTownAsync(townId, cancellationToken);
        int locations = await db.Locations.CountAsync(l => l.TownId == townId, cancellationToken);
        int others = locations - kept.Sum(owned => owned.Count);

        EffectiveOwner? owner = town[^1].Owner;
        bool isTownAssigned = owner?.ViaLevel == CoverageLevel.Town;
        if (isTownAssigned && others > 0)
        {
            int own = kept.Where(owned => owned.RepId == owner!.RepId).Sum(owned => owned.Count);
            kept.RemoveAll(owned => owned.RepId == owner!.RepId);
            kept.Insert(0, new OwnedLocations(owner!.RepId, owner.RepName, others + own));
        }

        return new TownMoveImpact(
            locations, isTownAssigned ? 0 : others, town[^2].Owner, destination[^1].Owner, isTownAssigned, kept);
    }
}
