namespace Sales.Api.Features.Directory;

/// <summary>A person at a customer, who can be a contact for several of its locations.</summary>
internal sealed class Contact
{
    public int Id { get; init; }
    public required int CustomerId { get; init; }
    public Customer Customer { get; init; } = null!;
    public required string Name { get; init; }
    public required string NormalizedName { get; init; }

    /// <summary>
    ///     False once they no longer deal with orders. It applies at every location they are linked to, and those
    ///     links stay. A location whose main contact is inactive needs a replacement.
    /// </summary>
    public bool IsActive { get; set; } = true;

    /// <summary>What they do at the customer, or null while nobody has said. It is the same at every location.</summary>
    public int? TypeId { get; set; }

    public ContactType? Type { get; init; }
}

/// <summary>Links a contact to one of the locations of the contact's own customer.</summary>
internal sealed class LocationContact
{
    public int LocationId { get; init; }
    public required Location Location { get; init; }
    public int ContactId { get; init; }
    public required Contact Contact { get; init; }
}
