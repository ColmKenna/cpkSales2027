namespace Sales.Api.Features.Directory;

internal interface IPlace
{
    public const int MaxNameLength = 100;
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
    public required int CountyId { get; init; }
    public County County { get; init; } = null!;
    public required string Name { get; init; }
    public required string NormalizedName { get; init; }
}
