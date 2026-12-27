namespace Sales.Web.Services;

internal sealed record TeamActualDto(string RepId, decimal Value, decimal Units);

internal sealed record TeamPerformanceDto(RepTargetSheetDto Sheet, decimal Pace, TeamActualDto[] Actuals, CapturedOrderDto[] Captures);

internal sealed record CapturedOrderDto(int Id, string RepId, string Location, string? OrderedBy,
    string? AttributedTo, DateOnly Day, decimal Value, decimal Units, string Role);
