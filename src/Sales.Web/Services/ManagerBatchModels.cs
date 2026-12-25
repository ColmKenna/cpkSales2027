namespace Sales.Web.Services;

public sealed record LocationFilterDto(string? Search, int? CountyId, int? TownId, int? ProfileId, int? TypeId);

public sealed record OwnedTownDto(int Id, string Name, int Locations);
public sealed record OwnedCountyDto(int Id, string Name, string Region, OwnedTownDto[] Towns);
public sealed record FilterChoiceDto(int Id, string Name);
public sealed record BatchLocationDto(CustomerDto Customer, LocationDto Location);

/// <param name="Owned">How many locations the rep owns in all.</param>
/// <param name="Matching">How many of them the filter lets through.</param>
/// <param name="Locations">Those locations. Empty when there are too many for one batch.</param>
public sealed record ReassignableLocationsDto(
    int Owned,
    int Matching,
    BatchLocationDto[] Locations,
    OwnedCountyDto[] Counties,
    FilterChoiceDto[] Profiles,
    FilterChoiceDto[] Types);

/// <param name="Found">Null until a rep who holds something is chosen.</param>
public sealed record BatchFormDto(RepDto[] Holders, RepDto[] Reps, RepDto? From, ReassignableLocationsDto? Found);
public sealed record SavedBatchDto(int Id, RepDto To);

/// <param name="At">When the locations were reassigned, in Irish time.</param>
public sealed record BatchSummaryDto(
    int Id, string Name, string FromRep, string ToRep, DateTimeOffset At, int Locations);
public sealed record BatchPageDto(BatchSummaryDto[] Items, int? Next);
public sealed record BatchDetailsDto(BatchSummaryDto Batch, BatchLocationDto[] Locations);
