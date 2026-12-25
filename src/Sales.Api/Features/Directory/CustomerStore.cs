using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Directory;

internal sealed record CustomerSummary(int Id, string Name);

internal sealed record CustomerList(IReadOnlyList<CustomerSummary> Items, string? Next);

internal sealed record LocationSummary(int Id, string Name, TownSummary Town);

/// <summary>A customer with one page of its locations. Next is the id of the last location shown.</summary>
internal sealed record CustomerDetails(CustomerSummary Customer, IReadOnlyList<LocationSummary> Locations, int? Next);

internal enum AddLocationStatus
{
    Added,
    CustomerNotFound,
    TownNotFound,
    DuplicateName
}

internal readonly record struct AddLocationResult(AddLocationStatus Status, LocationSummary? Location = null);

/// <summary>
///     Lists and adds customers and their locations. A customer's name is unique, and a location's name is
///     unique within its customer and town, both ignoring case.
/// </summary>
internal sealed class CustomerStore(OrderingDbContext db)
{
    private const int PageLimit = CursorPagination.DefaultPageLimit;

    public async Task<CustomerList> ListAsync(string? after, CancellationToken cancellationToken = default)
    {
        IQueryable<Customer> customers = db.Customers.AsNoTracking();
        if (!string.IsNullOrEmpty(after))
            customers = customers.Where(customer => string.Compare(customer.NormalizedName, after) > 0);

        var rows = await customers
            .OrderBy(customer => customer.NormalizedName)
            .Take(PageLimit + 1)
            .Select(customer => new { customer.Id, customer.Name, customer.NormalizedName })
            .ToListAsync(cancellationToken);
        string? next = CursorPagination.TrimLookahead(rows, PageLimit) ? rows[^1].NormalizedName : null;

        return new CustomerList(rows.ConvertAll(row => new CustomerSummary(row.Id, row.Name)), next);
    }

    /// <summary>Returns null when the customer, or the location to continue after, does not exist.</summary>
    public async Task<CustomerDetails?> FindAsync(
        int customerId, int? afterLocationId, CancellationToken cancellationToken = default)
    {
        CustomerSummary? customer = await db.Customers.AsNoTracking()
            .Where(c => c.Id == customerId)
            .Select(c => new CustomerSummary(c.Id, c.Name))
            .SingleOrDefaultAsync(cancellationToken);
        if (customer is null)
            return null;

        IQueryable<Location>? locations = db.Locations.AsNoTracking().Where(l => l.CustomerId == customerId);
        if (afterLocationId is { } cursorId)
        {
            locations = await ApplyLocationCursorAsync(locations, cursorId, cancellationToken);
            if (locations is null)
                return null;
        }

        List<LocationSummary> rows = await locations
            .OrderBy(l => l.NormalizedName)
            .ThenBy(l => l.Town.NormalizedName)
            .ThenBy(l => l.Id)
            .Take(PageLimit + 1)
            .Select(DirectoryProjections.ToLocationSummary)
            .ToListAsync(cancellationToken);
        int? next = CursorPagination.TrimLookahead(rows, PageLimit) ? rows[^1].Id : null;

        return new CustomerDetails(customer, rows, next);
    }

    /// <summary>Returns null when another customer already has the name.</summary>
    public async Task<CustomerSummary?> AddAsync(string name, CancellationToken cancellationToken = default)
    {
        var customer = new Customer { Name = name, NormalizedName = NameRules.Normalize(name) };
        bool added = await db.TryInsertAsync(
            customer,
            () => db.Customers.AnyAsync(c => c.NormalizedName == customer.NormalizedName, cancellationToken),
            cancellationToken);

        return added ? new CustomerSummary(customer.Id, customer.Name) : null;
    }

    /// <summary>Adds a location. An archived town counts as not found, because it takes no new ones.</summary>
    public async Task<AddLocationResult> AddLocationAsync(
        int customerId, string name, int townId, CancellationToken cancellationToken = default)
    {
        if (!await db.Customers.AnyAsync(c => c.Id == customerId, cancellationToken))
            return new AddLocationResult(AddLocationStatus.CustomerNotFound);

        TownSummary? town = await db.Towns.AsNoTracking()
            .Where(t => t.Id == townId && !t.IsArchived)
            .Select(DirectoryProjections.ToTownSummary)
            .SingleOrDefaultAsync(cancellationToken);
        if (town is null)
            return new AddLocationResult(AddLocationStatus.TownNotFound);

        var location = new Location
        {
            CustomerId = customerId,
            TownId = townId,
            Name = name,
            NormalizedName = NameRules.Normalize(name)
        };
        bool added = await db.TryInsertAsync(
            location,
            () => db.Locations.AnyAsync(
                l => l.CustomerId == customerId && l.TownId == townId && l.NormalizedName == location.NormalizedName,
                cancellationToken),
            cancellationToken);

        return added
            ? new AddLocationResult(AddLocationStatus.Added, new LocationSummary(location.Id, location.Name, town))
            : new AddLocationResult(AddLocationStatus.DuplicateName);
    }

    private static async Task<IQueryable<Location>?> ApplyLocationCursorAsync(
        IQueryable<Location> locations, int afterLocationId, CancellationToken cancellationToken)
    {
        var last = await locations
            .Where(l => l.Id == afterLocationId)
            .Select(l => new { l.NormalizedName, TownName = l.Town.NormalizedName })
            .SingleOrDefaultAsync(cancellationToken);
        if (last is null)
            return null;

        // Branches often share one name, so the town and then the id decide their order.
        return locations.Where(l =>
            string.Compare(l.NormalizedName, last.NormalizedName) > 0 ||
            (l.NormalizedName == last.NormalizedName &&
             (string.Compare(l.Town.NormalizedName, last.TownName) > 0 ||
              (l.Town.NormalizedName == last.TownName && l.Id > afterLocationId))));
    }
}
