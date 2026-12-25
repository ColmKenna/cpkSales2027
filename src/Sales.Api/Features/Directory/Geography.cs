namespace Sales.Api.Features.Directory;

internal interface IPlace
{
    int Id { get; }
    string Name { get; }
}

internal sealed class Region : IPlace
{
    public int Id { get; init; }
    public required string Name { get; init; }
    public required string NormalizedName { get; init; }
}

internal sealed class County : IPlace
{
    public int Id { get; init; }
    public required int RegionId { get; init; }
    public Region Region { get; init; } = null!;
    public required string Name { get; init; }
    public required string NormalizedName { get; init; }
}

internal sealed class Town : IPlace
{
    public int Id { get; init; }
    public required int CountyId { get; set; }
    public County County { get; init; } = null!;
    public required string Name { get; init; }
    public required string NormalizedName { get; init; }

    /// <summary>An archived town takes no new locations. Those that it has stay as they are.</summary>
    public bool IsArchived { get; init; }

    /// <summary>The middle of the town, in degrees. Set together with the longitude, or not at all.</summary>
    public double? Latitude { get; private set; }

    public double? Longitude { get; private set; }

    /// <summary>
    ///     Where a rep's device should be when they are at a location in the town, or null while Head Office has not said.
    /// </summary>
    public GeoPosition? Position
    {
        get => Latitude is { } latitude && Longitude is { } longitude ? new GeoPosition(latitude, longitude) : null;
        set => (Latitude, Longitude) = (value?.Latitude, value?.Longitude);
    }
}
