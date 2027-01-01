using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Prospecting;

namespace Sales.Api.Features.Directory;

internal sealed record CustomerSummary(int Id, string Name);

internal sealed record CustomerList(IReadOnlyList<CustomerSummary> Items, string? Next);

/// <param name="IsClosed">Whether it is closed for good. See <see cref="PermanentClosure" />.</param>
internal sealed record LocationSummary(int Id, string Name, TownSummary Town, bool IsClosed);

/// <summary>A customer with one page of its locations. Next is the id of the last location shown.</summary>
/// <param name="PriceTiers">The names of the Price Tiers that all its locations have.</param>
internal sealed record CustomerDetails(
    CustomerSummary Customer, IReadOnlyList<string> PriceTiers, IReadOnlyList<LocationSummary> Locations, int? Next);

internal enum AddLocationStatus
{
    Added,
    CustomerNotFound,
    TownNotFound,
    DuplicateName
}

internal readonly record struct AddLocationResult(AddLocationStatus Status, LocationSummary? Location = null);

internal enum SetAddressStatus
{
    Saved,
    LocationNotFound,
    AddressChanged
}

/// <summary>
///     Lists and adds customers and their locations. One that is still a prospect is not found. A customer's name is unique, and a location's name is
///     unique within its customer and town, both ignoring case.
/// </summary>
internal sealed class CustomerStore(OrderingDbContext db)
{
    private const int PageLimit = CursorPagination.DefaultPageLimit;

    public async Task<CustomerList> ListAsync(string? after, CancellationToken cancellationToken = default)
    {
        IQueryable<Customer> customers = db.Customers.AsNoTracking().Where(customer => !customer.IsProspect);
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
            .Where(c => c.Id == customerId && !c.IsProspect)
            .Select(c => new CustomerSummary(c.Id, c.Name))
            .SingleOrDefaultAsync(cancellationToken);
        if (customer is null)
            return null;

        IQueryable<Location> all = db.Locations.AsNoTracking().Where(l => l.CustomerId == customerId);
        if (await all.AfterAsync(all, afterLocationId, cancellationToken) is not { } locations)
            return null;

        List<LocationSummary> rows = await locations
            .InListOrder()
            .Take(PageLimit + 1)
            .Select(DirectoryProjections.ToLocationSummary)
            .ToListAsync(cancellationToken);
        int? next = CursorPagination.TrimLookahead(rows, PageLimit) ? rows[^1].Id : null;

        List<string> priceTiers = await db.CustomerPriceTiers
            .Where(link => link.CustomerId == customerId)
            .OrderBy(link => link.Tier.NormalizedName)
            .Select(link => link.Tier.Name)
            .ToListAsync(cancellationToken);
        return new CustomerDetails(customer, priceTiers, rows, next);
    }

    /// <summary>Returns null when another customer already has the name.</summary>
    public async Task<CustomerSummary?> AddAsync(string name, CancellationToken cancellationToken = default)
    {
        var customer = new Customer { Name = name, NormalizedName = NameRules.Normalize(name) };
        bool added = await db.TryInsertAsync(
            customer,
            () => db.Customers.AnyAsync(c => !c.IsProspect && c.NormalizedName == customer.NormalizedName, cancellationToken),
            cancellationToken);

        return added ? new CustomerSummary(customer.Id, customer.Name) : null;
    }

    /// <summary>Adds a location. An archived town counts as not found, because it takes no new ones.</summary>
    public async Task<AddLocationResult> AddLocationAsync(
        int customerId, string name, int townId, CancellationToken cancellationToken = default)
    {
        if (!await db.Customers.AnyAsync(c => c.Id == customerId && !c.IsProspect, cancellationToken))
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
            ? new AddLocationResult(AddLocationStatus.Added, new LocationSummary(location.Id, location.Name, town, false))
            : new AddLocationResult(AddLocationStatus.DuplicateName);
    }

    /// <summary>
    ///     Changes the address only if it is still the one that Head Office saw. A repeat save is safe. Prospects that have
    ///     the new address already are saved as likely duplicates, for Head Office to decide.
    /// </summary>
    public Task<SetAddressStatus> SetAddressAsync(
        int customerId,
        int locationId,
        string? address,
        string? replaces,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            Location? location = await db.Locations.SingleOrDefaultAsync(
                l => l.Id == locationId && l.CustomerId == customerId && !l.Customer.IsProspect, cancellation);
            if (location is null)
                return SetAddressStatus.LocationNotFound;
            if (location.Address == address)
                return SetAddressStatus.Saved;
            if (location.Address != replaces)
                return SetAddressStatus.AddressChanged;

            location.Address = address;
            await db.AddSameAddressAsync(location, now, cancellation);
            await db.SaveChangesAsync(cancellation);
            return SetAddressStatus.Saved;
        }, cancellationToken);
}
