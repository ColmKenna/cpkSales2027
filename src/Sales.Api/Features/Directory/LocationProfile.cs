using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Directory;

/// <summary>
///     A kind of location, such as "Large pharmacy", with the defaults that its locations share. A default that is null
///     is left to a location's other profiles. It is not a product's profile, which is a <see cref="ProductProfile" />.
/// </summary>
internal sealed class LocationProfile
{
    public int Id { get; init; }
    public required string Name { get; set; }
    public required string NormalizedName { get; set; }

    /// <summary>The Visit Frequency: 2 means a visit every 2 weeks, so a lower number asks for more.</summary>
    public int? VisitEveryWeeks { get; set; }

    /// <summary>The Visit Duration.</summary>
    public int? VisitMinutes { get; set; }
}

/// <summary>The count at or below which a profile's locations are low on a product.</summary>
internal sealed class LocationProfileThreshold
{
    public required int ProfileId { get; init; }
    public LocationProfile Profile { get; init; } = null!;
    public required Guid ProductId { get; init; }
    public CatalogItem Product { get; init; } = null!;
    public decimal Threshold { get; set; }

    /// <summary>
    ///     The unit that the threshold was set in. It does not apply while the product is sold by another one, because
    ///     6 pieces says nothing about kilograms.
    /// </summary>
    public UnitOfMeasure Unit { get; set; }
}

/// <summary>Gives a location one of its profiles. It can have several.</summary>
internal sealed class LocationProfileLink
{
    public required int LocationId { get; init; }
    public Location Location { get; init; } = null!;
    public required int ProfileId { get; init; }
    public LocationProfile Profile { get; init; } = null!;
}

/// <summary>
///     Settles what a location's profiles ask for together: each default on its own takes the most demanding value.
///     A null asks for nothing.
/// </summary>
internal static class MostDemanding
{
    public static int? VisitEveryWeeks(int? one, int? other) =>
        one is { } a && other is { } b ? Math.Min(a, b) : one ?? other;

    public static int? VisitMinutes(int? one, int? other) =>
        one is { } a && other is { } b ? Math.Max(a, b) : one ?? other;

    public static decimal? Threshold(decimal? one, decimal? other) =>
        one is { } a && other is { } b ? Math.Max(a, b) : one ?? other;

    /// <summary>Settles one default, or returns null when no profile sets it.</summary>
    /// <param name="asked">What each of the location's profiles asks for.</param>
    /// <param name="most">The rule for this default, which is one of the methods above.</param>
    public static ResolvedDefault<T>? Resolve<T>(
        IReadOnlyCollection<(string Profile, T? Value)> asked, Func<T?, T?, T?> most) where T : struct =>
        asked.Select(profile => profile.Value).Aggregate((T?)null, most) is { } value
            ? new ResolvedDefault<T>(value, [.. asked.Where(p => value.Equals(p.Value)).Select(p => p.Profile)])
            : null;
}

/// <summary>A default that applies to a location, with the names of the profiles that ask for exactly this.</summary>
internal sealed record ResolvedDefault<T>(T Value, IReadOnlyList<string> From) where T : struct;
