using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Prospecting;

/// <summary>Makes a prospect a customer once an order at its location is accepted.</summary>
internal static class ProspectConversion
{
    /// <summary>
    ///     Converts every prospect that has an accepted order, each on its own, and returns how many. It looks at what is
    ///     saved, so running it again picks up one that an earlier run did not reach.
    /// </summary>
    public static async Task<int> ConvertProspectsAsync(
        this OrderingDbContext db, DateTimeOffset now, CancellationToken cancellationToken)
    {
        int[] due = await Convertible(db).OrderBy(p => p.Id).Select(p => p.Id).ToArrayAsync(cancellationToken);
        int converted = 0;
        foreach (int id in due)
            if (await db.InSerializableTransactionAsync(cancellation => ConvertAsync(db, id, now, cancellation), cancellationToken))
                converted++;
        return converted;
    }

    /// <summary>
    ///     Gives the location what the rep wrote down about the prospect and what the location does not have yet. What Head
    ///     Office entered there stays.
    /// </summary>
    /// <param name="location">A tracked location with its main contact.</param>
    public static async Task CompleteLocationAsync(
        this OrderingDbContext db, Location location, ProspectDetails details, CancellationToken cancellationToken)
    {
        location.TypeId ??= details.LocationTypeId;
        if (details.MainContact is not { } name || location.MainContactId is not null)
            return;

        string normalized = NameRules.Normalize(name);
        Contact? contact = await db.Contacts.SingleOrDefaultAsync(
            c => c.CustomerId == location.CustomerId && c.NormalizedName == normalized, cancellationToken);
        if (contact is { IsActive: false })
            return;

        contact ??= new Contact { CustomerId = location.CustomerId, Name = name, NormalizedName = normalized };
        location.MainContact = contact;
        if (contact.Id == 0 || !await db.LocationContacts.AnyAsync(
                link => link.LocationId == location.Id && link.ContactId == contact.Id, cancellationToken))
            db.LocationContacts.Add(new LocationContact { Location = location, Contact = contact });
    }

    private static IQueryable<Prospect> Convertible(OrderingDbContext db) =>
        db.Prospects.Where(p => p.LocationId != null && p.ConvertedAtUtc == null && p.Outcome == null &&
            db.LocationOrders.Any(order => order.LocationId == p.LocationId && order.State == LocationOrderState.Accepted));

    /// <summary>Returns false when another server converted it, or when Head Office closed it, in the meantime.</summary>
    private static async Task<bool> ConvertAsync(
        OrderingDbContext db, int prospectId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await Convertible(db).Include(p => p.Town)
                .SingleOrDefaultAsync(p => p.Id == prospectId, cancellationToken) is not { } prospect)
            return false;

        Location location = await db.Locations.Include(l => l.Customer).Include(l => l.MainContact)
            .SingleAsync(l => l.Id == prospect.LocationId, cancellationToken);
        int orderId = await db.LocationOrders
            .Where(order => order.LocationId == location.Id && order.State == LocationOrderState.Accepted)
            .OrderBy(order => order.SubmittedAtUtc)
            .ThenBy(order => order.Id)
            .Select(order => order.Id)
            .FirstAsync(cancellationToken);
        string name = await FindFreeNameAsync(db, location.Customer.Name, prospect.Town.Name, cancellationToken);
        location.Customer.BecomeCustomer(name, NameRules.Normalize(name));
        location.Address = prospect.Address;
        await db.CompleteLocationAsync(
            location, new ProspectDetails(prospect.Address, prospect.MainContact, prospect.LocationTypeId), cancellationToken);
        prospect.Convert(orderId, now);
        await db.SaveChangesAsync(cancellationToken);

        // Another prospect that is like this one is like a customer from now on.
        await db.PassMatchesOnAsync(prospectId, keptId: null, location.Id, cancellationToken);
        return true;
    }

    /// <summary>Two customers can't have one name, but a prospect can have that of a customer in another town.</summary>
    private static async Task<string> FindFreeNameAsync(
        OrderingDbContext db, string name, string town, CancellationToken cancellationToken)
    {
        for (int number = 0;; number++)
        {
            string suffix = number switch { 0 => "", 1 => $" ({town})", _ => $" ({town} {number})" };
            int length = Math.Min(name.Length, CustomerDirectory.MaxNameLength - suffix.Length);
            string candidate = name[..length].TrimEnd() + suffix;
            string normalized = NameRules.Normalize(candidate);
            if (!await db.Customers.AnyAsync(c => !c.IsProspect && c.NormalizedName == normalized, cancellationToken))
                return candidate;
        }
    }
}
