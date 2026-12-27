using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.SelfService;

internal sealed record BuyerLocation(int Id, string Name, string Town, int? ChainId, DateOnly? ClosedThrough);

/// <param name="IsOrderStarted">Whether the buyer has an order for several of its branches to go on with.</param>
internal sealed record BuyerChain(int Id, string Name, int BranchCount, bool IsOrderStarted = false);

internal static class BuyerLocations
{
    // Do not infer access from a shared customer or from a sibling branch.
    internal static IQueryable<Location> Scope(OrderingDbContext db, CustomerAccess account)
    {
        var direct = db.LocationContacts.Where(link => link.ContactId == account.ContactId && link.Contact.IsActive)
            .Select(link => link.LocationId);
        return db.Locations.AsNoTracking().NotClosedForGood()
            .Where(l => l.CustomerId == account.Contact.CustomerId && !l.Customer.IsProspect &&
                (direct.Contains(l.Id) || l.MasterLocationId != null && direct.Contains(l.MasterLocationId.Value)));
    }

    /// <summary>
    ///     The branches that a buyer may order for at a Master Location. There are none unless they are linked to the Master
    ///     Location itself and it is open.
    /// </summary>
    internal static IQueryable<Location> Branches(OrderingDbContext db, CustomerAccess account, int masterLocationId)
    {
        IQueryable<Location> scope = Scope(db, account);
        return scope.Where(l => l.MasterLocationId == masterLocationId && scope.Any(master => master.Id == masterLocationId) &&
            db.LocationContacts.Any(link => link.ContactId == account.ContactId && link.LocationId == masterLocationId));
    }

    internal static BuyerChain[] Chains(IReadOnlyList<BuyerLocation> places) =>
        places.Select(l => new BuyerChain(l.Id, l.Name, places.Count(b => b.ChainId == l.Id)))
            .Where(c => c.BranchCount >= 2).ToArray();

    internal static async Task<IResult> ReadAsync(HttpContext http, OrderingDbContext db, TimeProvider clock,
        CancellationToken token)
    {
        var account = await CustomerAuthentication.CurrentAsync(http, db, clock, token);
        if (account == null)
            return Results.Unauthorized();
        var today = BusinessCalendar.DayOf(clock.GetUtcNow());
        var direct = db.LocationContacts.Where(l => l.ContactId == account.ContactId).Select(l => l.LocationId);
        var locations = await Scope(db, account).OrderBy(l => l.Name).ThenBy(l => l.Town.Name).ThenBy(l => l.Id)
            .Select(l => new BuyerLocation(l.Id, l.Name, l.Town.Name,
                l.MasterLocationId != null && direct.Contains(l.MasterLocationId.Value) ? l.MasterLocationId : null,
                db.TemporaryClosures.Where(c => c.LocationId == l.Id && c.StartsOn <= today && c.EndsOn >= today)
                    .Select(c => (DateOnly?)c.EndsOn).FirstOrDefault()))
            .ToArrayAsync(token);
        int[] started = await db.MultiBranchOrders.Where(o => o.CustomerContactId == account.ContactId)
            .Select(o => o.MasterLocationId).ToArrayAsync(token);
        BuyerChain[] chains =
            [.. Chains(locations).Select(chain => chain with { IsOrderStarted = started.Contains(chain.Id) })];
        return Results.Ok(new { account.ContactId, account.Contact.Name, locations, chains });
    }
}
