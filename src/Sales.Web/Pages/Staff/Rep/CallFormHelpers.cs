using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

internal static class CallFormHelpers
{
    public static string? NormalizeLineEndings(string? value) => value?.ReplaceLineEndings("\n");

    public static string CountField(int index) => $"Stock[{index}].Count";

    public static string NoteTextField(int index) => $"CompetitorNotes[{index}].Text";

    public static Dictionary<Guid, LowStockLevelDto> ToLowStockMap(ApiCallResult<LowStockLevelDto[]> result) =>
        (result.Value ?? []).ToDictionary(level => level.ProductId);

    public static async Task<Dictionary<Guid, LowStockLevelDto>> LoadLowStockLevelsAsync(
        RepClient api, int locationId, IEnumerable<Guid> productIds, CancellationToken cancellationToken)
    {
        Guid[] ids = [.. productIds.Distinct()];
        if (ids.Length == 0)
            return [];

        // The hint is only a help, so the rep can carry on without it.
        ApiCallResult<LowStockLevelDto[]> levels = await api.GetLowStockLevelsAsync(locationId, ids, cancellationToken);
        return ToLowStockMap(levels);
    }
}
