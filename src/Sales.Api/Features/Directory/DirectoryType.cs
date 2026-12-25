namespace Sales.Api.Features.Directory;

/// <summary>The lists of types that Head Office keeps for the customer directory.</summary>
internal enum DirectoryTypeKind
{
    Locations,
    Contacts
}

/// <summary>
///     What the lists have in common. Each has its own table, so a Contact Type's id is never taken for a Location
///     Type's. What has an archived type keeps it, but the type can't be chosen for anything else.
/// </summary>
internal abstract class DirectoryType
{
    public int Id { get; init; }
    public required string Name { get; init; }
    public required string NormalizedName { get; init; }
    public bool IsArchived { get; init; }
}

/// <summary>What kind of shop a location is, such as "Pharmacy". Unlike a profile, it sets no defaults.</summary>
internal sealed class LocationType : DirectoryType;

/// <summary>What a contact does at their customer, such as "Owner" or "Buyer".</summary>
internal sealed class ContactType : DirectoryType;
