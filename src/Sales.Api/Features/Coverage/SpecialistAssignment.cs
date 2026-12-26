using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Coverage;

/// <summary>
///     Attaches a rep to every location that matches one of its groups, now or later, without changing who owns the
///     location. It is never changed or deleted: a manager ends it and makes another.
/// </summary>
internal sealed class SpecialistAssignment
{
    public int Id { get; init; }
    public required string RepId { get; init; }
    public Rep Rep { get; init; } = null!;
    public required DateTimeOffset AssignedAtUtc { get; init; }

    /// <summary>The subject id of the manager who made the assignment.</summary>
    public required string AssignedById { get; init; }

    /// <summary>Null while it is current.</summary>
    public DateTimeOffset? EndedAtUtc { get; init; }

    /// <summary>The subject id of the manager who ended it.</summary>
    public string? EndedById { get; init; }

    public ICollection<SpecialistScopeGroup> Groups { get; init; } = [];
}

/// <summary>
///     Conditions that a location must all match. At least one is set, and at most one of the three areas. The brand is not
///     a condition on the location: it says which products the rep is there for. Without one, the rep's order pad gets
///     no products because of this group.
/// </summary>
internal sealed class SpecialistScopeGroup
{
    public int Id { get; init; }
    public int AssignmentId { get; init; }
    public SpecialistAssignment Assignment { get; init; } = null!;
    public int? CustomerId { get; init; }
    public Customer? Customer { get; init; }
    public int? RegionId { get; init; }
    public Region? Region { get; init; }
    public int? CountyId { get; init; }
    public County? County { get; init; }
    public int? TownId { get; init; }
    public Town? Town { get; init; }
    public int? BrandId { get; init; }
    public Brand? Brand { get; init; }

    /// <summary>The location must have every one of them.</summary>
    public ICollection<SpecialistScopeProfile> Profiles { get; init; } = [];
}

/// <summary>A Location Profile that a <see cref="SpecialistScopeGroup" /> asks for.</summary>
internal sealed class SpecialistScopeProfile
{
    public int GroupId { get; init; }
    public required int ProfileId { get; init; }
    public LocationProfile Profile { get; init; } = null!;
}
