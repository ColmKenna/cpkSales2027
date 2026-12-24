namespace Sales.Api.Features.Visits;

/// <summary>Works out what is known about the stock now from several calls. The calls themselves do not change.</summary>
internal static class StockReadings
{
    /// <summary>
    ///     Combines the lines of several calls, given from the earliest call to the latest. The latest count of a
    ///     product stands, and so does the latest answer to whether it is low. A line that says "Not checked" takes
    ///     nothing away from an earlier one.
    /// </summary>
    public static Dictionary<Guid, StockEntry> Combine(IEnumerable<StockEntry> lines)
    {
        Dictionary<Guid, StockEntry> readings = [];
        foreach (StockEntry line in lines)
        {
            if (!readings.TryGetValue(line.ProductId, out StockEntry? earlier))
                readings[line.ProductId] = line;
            else if (!IsNotChecked(line))
                readings[line.ProductId] = line.Count is null
                    ? line with { Count = earlier.Count, Unit = earlier.Unit }
                    : line;
        }

        return readings;
    }

    public static bool IsNotChecked(StockEntry line) => line is { Count: null, IsLow: false };
}
