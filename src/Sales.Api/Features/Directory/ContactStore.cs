using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Directory;

internal sealed record ContactSummary(int Id, string Name);

/// <param name="Type">Their Contact Type, which may be archived by now, or null while nobody has said.</param>
internal sealed record ContactWithType(int Id, string Name, TypeChoice? Type);

/// <summary>
///     A location with its contacts. Contacts are the active ones. OtherContacts are the customer's active people who
///     are not linked to it yet. ContactTypes are the active ones, to choose from.
/// </summary>
internal sealed record LocationDetails(
    CustomerSummary Customer,
    LocationSummary Location,
    int? MainContactId,
    IReadOnlyList<ContactWithType> Contacts,
    IReadOnlyList<ContactWithType> InactiveContacts,
    IReadOnlyList<ContactSummary> OtherContacts,
    IReadOnlyList<TypeChoice> ContactTypes)
{
    /// <summary>What a rep wrote down while it was a prospect, or null.</summary>
    public string? Address { get; init; }
}

internal enum AddContactStatus
{
    Added,
    LocationNotFound,
    DuplicateName,

    /// <summary>The Contact Type does not exist or is archived.</summary>
    TypeNotAvailable
}

internal readonly record struct AddContactResult(AddContactStatus Status, ContactSummary? Contact = null);

internal enum SetContactTypeStatus
{
    Saved,
    NotFound,

    /// <summary>The Contact Type does not exist, or is archived and not the one that the contact has.</summary>
    TypeNotAvailable
}

internal readonly record struct SetContactTypeResult(SetContactTypeStatus Status, ContactWithType? Contact = null);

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

    /// <summary>
    ///     Someone else is the main contact by now, or the person to replace them with is inactive.
    /// </summary>
    NotReplaced
}

/// <summary>
///     A contact who was marked active or inactive. NewMainContact is who replaced them at the location where that was
///     done, if anyone. NeedReplacement lists the locations whose main contact they are while inactive.
/// </summary>
internal sealed record ContactActiveChange(
    ContactSummary Contact, ContactSummary? NewMainContact, IReadOnlyList<LocationSummary> NeedReplacement);

internal readonly record struct SetContactActiveResult(
    SetContactActiveStatus Status, ContactActiveChange? Change = null);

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
///     Adds contacts, links them to their customer's locations, chooses each location's main contact, sets
///     contacts' types and marks contacts inactive. A contact's name is unique within its customer, ignoring case.
/// </summary>
internal sealed class ContactStore(OrderingDbContext db)
{
    /// <summary>Returns null when the customer has no such location.</summary>
    public async Task<LocationDetails?> FindLocationAsync(
        int customerId, int locationId, CancellationToken cancellationToken = default)
    {
        var found = await db.Locations.AsNoTracking()
            .Where(l => l.Id == locationId && l.CustomerId == customerId && !l.Customer.IsProspect)
            .Select(l => new
            {
                Customer = new CustomerSummary(l.CustomerId, l.Customer.Name),
                Location = new LocationSummary(
                    l.Id,
                    l.Name,
                    new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name),
                    l.PermanentClosures.Any(c => c.ReopenedAtUtc == null)),
                l.MainContactId,
                Address = db.Prospects.Where(p => p.LocationId == l.Id).Select(p => p.Address).FirstOrDefault()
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
                Contact = new ContactWithType(
                    c.Id, c.Name, c.Type == null ? null : new TypeChoice(c.Type.Id, c.Type.Name, c.Type.IsArchived)),
                c.IsActive,
                IsLinked = db.LocationContacts.Any(link => link.LocationId == locationId && link.ContactId == c.Id)
            })
            .ToListAsync(cancellationToken);
        List<TypeChoice> types = await db.ContactTypes.AsNoTracking()
            .Where(type => !type.IsArchived)
            .OrderBy(type => type.NormalizedName)
            .Select(type => new TypeChoice(type.Id, type.Name, type.IsArchived))
            .ToListAsync(cancellationToken);

        return new LocationDetails(
            found.Customer,
            found.Location,
            found.MainContactId,
            [.. people.Where(person => person.IsLinked && person.IsActive).Select(person => person.Contact)],
            [.. people.Where(person => person.IsLinked && !person.IsActive).Select(person => person.Contact)],
            [.. people.Where(person => !person.IsLinked && person.IsActive)
                .Select(person => new ContactSummary(person.Contact.Id, person.Contact.Name))],
            types) { Address = found.Address };
    }

    /// <summary>Adds a person to the customer and links them to the location.</summary>
    /// <param name="typeId">Their Contact Type, or null to leave it out.</param>
    public async Task<AddContactResult> AddAsync(
        int customerId,
        int locationId,
        string name,
        int? typeId = null,
        CancellationToken cancellationToken = default)
    {
        if (await FindTrackedLocationAsync(customerId, locationId, cancellationToken) is not { } location)
            return new AddContactResult(AddContactStatus.LocationNotFound);
        if (!await CanChooseTypeAsync(typeId, cancellationToken))
            return new AddContactResult(AddContactStatus.TypeNotAvailable);

        var contact = new Contact
        {
            CustomerId = customerId,
            Name = name,
            NormalizedName = NameRules.Normalize(name),
            TypeId = typeId
        };

        // The foreign key also refuses a type that is deleted after it was checked.
        bool typeIsGone = false;
        bool added = await TryLinkAsync(
            location,
            contact,
            async () =>
            {
                typeIsGone = !await CanChooseTypeAsync(typeId, cancellationToken);
                return typeIsGone || await db.Contacts.AnyAsync(
                    c => c.CustomerId == customerId && c.NormalizedName == contact.NormalizedName, cancellationToken);
            },
            cancellationToken);

        if (added)
            return new AddContactResult(AddContactStatus.Added, new ContactSummary(contact.Id, contact.Name));
        return new AddContactResult(typeIsGone ? AddContactStatus.TypeNotAvailable : AddContactStatus.DuplicateName);
    }

    /// <summary>
    ///     Sets or removes the Contact Type of one of the location's contacts, at every location they are linked to.
    ///     They can keep an archived type that they have.
    /// </summary>
    public Task<SetContactTypeResult> SetTypeAsync(
        int customerId, int locationId, int contactId, int? typeId, CancellationToken cancellationToken = default) =>
        // Nobody can archive or delete the type before they have it.
        db.InSerializableTransactionAsync(async cancellation =>
        {
            Contact? contact = await FindTrackedContactAsync(customerId, locationId, contactId, cancellation);
            if (contact is null)
                return new SetContactTypeResult(SetContactTypeStatus.NotFound);
            if (typeId != contact.TypeId && !await CanChooseTypeAsync(typeId, cancellation))
                return new SetContactTypeResult(SetContactTypeStatus.TypeNotAvailable);

            contact.TypeId = typeId;
            await db.SaveChangesAsync(cancellation);
            TypeChoice? type = await db.ContactTypes.AsNoTracking()
                .Where(t => t.Id == typeId)
                .Select(t => new TypeChoice(t.Id, t.Name, t.IsArchived))
                .SingleOrDefaultAsync(cancellation);
            return new SetContactTypeResult(
                SetContactTypeStatus.Saved, new ContactWithType(contact.Id, contact.Name, type));
        }, cancellationToken);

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
    ///     Marks one of the location's contacts active or inactive, at every location they are linked to. With a new
    ///     main contact, that person replaces them at this location in the same step, or nothing changes. Any other
    ///     location where they are the main contact keeps them, and needs a replacement.
    /// </summary>
    public Task<SetContactActiveResult> SetActiveAsync(
        int customerId,
        int locationId,
        int contactId,
        bool isActive,
        int? newMainContactId = null,
        CancellationToken cancellationToken = default) =>
        // Nobody can make them a main contact between the change and listing where they need a replacement.
        db.InSerializableTransactionAsync(async cancellation =>
        {
            Contact? contact = await FindTrackedContactAsync(customerId, locationId, contactId, cancellation);
            if (contact is null)
                return new SetContactActiveResult(SetContactActiveStatus.NotFound);

            ContactSummary? newMain = null;
            if (newMainContactId is { } newMainId)
            {
                ReplaceMainContactResult replaced = await ReplaceMainInTransactionAsync(
                    customerId, locationId, newMainId, contactId, cancellation);
                if (replaced.Status == ReplaceMainContactStatus.NotFound)
                    return new SetContactActiveResult(SetContactActiveStatus.NotFound);
                if (replaced.Status != ReplaceMainContactStatus.Replaced)
                    return new SetContactActiveResult(SetContactActiveStatus.NotReplaced);
                newMain = replaced.Contact;
            }

            if (!isActive && await db.CustomerAccesses.FindAsync([contactId], cancellation) is { } account)
            {
                account.SessionHash = null;
                account.SessionEndsUtc = null;
                account.Revision++;
            }
            contact.IsActive = isActive;
            await db.SaveChangesAsync(cancellation);

            List<LocationSummary> needReplacement = isActive
                ? []
                : await db.Locations.AsNoTracking()
                    .Where(l => l.MainContactId == contactId)
                    .OrderBy(l => l.NormalizedName)
                    .ThenBy(l => l.Town.NormalizedName)
                    .ThenBy(l => l.Id)
                    .Select(l => new LocationSummary(
                        l.Id,
                        l.Name,
                        new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name),
                        l.PermanentClosures.Any(c => c.ReopenedAtUtc == null)))
                    .ToListAsync(cancellation);
            return new SetContactActiveResult(
                SetContactActiveStatus.Saved,
                new ContactActiveChange(new ContactSummary(contact.Id, contact.Name), newMain, needReplacement));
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
        db.InSerializableTransactionAsync(
            cancellation => ReplaceMainInTransactionAsync(
                customerId, locationId, contactId, replacesContactId, cancellation),
            cancellationToken);

    private async Task<ReplaceMainContactResult> ReplaceMainInTransactionAsync(
        int customerId, int locationId, int contactId, int replacesContactId, CancellationToken cancellationToken)
    {
        await db.Locations
            .Where(l => l.Id == locationId && l.CustomerId == customerId && l.MainContactId == replacesContactId)
            .Where(l => db.LocationContacts.Any(
                link => link.LocationId == l.Id && link.ContactId == contactId && link.Contact.IsActive))
            .ExecuteUpdateAsync(
                location => location.SetProperty(l => l.MainContactId, contactId), cancellationToken);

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
            .SingleOrDefaultAsync(cancellationToken);
        if (saved is null)
            return new ReplaceMainContactResult(ReplaceMainContactStatus.NotFound);
        if (saved.MainContactId == contactId && saved.IsActive)
            return new ReplaceMainContactResult(ReplaceMainContactStatus.Replaced, saved.Contact);

        return new ReplaceMainContactResult(saved.IsActive
            ? ReplaceMainContactStatus.MainContactChanged
            : ReplaceMainContactStatus.ContactInactive);
    }

    private Task<Location?> FindTrackedLocationAsync(
        int customerId, int locationId, CancellationToken cancellationToken) =>
        db.Locations.SingleOrDefaultAsync(
            l => l.Id == locationId && l.CustomerId == customerId && !l.Customer.IsProspect, cancellationToken);

    /// <summary>Returns null when the customer has no such location, or the location no such contact.</summary>
    private Task<Contact?> FindTrackedContactAsync(
        int customerId, int locationId, int contactId, CancellationToken cancellationToken) =>
        db.LocationContacts
            .Where(link => link.LocationId == locationId && link.Location.CustomerId == customerId)
            .Where(link => link.ContactId == contactId)
            .Select(link => link.Contact)
            .SingleOrDefaultAsync(cancellationToken);

    private async Task<bool> CanChooseTypeAsync(int? typeId, CancellationToken cancellationToken) =>
        typeId is null ||
        await db.ContactTypes.AnyAsync(type => type.Id == typeId && !type.IsArchived, cancellationToken);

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
