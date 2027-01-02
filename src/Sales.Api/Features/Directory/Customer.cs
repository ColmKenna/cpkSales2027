namespace Sales.Api.Features.Directory;

/// <summary>The organisation that buys. Its shops are its <see cref="Location" />s.</summary>
internal sealed class Customer
{
    public int Id { get; init; }
    public required string Name { get; set; }
    public required string NormalizedName { get; set; }

    /// <summary>
    ///     Whether it has not become a customer yet. It is here only so that a rep can record calls and take orders at its
    ///     one location, and is in no list of customers. Its name need not be unique until it becomes one.
    /// </summary>
    public bool IsProspect { get; set; }

    /// <param name="name">One that no other customer has.</param>
    public void BecomeCustomer(string name, string normalizedName) =>
        (Name, NormalizedName, IsProspect) = (name, normalizedName, false);
}

/// <summary>
///     One shop of a customer. Its town places it in a county and region, which is how a territory
///     assignment reaches it.
/// </summary>
internal sealed class Location
{
    public int Id { get; init; }
    public required int CustomerId { get; init; }
    public Customer Customer { get; init; } = null!;
    public required int TownId { get; init; }
    public Town Town { get; init; } = null!;
    public required string Name { get; set; }
    public required string NormalizedName { get; set; }

    /// <summary>Street and Eircode, if known. Until conversion the prospect holds the address.</summary>
    public string? Address { get; set; }

    /// <summary>
    ///     One of the location's contacts, or null while it has none. They stay here when they are marked inactive,
    ///     until someone replaces them.
    /// </summary>
    public int? MainContactId { get; init; }

    public Contact? MainContact { get; set; }

    /// <summary>What kind of shop it is, or null while nobody has said.</summary>
    public int? TypeId { get; set; }

    public LocationType? Type { get; init; }

    /// <summary>
    ///     The Master Location that this branch belongs to: a location of the same customer that has none itself.
    /// </summary>
    public int? MasterLocationId { get; set; }

    public Location? MasterLocation { get; init; }

    /// <summary>The times that it was closed for good. It is closed now when one of them was not reopened.</summary>
    public ICollection<PermanentClosure> PermanentClosures { get; init; } = [];
}
