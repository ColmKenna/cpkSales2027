using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Prospecting;

/// <summary>What Head Office decided about a match.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DuplicateOutcome>))]
internal enum DuplicateOutcome
{
    /// <summary>The prospect is a location that we have, which stays with its rep.</summary>
    KeptWithRep = 1,

    /// <summary>The prospect is a location that we have, which went to the rep who saved the prospect.</summary>
    HandedOver,

    /// <summary>Two prospects are one business. One of them goes on, with the notes of both.</summary>
    Merged,

    /// <summary>They are different businesses.</summary>
    New
}

/// <summary>
///     A location or another prospect that a prospect is likely to be. It waits for Head Office to decide, and holds up
///     nothing. It has either a location or another prospect.
/// </summary>
internal sealed class DuplicateMatch
{
    public int Id { get; init; }

    /// <summary>The one that Head Office decides about.</summary>
    public int ProspectId { get; init; }

    public Prospect Prospect { get; init; } = null!;

    public int? LocationId { get; init; }
    public Location? Location { get; init; }

    /// <summary>A prospect that a rep, perhaps the same one, saved before or that had the same address first.</summary>
    public int? EarlierProspectId { get; init; }

    public Prospect? EarlierProspect { get; init; }

    public required DateTimeOffset FoundAtUtc { get; init; }

    /// <summary>Null while it waits. The two below have a value once this has.</summary>
    public DuplicateOutcome? Outcome { get; private set; }

    public DateTimeOffset? DecidedAtUtc { get; private set; }

    /// <summary>The subject id of the Head Office user who decided.</summary>
    public string? DecidedById { get; private set; }

    public void Decide(DuplicateOutcome outcome, string userId, DateTimeOffset now) =>
        (Outcome, DecidedAtUtc, DecidedById) = (outcome, now, userId);
}

internal static class DuplicateMatches
{
    /// <summary>
    ///     Asks about the open prospects in a location's town that have its new address, unless they were compared with it
    ///     before.
    /// </summary>
    public static async Task AddSameAddressAsync(
        this OrderingDbContext db, Location location, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (location.Address is not { } address)
            return;

        var prospects = await db.Prospects
            .Where(p => p.TownId == location.TownId && p.Outcome == null && p.ConvertedAtUtc == null && p.Address != null &&
                !db.DuplicateMatches.Any(match => match.ProspectId == p.Id && match.LocationId == location.Id))
            .Select(p => new { p.Id, Address = p.Address!, Town = p.Town.Name, County = p.Town.County.Name })
            .ToListAsync(cancellationToken);
        db.DuplicateMatches.AddRange(prospects
            .Where(p => BusinessAddresses.AreAlike(address, p.Address, p.Town, p.County))
            .Select(p => new DuplicateMatch { ProspectId = p.Id, LocationId = location.Id, FoundAtUtc = now }));
    }

    /// <summary>
    ///     Asks what was still to decide about a prospect that was closed or became a customer about what goes on instead,
    ///     which is a prospect or a location. A question that was asked about those two before is not asked again. Whether a
    ///     prospect that became a customer is another location stays a question about that prospect.
    /// </summary>
    public static async Task PassMatchesOnAsync(
        this OrderingDbContext db, int goneId, int? keptId, int? locationId, CancellationToken cancellationToken)
    {
        List<DuplicateMatch> open = await db.DuplicateMatches
            .Where(match => match.Outcome == null)
            .Where(match => match.ProspectId == goneId || match.EarlierProspectId == goneId)
            .Where(match => locationId == null || match.LocationId == null)
            .OrderBy(match => match.Id)
            .ToListAsync(cancellationToken);
        db.DuplicateMatches.RemoveRange(open);
        await db.SaveChangesAsync(cancellationToken);
        foreach (DuplicateMatch match in open)
        {
            int? otherId = match.ProspectId == goneId ? match.EarlierProspectId : match.ProspectId;
            // Either a prospect and a location, or two prospects of which the later one is decided about.
            int prospect = Math.Max(keptId ?? 0, otherId ?? 0);
            int? location = keptId is null ? locationId : match.LocationId;
            int? earlier = location is null ? Math.Min(keptId!.Value, otherId!.Value) : null;
            if (prospect == earlier || await db.DuplicateMatches.AnyAsync(known =>
                    (known.ProspectId == prospect && known.LocationId == location && known.EarlierProspectId == earlier) ||
                    (known.ProspectId == earlier && known.EarlierProspectId == prospect), cancellationToken))
                continue;

            db.DuplicateMatches.Add(new DuplicateMatch
            {
                ProspectId = prospect, LocationId = location, EarlierProspectId = earlier, FoundAtUtc = match.FoundAtUtc
            });
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}
