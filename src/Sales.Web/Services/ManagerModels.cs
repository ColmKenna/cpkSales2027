namespace Sales.Web.Services;

public sealed record RepPermissionsDto(string Id, string Name, string? Email, string[] ActiveGroups);
public sealed record PermissionChangeDto(string Rep, string Group);

/// <param name="IsActive">Null when the rep has no permission for the group.</param>
public sealed record GroupPermissionDto(int Id, string Name, bool IsArchived, bool? IsActive, int DraftLines);
public sealed record RepPermissionDetailsDto(string Id, string Name, GroupPermissionDto[] Groups);

public sealed record RepDto(string Id, string Name, string? Email)
{
    /// <summary>The name with the email address, because two reps can have the same name.</summary>
    public string Label => Email is null || Email == Name ? Name : $"{Name} ({Email})";
}

public sealed record EffectiveOwnerDto(string RepId, string RepName, string ViaLevel, string ViaName);

/// <param name="Level">Region, County, Town or Location.</param>
/// <param name="Customer">The customer that a location belongs to. Null for other places.</param>
public sealed record CoveredPlaceDto(int Id, string Level, string Name, string? Customer, EffectiveOwnerDto? Owner)
{
    public bool IsLocation => Level == "Location";
    public bool IsAssignedDirectly => Owner?.ViaLevel == Level;

    public string OwnerText => Owner is null ? "Unassigned"
        : IsAssignedDirectly ? $"{Owner.RepName} (assigned directly)"
        : $"{Owner.RepName} (via {Owner.ViaName})";
}

public sealed record TerritoryPageDto(CoveredPlaceDto[] Path, CoveredPlaceDto[] Items, string? Next);
public sealed record OwnedLocationsDto(string? RepId, string? RepName, int Count);
public sealed record AssignmentImpactDto(OwnedLocationsDto[] Moving, int Unchanged, OwnedLocationsDto[] Excepted);
public sealed record AssignmentFormDto(CoveredPlaceDto[] Path, RepDto[] Reps, RepDto? Rep, AssignmentImpactDto? Impact);
public sealed record AssignedPlaceDto(CoveredPlaceDto[] Path, RepDto Rep);
public sealed record ExpectedMoveDto(string? RepId, int Count);
