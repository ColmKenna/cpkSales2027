using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Directory;

internal sealed record ContactSummary(int Id, string Name);

/// <summary>
///     A location with its contacts. OtherContacts are the customer's people who are not linked to it yet.
/// </summary>
internal sealed record LocationDetails(
    CustomerSummary Customer,
    LocationSummary Location,
    int? MainContactId,
    IReadOnlyList<ContactSummary> Contacts,
    IReadOnlyList<ContactSummary> OtherContacts);

internal enum AddContactStatus
{
    Added,
    LocationNotFound,
    DuplicateName
}

internal readonly record struct AddContactResult(AddContactStatus Status, ContactSummary? Contact = null);

internal enum ReplaceMainContactStatus
{
    Replaced,
    NotFound,
    MainContactChanged
}

internal readonly record struct ReplaceMainContactResult(
    ReplaceMainContactStatus Status, ContactSummary? Contact = null);

/// <summary>
///     Adds contacts, links them to their customer's locations and chooses each location's main contact.
///     A contact's name is unique within its customer, ignoring case.
/// </summary>
internal sealed class ContactStore(OrderingDbContext db)
{
    /// <summary>Returns null when the customer has no such location.</summary>
    public async Task<LocationDetails?> FindLocationAsync(
        int customerId, int locationId, CancellationToken cancellationToken = default)
    {
        var found = await db.Locations.AsNoTracking()
            .Where(l => l.Id == locationId && l.CustomerId == customerId)
            .Select(l => new
            {
                Customer = new CustomerSummary(l.CustomerId, l.Customer.Name),
                Location = new LocationSummary(
                    l.Id,
                    l.Name,
                    new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name)),
                l.MainContactId
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (found is null)
            return null;

        // Read in full, not in pages: these are the people at one customer, to choose from by name.
        var people = await db.Contacts.AsNoTracking()
            .Where(c => c.CustomerId == customerId)
            .OrderBy(c => c.NormalizedName)
            .Select(c => new
            {
                Contact = new ContactSummary(c.Id, c.Name),
                IsLinked = db.LocationContacts.Any(link => link.LocationId == locationId && link.ContactId == c.Id)
            })
            .ToListAsync(cancellationToken);

        return new LocationDetails(
            found.Customer,
            found.Location,
            found.MainContactId,
            [.. people.Where(person => person.IsLinked).Select(person => person.Contact)],
            [.. people.Where(person => !person.IsLinked).Select(person => person.Contact)]);
    }

    /// <summary>Adds a person to the customer and links them to the location.</summary>
    public async Task<AddContactResult> AddAsync(
        int customerId, int locationId, string name, CancellationToken cancellationToken = default)
    {
        if (await FindTrackedLocationAsync(customerId, locationId, cancellationToken) is not { } location)
            return new AddContactResult(AddContactStatus.LocationNotFound);

        var contact = new Contact
        {
            CustomerId = customerId,
            Name = name,
            NormalizedName = DirectoryName.Normalize(name)
        };
        bool added = await TryLinkAsync(
            location,
            contact,
            () => db.Contacts.AnyAsync(
                c => c.CustomerId == customerId && c.NormalizedName == contact.NormalizedName, cancellationToken),
            cancellationToken);

        return added
            ? new AddContactResult(AddContactStatus.Added, new ContactSummary(contact.Id, contact.Name))
            : new AddContactResult(AddContactStatus.DuplicateName);
    }

    /// <summary>
    ///     Links one of the customer's people to the location. Linking them again changes nothing. Returns null
    ///     when the customer has no such location or person.
    /// </summary>
    public async Task<ContactSummary?> LinkAsync(
        int customerId, int locationId, int contactId, CancellationToken cancellationToken = default)
    {
        Location? location = await FindTrackedLocationAsync(customerId, locationId, cancellationToken);
        Contact? contact = await db.Contacts
            .SingleOrDefaultAsync(c => c.Id == contactId && c.CustomerId == customerId, cancellationToken);
        if (location is null || contact is null)
            return null;

        await TryLinkAsync(
            location,
            contact,
            () => db.LocationContacts.AnyAsync(
                link => link.LocationId == locationId && link.ContactId == contactId, cancellationToken),
            cancellationToken);
        return new ContactSummary(contact.Id, contact.Name);
    }

    /// <summary>
    ///     Makes one of the location's contacts its main contact in place of the one named. Changes nothing when
    ///     another request has replaced that person first, so that nobody is replaced unseen.
    /// </summary>
    public async Task<ReplaceMainContactResult> ReplaceMainAsync(
        int customerId,
        int locationId,
        int contactId,
        int replacesContactId,
        CancellationToken cancellationToken = default)
    {
        await db.Locations
            .Where(l => l.Id == locationId && l.CustomerId == customerId && l.MainContactId == replacesContactId)
            .Where(l => db.LocationContacts.Any(link => link.LocationId == l.Id && link.ContactId == contactId))
            .ExecuteUpdateAsync(
                location => location.SetProperty(l => l.MainContactId, contactId), cancellationToken);

        // What is saved now decides the answer, so sending the same change twice also succeeds.
        var saved = await db.LocationContacts.AsNoTracking()
            .Where(link => link.LocationId == locationId && link.Location.CustomerId == customerId)
            .Where(link => link.ContactId == contactId)
            .Select(link => new
            {
                link.Location.MainContactId,
                Contact = new ContactSummary(link.ContactId, link.Contact.Name)
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (saved is null)
            return new ReplaceMainContactResult(ReplaceMainContactStatus.NotFound);

        return saved.MainContactId == contactId
            ? new ReplaceMainContactResult(ReplaceMainContactStatus.Replaced, saved.Contact)
            : new ReplaceMainContactResult(ReplaceMainContactStatus.MainContactChanged);
    }

    private Task<Location?> FindTrackedLocationAsync(
        int customerId, int locationId, CancellationToken cancellationToken) =>
        db.Locations.SingleOrDefaultAsync(l => l.Id == locationId && l.CustomerId == customerId, cancellationToken);

    private Task<bool> TryLinkAsync(
        Location location, Contact contact, Func<Task<bool>> isDuplicateAsync, CancellationToken cancellationToken)
    {
        // The first contact is the main one, saved together with the link, so a location that has contacts
        // always has a main contact.
        if (location.MainContactId is null)
            location.MainContact = contact;

        return db.TryInsertAsync(
            new LocationContact { Location = location, Contact = contact }, isDuplicateAsync, cancellationToken);
    }
}
