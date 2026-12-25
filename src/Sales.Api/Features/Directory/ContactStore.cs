using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Directory;

internal sealed record ContactSummary(int Id, string Name);

/// <summary>
///     A location with its contacts. Contacts are the active ones. OtherContacts are the customer's active people who
///     are not linked to it yet.
/// </summary>
internal sealed record LocationDetails(
    CustomerSummary Customer,
    LocationSummary Location,
    int? MainContactId,
    IReadOnlyList<ContactSummary> Contacts,
    IReadOnlyList<ContactSummary> InactiveContacts,
    IReadOnlyList<ContactSummary> OtherContacts);

internal enum AddContactStatus
{
    Added,
    LocationNotFound,
    DuplicateName
}

internal readonly record struct AddContactResult(AddContactStatus Status, ContactSummary? Contact = null);

internal enum LinkContactStatus
{
    Linked,
    NotFound,
    ContactInactive
}

internal readonly record struct LinkContactResult(LinkContactStatus Status, ContactSummary? Contact = null);

internal enum SetContactActiveStatus
{
    Saved,
    NotFound,

    /// <summary>They are the main contact of a location, which must have an active one.</summary>
    IsMainContact
}

internal readonly record struct SetContactActiveResult(
    SetContactActiveStatus Status, ContactSummary? Contact = null);

internal enum ReplaceMainContactStatus
{
    Replaced,
    NotFound,
    ContactInactive,
    MainContactChanged
}

internal readonly record struct ReplaceMainContactResult(
    ReplaceMainContactStatus Status, ContactSummary? Contact = null);

/// <summary>
///     Adds contacts, links them to their customer's locations, chooses each location's main contact and marks
///     contacts inactive. A contact's name is unique within its customer, ignoring case.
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
                c.IsActive,
                IsLinked = db.LocationContacts.Any(link => link.LocationId == locationId && link.ContactId == c.Id)
            })
            .ToListAsync(cancellationToken);

        return new LocationDetails(
            found.Customer,
            found.Location,
            found.MainContactId,
            [.. people.Where(person => person.IsLinked && person.IsActive).Select(person => person.Contact)],
            [.. people.Where(person => person.IsLinked && !person.IsActive).Select(person => person.Contact)],
            [.. people.Where(person => !person.IsLinked && person.IsActive).Select(person => person.Contact)]);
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
            NormalizedName = NameRules.Normalize(name)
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
    ///     Links one of the customer's active people to the location. Linking them again changes nothing. Not found
    ///     means that the customer has no such location or person.
    /// </summary>
    public Task<LinkContactResult> LinkAsync(
        int customerId, int locationId, int contactId, CancellationToken cancellationToken = default) =>
        // Nobody can mark them inactive while this makes them the main contact of a location that has none.
        db.InSerializableTransactionAsync(async cancellation =>
        {
            Location? location = await FindTrackedLocationAsync(customerId, locationId, cancellation);
            Contact? contact = await db.Contacts
                .SingleOrDefaultAsync(c => c.Id == contactId && c.CustomerId == customerId, cancellation);
            if (location is null || contact is null)
                return new LinkContactResult(LinkContactStatus.NotFound);
            if (!contact.IsActive)
                return new LinkContactResult(LinkContactStatus.ContactInactive);

            await TryLinkAsync(
                location,
                contact,
                () => db.LocationContacts.AnyAsync(
                    link => link.LocationId == locationId && link.ContactId == contactId, cancellation),
                cancellation);
            return new LinkContactResult(LinkContactStatus.Linked, new ContactSummary(contact.Id, contact.Name));
        }, cancellationToken);

    /// <summary>
    ///     Marks one of the location's contacts active or inactive, at every location they are linked to. Changes
    ///     nothing when they would leave a location with an inactive main contact.
    /// </summary>
    public Task<SetContactActiveResult> SetActiveAsync(
        int customerId, int locationId, int contactId, bool isActive, CancellationToken cancellationToken = default) =>
        // Nobody can make them a main contact between the check and the change.
        db.InSerializableTransactionAsync(async cancellation =>
        {
            Contact? contact = await db.LocationContacts
                .Where(link => link.LocationId == locationId && link.Location.CustomerId == customerId)
                .Where(link => link.ContactId == contactId)
                .Select(link => link.Contact)
                .SingleOrDefaultAsync(cancellation);
            if (contact is null)
                return new SetContactActiveResult(SetContactActiveStatus.NotFound);
            if (!isActive && await db.Locations.AnyAsync(l => l.MainContactId == contactId, cancellation))
                return new SetContactActiveResult(SetContactActiveStatus.IsMainContact);

            contact.IsActive = isActive;
            await db.SaveChangesAsync(cancellation);
            return new SetContactActiveResult(
                SetContactActiveStatus.Saved, new ContactSummary(contact.Id, contact.Name));
        }, cancellationToken);

    /// <summary>
    ///     Makes one of the location's active contacts its main contact in place of the one named. Changes nothing
    ///     when another request has replaced that person first, so that nobody is replaced unseen.
    /// </summary>
    public Task<ReplaceMainContactResult> ReplaceMainAsync(
        int customerId,
        int locationId,
        int contactId,
        int replacesContactId,
        CancellationToken cancellationToken = default) =>
        // Nobody can mark the new main contact inactive while this is being saved.
        db.InSerializableTransactionAsync(async cancellation =>
        {
            await db.Locations
                .Where(l => l.Id == locationId && l.CustomerId == customerId && l.MainContactId == replacesContactId)
                .Where(l => db.LocationContacts.Any(
                    link => link.LocationId == l.Id && link.ContactId == contactId && link.Contact.IsActive))
                .ExecuteUpdateAsync(
                    location => location.SetProperty(l => l.MainContactId, contactId), cancellation);

            // What is saved now decides the answer, so sending the same change twice also succeeds.
            var saved = await db.LocationContacts.AsNoTracking()
                .Where(link => link.LocationId == locationId && link.Location.CustomerId == customerId)
                .Where(link => link.ContactId == contactId)
                .Select(link => new
                {
                    link.Location.MainContactId,
                    link.Contact.IsActive,
                    Contact = new ContactSummary(link.ContactId, link.Contact.Name)
                })
                .SingleOrDefaultAsync(cancellation);
            if (saved is null)
                return new ReplaceMainContactResult(ReplaceMainContactStatus.NotFound);
            if (saved.MainContactId == contactId)
                return new ReplaceMainContactResult(ReplaceMainContactStatus.Replaced, saved.Contact);

            return new ReplaceMainContactResult(saved.IsActive
                ? ReplaceMainContactStatus.MainContactChanged
                : ReplaceMainContactStatus.ContactInactive);
        }, cancellationToken);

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
