namespace Sales.Web.Services;

public sealed record PlaceDto(int Id, string Name);
public sealed record GeographyDto(PlaceDto? Region, PlaceDto? County, PlaceDto[] Items, string? Next);

public sealed record TownDto(int Id, string Name, string County, string Region);
public sealed record TownMatchesDto(TownDto[] Items, bool HasMore);
