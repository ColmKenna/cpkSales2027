using Sales.Tablet.Core.Branches;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Orders;
using Sales.Tablet.Core.Prospecting;

namespace Sales.Tablet.Core.Work;

/// <summary>Uses the names the rep saw, even when a product is missing from the latest snapshot.</summary>
internal static class ProductChanges
{
    public static string? Describe(SnapshotProduct? product) => product switch
    {
        null => "No longer available to you",
        { Availability: AvailabilityNames.Unavailable } => "Unavailable now",
        { Availability: AvailabilityNames.TemporarilyUnavailable } => AvailabilityNames.BackInStock(product.ExpectedBack),
        _ => null
    };

    public static IEnumerable<string> For(CapturedWork work, RepSnapshot snapshot)
    {
        // An open Order can already have been repriced against this snapshot.
        if (work.SnapshotId == snapshot.Id && work is CapturedCall or CapturedProspect)
            yield break;

        var groups = Products(work).DistinctBy(product => product.Id)
            .GroupBy(product => Describe(snapshot.FindProduct(product.Id)), product => product.Name);
        foreach (var group in groups)
        {
            if (group.Key is { } change)
                yield return $"{string.Join(", ", group)} — {change}.";
        }
    }

    private static IEnumerable<LinkedProduct> Products(CapturedWork work) => work switch
    {
        CapturedCall call => call.Stock.Where(line => !line.IsOnlySuggested)
            .Select(line => new LinkedProduct(line.ProductId, line.Name))
            .Concat(call.CompetitorNotes.SelectMany(note => note.Products)),
        CapturedProspect prospect => prospect.Sells.SelectMany(note => note.Products),
        CapturedOrder { Agreed: { } agreed } => agreed.Lines.Select(line => new LinkedProduct(line.ProductId, line.Name)),
        CapturedOrder order => order.Lines.Select(line => new LinkedProduct(line.ProductId, line.Name)),
        CapturedBranchOrder order => order.Lines.Select(line => new LinkedProduct(line.ProductId, line.Name)),
        _ => []
    };
}
