namespace Sales.Web.Services;

internal sealed record TeamActualDto(string RepId, decimal Value, decimal Units);

internal sealed record TeamPerformanceDto(RepTargetSheetDto Sheet, decimal Pace, TeamActualDto[] Actuals);
