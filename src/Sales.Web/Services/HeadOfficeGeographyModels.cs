namespace Sales.Web.Services;

public sealed record PlaceDto(int Id, string Name);
public sealed record GeographyDto(PlaceDto? Region, PlaceDto? County, PlaceDto[] Items, string? Next);

public sealed record TownDto(int Id, string Name, string County, string Region);

/// <param name="Position">Null while Head Office has not set it.</param>
public sealed record TownDetailsDto(TownDto Town, int RegionId, int CountyId, PositionDto? Position);
public sealed record TownMatchesDto(TownDto[] Items, bool HasMore);
