namespace Sales.Api.Features.Directory;

/// <summary>The organisation that buys. Its shops are its <see cref="Location" />s.</summary>
internal sealed class Customer
{
    public int Id { get; init; }
    public required string Name { get; init; }
    public required string NormalizedName { get; init; }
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
    public required string Name { get; init; }
    public required string NormalizedName { get; init; }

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
}

/// <summary>What kind of shop a location is, such as "Pharmacy". Unlike a profile, it sets no defaults.</summary>
internal sealed class LocationType
{
    public int Id { get; init; }
    public required string Name { get; init; }
    public required string NormalizedName { get; init; }
}
